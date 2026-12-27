using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Store;

namespace Itachi.Service;

public sealed record McpServerSpec
{
    public string Command { get; init; } = "";
    public List<string> Args { get; init; } = [];
    public string Cwd { get; init; } = "";
    public Dictionary<string, string> Env { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Url { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Disabled { get; init; }
}

public sealed record McpToolSpec(string Server, string Name, string QualifiedName, string Description, JsonElement InputSchema);

public sealed record McpDiagnostic(
    string Server,
    string State,
    string Transport,
    List<string> Issues,
    List<string> RepairsApplied,
    List<string> Tools,
    string? ServerVersion,
    long? ConnectMs,
    string? Error,
    string? StderrTail,
    object RedactedConfig);

internal interface IMcpClientSession : IDisposable
{
    bool Alive { get; }
    string? ServerVersion { get; }
    string StderrTail { get; }
    Task InitializeAsync(CancellationToken c);
    Task<List<McpToolSpec>> ListToolsAsync(string serverName, CancellationToken c);
    Task<string> CallToolAsync(string toolName, JsonElement args, CancellationToken c);
}

internal sealed class StdioMcpSession : IMcpClientSession
{
    readonly Process _proc;
    readonly Stream _stdin;
    readonly Stream _stdout;
    readonly SemaphoreSlim _writeGate = new(1, 1);
    readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    readonly ConcurrentQueue<string> _stderr = new();
    readonly CancellationTokenSource _cts = new();
    long _nextId;
    volatile bool _disposed;

    public bool Alive => !_disposed && !_proc.HasExited;
    public string? ServerVersion { get; private set; }
    public string StderrTail => string.Join("\n", _stderr.TakeLast(15));

    public StdioMcpSession(ProcessStartInfo psi)
    {
        _proc = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar el proceso MCP.");
        try { Leash.Hold(_proc); } catch { /* Process may have exited immediately */ }
        _stdin = _proc.StandardInput.BaseStream;
        _stdout = _proc.StandardOutput.BaseStream;

        _ = Task.Run(() => ReadStderrLoop(_proc.StandardError, _cts.Token));
        _ = Task.Run(() => ReadStdoutLoop(_cts.Token));
    }

    async Task ReadStderrLoop(StreamReader err, CancellationToken c)
    {
        try
        {
            while (!c.IsCancellationRequested && await err.ReadLineAsync(c) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                _stderr.Enqueue(line.Length > 400 ? line[..400] + "…" : line);
                while (_stderr.Count > 30) _stderr.TryDequeue(out _);
            }
        }
        catch { }
    }

    async Task ReadStdoutLoop(CancellationToken c)
    {
        try
        {
            using var reader = new StreamReader(_stdout, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 16384, leaveOpen: true);
            while (!c.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(c);
                if (line == null) break;
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                string jsonPayload;
                if (trimmed.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(trimmed["Content-Length:".Length..].Trim(), out var byteLen) &&
                    byteLen is > 0 and < 16_000_000)
                {
                    // Drain remaining HTTP-style headers until blank line, then read body chars.
                    while (await reader.ReadLineAsync(c) is { Length: > 0 }) { }
                    var buf = new char[byteLen];
                    int read = 0;
                    while (read < byteLen)
                    {
                        var n = await reader.ReadAsync(buf.AsMemory(read, byteLen - read), c);
                        if (n == 0) break;
                        read += n;
                    }
                    jsonPayload = new string(buf, 0, read);
                }
                else
                {
                    if (trimmed[0] != '{') continue; // Ignore non-JSON stdout banner lines some npm packages print.
                    jsonPayload = trimmed;
                }

                try
                {
                    using var doc = JsonDocument.Parse(jsonPayload);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("id", out var idProp))
                    {
                        long? id = idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt64(out var num) ? num :
                                   idProp.ValueKind == JsonValueKind.String && long.TryParse(idProp.GetString(), out var parsed) ? parsed : null;
                        if (id is { } reqId && _pending.TryRemove(reqId, out var tcs))
                            tcs.TrySetResult(root.Clone());
                    }
                }
                catch (JsonException) { }
            }
        }
        catch { }
        finally
        {
            var reason = StderrTail is { Length: > 0 } err ? $"MCP server exited: {err}" : "MCP stdio process closed.";
            foreach (var kv in _pending)
                if (_pending.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetException(new IOException(reason));
        }
    }

    async Task SendRawAsync(object payload, CancellationToken c)
    {
        var bytes = Encoding.UTF8.GetBytes(Json.Write(payload) + "\n");
        await _writeGate.WaitAsync(c);
        try
        {
            await _stdin.WriteAsync(bytes, c);
            await _stdin.FlushAsync(c);
        }
        finally { _writeGate.Release(); }
    }

    async Task<JsonElement> RequestAsync(string method, object? parameters, TimeSpan timeout, CancellationToken c)
    {
        if (!Alive)
            throw new IOException(StderrTail is { Length: > 0 } err ? $"El proceso MCP terminó: {err}" : "El proceso MCP no está activo.");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(c, _cts.Token);
        linked.CancelAfter(timeout);
        using var reg = linked.Token.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
                pending.TrySetException(new TimeoutException($"Tiempo agotado esperando '{method}' del servidor MCP.{(StderrTail.Length > 0 ? " Stderr: " + StderrTail : "")}"));
        });

        await SendRawAsync(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } }, linked.Token);
        var response = await tcs.Task;
        if (response.TryGetProperty("error", out var errObj) && errObj.ValueKind == JsonValueKind.Object)
            throw new InvalidOperationException($"Error MCP en '{method}': {errObj.Str("message") ?? errObj.GetRawText()}");
        return response.TryGetProperty("result", out var res) ? res : Json.Element(new { });
    }

    public async Task InitializeAsync(CancellationToken c)
    {
        var res = await RequestAsync("initialize", new
        {
            protocolVersion = "2024-11-05",
            capabilities = new { },
            clientInfo = new { name = "Jarvis", version = "0.9.0" }
        }, TimeSpan.FromSeconds(35), c);

        if (res.TryGetProperty("serverInfo", out var info) && info.ValueKind == JsonValueKind.Object)
            ServerVersion = $"{info.Str("name")} {info.Str("version")}".Trim();

        await SendRawAsync(new { jsonrpc = "2.0", method = "notifications/initialized" }, c);
    }

    public async Task<List<McpToolSpec>> ListToolsAsync(string serverName, CancellationToken c)
    {
        var list = new List<McpToolSpec>();
        string? cursor = null;
        for (int page = 0; page < 10; page++)
        {
            var res = await RequestAsync("tools/list", cursor == null ? (object)new { } : new { cursor }, TimeSpan.FromSeconds(20), c);
            McpHub.ExtractToolsFromResult(serverName, res, list);
            cursor = res.Str("nextCursor");
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return list;
    }

    public async Task<string> CallToolAsync(string toolName, JsonElement args, CancellationToken c)
    {
        var res = await RequestAsync("tools/call", new { name = toolName, arguments = args.ValueKind == JsonValueKind.Object ? args : Json.Element(new { }) }, TimeSpan.FromSeconds(90), c);
        return McpHub.FormatCallResult(res);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _stdin.Close(); } catch { }
        try { if (!_proc.HasExited) _proc.Kill(entireProcessTree: true); } catch { }
        _proc.Dispose();
        _cts.Dispose();
        _writeGate.Dispose();
    }
}

internal sealed class HttpMcpSession(HttpClient http, Uri endpoint, IReadOnlyDictionary<string, string> headers) : IMcpClientSession
{
    string? _sessionId;
    long _nextId;
    public bool Alive => true;
    public string? ServerVersion { get; private set; }
    public string StderrTail => "";

    async Task<JsonElement?> SendAsync(object payload, bool expectResponse, TimeSpan timeout, CancellationToken c)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(c);
        linked.CancelAfter(timeout);

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(Json.Write(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrEmpty(_sessionId))
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        foreach (var (k, v) in headers)
            req.Headers.TryAddWithoutValidation(k, v);

        using var resp = await http.SendAsync(req, linked.Token);
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sids))
            _sessionId = sids.FirstOrDefault() ?? _sessionId;

        var body = await resp.Content.ReadAsStringAsync(linked.Token);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"MCP HTTP {(int)resp.StatusCode}: {(body.Length > 240 ? body[..240] + "…" : body)}");
        if (!expectResponse || string.IsNullOrWhiteSpace(body))
            return null;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        string? jsonText = null;
        if (mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase) || body.TrimStart().StartsWith("event:", StringComparison.Ordinal) || body.TrimStart().StartsWith("data:", StringComparison.Ordinal))
        {
            foreach (var line in body.Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("data:", StringComparison.Ordinal))
                {
                    var candidate = t[5..].Trim();
                    if (candidate.StartsWith('{')) jsonText = candidate;
                }
            }
        }
        else
        {
            jsonText = body;
        }

        if (string.IsNullOrWhiteSpace(jsonText))
            throw new InvalidDataException("El servidor MCP HTTP devolvió una respuesta vacía o no válida.");

        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            throw new InvalidOperationException($"Error MCP HTTP: {err.Str("message") ?? err.GetRawText()}");
        return root.TryGetProperty("result", out var res) ? res.Clone() : Json.Element(new { });
    }

    public async Task InitializeAsync(CancellationToken c)
    {
        var id = Interlocked.Increment(ref _nextId);
        var res = await SendAsync(new
        {
            jsonrpc = "2.0",
            id,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "Jarvis", version = "0.9.0" }
            }
        }, expectResponse: true, TimeSpan.FromSeconds(25), c) ?? Json.Element(new { });

        if (res.TryGetProperty("serverInfo", out var info) && info.ValueKind == JsonValueKind.Object)
            ServerVersion = $"{info.Str("name")} {info.Str("version")}".Trim();

        try { await SendAsync(new { jsonrpc = "2.0", method = "notifications/initialized" }, expectResponse: false, TimeSpan.FromSeconds(10), c); }
        catch { /* Some stateless JSON-RPC HTTP servers ignore notification calls */ }
    }

    public async Task<List<McpToolSpec>> ListToolsAsync(string serverName, CancellationToken c)
    {
        var list = new List<McpToolSpec>();
        var id = Interlocked.Increment(ref _nextId);
        var res = await SendAsync(new { jsonrpc = "2.0", id, method = "tools/list", @params = new { } }, expectResponse: true, TimeSpan.FromSeconds(20), c) ?? Json.Element(new { });
        McpHub.ExtractToolsFromResult(serverName, res, list);
        return list;
    }

    public async Task<string> CallToolAsync(string toolName, JsonElement args, CancellationToken c)
    {
        var id = Interlocked.Increment(ref _nextId);
        var res = await SendAsync(new
        {
            jsonrpc = "2.0",
            id,
            method = "tools/call",
            @params = new { name = toolName, arguments = args.ValueKind == JsonValueKind.Object ? args : Json.Element(new { }) }
        }, expectResponse: true, TimeSpan.FromSeconds(90), c) ?? Json.Element(new { });
        return McpHub.FormatCallResult(res);
    }

    public void Dispose() { }
}

/// <summary>
/// Manages external MCP servers configured in mcp.json: hot-reloads on file edits, diagnoses &amp; auto-repairs Windows/JSON
/// configuration issues, redacts credentials from LLM inspection, and exposes discovered tools dynamically to Jarvis.
/// </summary>
public sealed partial class McpHub : IDisposable
{
    static readonly HashSet<string> WindowsBatchLaunchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "npx", "npm", "pnpm", "yarn", "uvx", "bunx"
    };

    [GeneratedRegex(@"\$\{(?:(SECRET|ENV):)?([A-Za-z0-9_.\-]+)\}")]
    private static partial Regex VarPlaceholderRx();

    sealed class Entry : IDisposable
    {
        public required string Name;
        public required McpServerSpec Spec;
        public string State = "off"; // off | starting | ready | failed
        public string? Error;
        public string? ServerVersion;
        public long? ConnectMs;
        public IMcpClientSession? Session;
        public List<McpToolSpec> Tools = [];
        public void Dispose() { Session?.Dispose(); Session = null; }
    }

    readonly Kernel _k;
    readonly HttpClient _http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(2) };
    readonly Lock _gate = new();
    readonly SemaphoreSlim _reloadGate = new(1, 1);
    readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    readonly FileSystemWatcher? _watcher;
    Timer? _debounce;
    volatile bool _disposed;

    public string ConfigPath { get; }

    public McpHub(Kernel kernel, string dataDir)
    {
        _k = kernel;
        ConfigPath = ResolveConfigPath(dataDir, kernel.Settings);
        EnsureConfigExists();

        var folder = Path.GetDirectoryName(ConfigPath);
        var file = Path.GetFileName(ConfigPath);
        if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
        {
            try
            {
                _watcher = new FileSystemWatcher(folder, file)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                void ScheduleReload()
                {
                    if (_disposed) return;
                    lock (_gate)
                    {
                        _debounce?.Dispose();
                        _debounce = new Timer(_ => _ = ReloadAsync(default), null, 420, Timeout.Infinite);
                    }
                }
                _watcher.Changed += (_, _) => ScheduleReload();
                _watcher.Created += (_, _) => ScheduleReload();
                _watcher.Renamed += (_, _) => ScheduleReload();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        _ = Task.Run(() => ReloadAsync(default));
    }

    public static string ResolveConfigPath(string dataDir, Settings settings)
    {
        if (settings.Get("mcp.config") is { Length: > 0 } custom && Path.IsPathFullyQualified(custom))
            return custom;
        var fullData = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));
        var parent = Directory.GetParent(fullData);
        if (parent != null && File.Exists(Path.Combine(parent.FullName, "itachi.root")))
            return Path.Combine(parent.FullName, "mcp.json");
        return Path.Combine(fullData, "mcp.json");
    }

    void EnsureConfigExists()
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(ConfigPath))
                File.WriteAllText(ConfigPath, "{\n  \"mcpServers\": {}\n}\n", new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string NormalizeServerSlug(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in (raw ?? "").Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_') sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > 32) slug = slug[..32].TrimEnd('-');
        return slug.Length == 0 ? "mcp-server" : slug;
    }

    public static List<string> SplitCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return tokens;
        var current = new StringBuilder();
        bool inQuotes = false;
        char quoteChar = '"';
        for (int i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (!inQuotes && (c is '"' or '\''))
            {
                inQuotes = true;
                quoteChar = c;
                continue;
            }
            if (inQuotes && c == quoteChar)
            {
                inQuotes = false;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    static string ExpandHomeAndEnv(string value, Secrets secrets)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var v = value.Trim();
        if (v.StartsWith("~/", StringComparison.Ordinal) || v.StartsWith("~\\", StringComparison.Ordinal))
            v = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), v[2..]);
        v = Environment.ExpandEnvironmentVariables(v);
        return VarPlaceholderRx().Replace(v, m =>
        {
            var kind = m.Groups[1].Value;
            var name = m.Groups[2].Value;
            if (string.Equals(kind, "SECRET", StringComparison.OrdinalIgnoreCase))
                return secrets.Get(name) ?? m.Value;
            return Environment.GetEnvironmentVariable(name)
                   ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
                   ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine)
                   ?? secrets.Get(name)
                   ?? m.Value;
        });
    }

    public static string? ResolveExecutableOnPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(command.Trim().Trim('"'));
        if (Path.IsPathFullyQualified(expanded))
            return File.Exists(expanded) ? expanded : null;

        var hasExt = Path.HasExtension(expanded);
        string[] exts = hasExt ? [""] : [".exe", ".cmd", ".bat", ".ps1"];
        var pathEnv = (Environment.GetEnvironmentVariable("PATH") ?? "") + ";" +
                      (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "") + ";" +
                      (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "");

        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(dir, expanded + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    /// <summary>
    /// Reads mcp.json or pasted text tolerating comments, trailing commas, alternate keys (servers/serverUrl/endpoint),
    /// unbraced snippets, plain command lines, or plain URLs, collecting detected configuration issues and auto-repairs.
    /// </summary>
    public static (Dictionary<string, McpServerSpec> Servers, List<string> FileIssues, List<string> FileRepairs) ParseFlexibleConfig(string rawText)
    {
        var servers = new Dictionary<string, McpServerSpec>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<string>();
        var repairs = new List<string>();

        var trimmed = (rawText ?? "").Trim().TrimStart('\uFEFF');
        if (trimmed.Length == 0)
            return (servers, ["mcp.json está vacío."], repairs);

        // Plain URL pasted directly.
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            var host = Uri.TryCreate(trimmed, UriKind.Absolute, out var u) ? u.Host : "http-mcp";
            var name = NormalizeServerSlug(host.Split('.').FirstOrDefault(p => p is not ("mcp" or "api" or "www" or "")) ?? host);
            servers[name] = new McpServerSpec { Url = trimmed };
            repairs.Add($"Convertí URL directa en servidor MCP '{name}'.");
            return (servers, issues, repairs);
        }

        // Plain command line pasted directly (e.g. "npx -y @modelcontextprotocol/server-memory").
        if (trimmed[0] is not ('{' or '"'))
        {
            var parts = SplitCommandLine(trimmed);
            if (parts.Count == 0) return (servers, ["No se pudo interpretar el texto MCP."], repairs);
            var inferred = NormalizeServerSlug(parts.LastOrDefault(p => !p.StartsWith('-') && !p.Contains('\\') && !p.Contains('/'))?.Split('/').Last() ?? parts[0]);
            servers[inferred] = new McpServerSpec { Command = parts[0], Args = [.. parts.Skip(1)] };
            repairs.Add($"Convertí línea de comando en servidor MCP '{inferred}'.");
            return (servers, issues, repairs);
        }

        var jsonCandidate = trimmed;
        if (jsonCandidate.StartsWith('"'))
        {
            issues.Add("Fragmento JSON sin llaves exteriores.");
            jsonCandidate = "{\n" + jsonCandidate.TrimEnd().TrimEnd(',') + "\n}";
            repairs.Add("Envolví fragmento JSON en objeto raíz.");
        }

        JsonDocument doc;
        try
        {
            // Check whether strict JSON would have failed (comments or trailing commas).
            try { using var strict = JsonDocument.Parse(jsonCandidate); }
            catch (JsonException)
            {
                issues.Add("JSON contenía comentarios o comas finales no estándar.");
                repairs.Add("Limpié comentarios y comas finales a JSON estándar.");
            }
            doc = JsonDocument.Parse(jsonCandidate, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch (JsonException ex)
        {
            return (servers, [$"Error de sintaxis JSON en mcp.json: {ex.Message}"], repairs);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (servers, ["La raíz de mcp.json debe ser un objeto JSON."], repairs);

            JsonElement map = root;
            foreach (var wrapperKey in new[] { "mcpServers", "mcp_servers", "servers", "mcp" })
            {
                if (root.TryGetProperty(wrapperKey, out var inner) && inner.ValueKind == JsonValueKind.Object)
                {
                    if (wrapperKey != "mcpServers")
                    {
                        issues.Add($"Usa clave raíz '{wrapperKey}' en vez de 'mcpServers'.");
                        repairs.Add($"Normalicé clave raíz '{wrapperKey}' -> 'mcpServers'.");
                    }
                    map = inner;
                    break;
                }
            }

            // Single unnamed server object at root: { "command": "...", "args": [...] }.
            if (map.ValueKind == JsonValueKind.Object &&
                (map.TryGetProperty("command", out var c0) && c0.ValueKind == JsonValueKind.String ||
                 map.TryGetProperty("url", out var u0) && u0.ValueKind == JsonValueKind.String ||
                 map.TryGetProperty("serverUrl", out var su0) && su0.ValueKind == JsonValueKind.String))
            {
                var (spec, sIssues, sRepairs) = ParseServerElement("mcp-server", map);
                var inferred = spec.Command.Length > 0
                    ? NormalizeServerSlug(spec.Args.LastOrDefault(a => !a.StartsWith('-'))?.Split('/').Last() ?? Path.GetFileNameWithoutExtension(spec.Command))
                    : NormalizeServerSlug(Uri.TryCreate(spec.Url, UriKind.Absolute, out var uu) ? uu.Host : "http-mcp");
                servers[inferred] = spec;
                issues.AddRange(sIssues);
                repairs.Add($"Asigné nombre '{inferred}' a servidor MCP sin clave.");
                repairs.AddRange(sRepairs);
                return (servers, issues, repairs);
            }

            foreach (var prop in map.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var cleanName = NormalizeServerSlug(prop.Name);
                var (spec, sIssues, sRepairs) = ParseServerElement(cleanName, prop.Value);
                if (cleanName != prop.Name)
                {
                    issues.Add($"Nombre '{prop.Name}' contenía espacios o caracteres especiales.");
                    repairs.Add($"Normalicé nombre '{prop.Name}' -> '{cleanName}'.");
                }
                servers[cleanName] = spec;
                issues.AddRange(sIssues);
                repairs.AddRange(sRepairs);
            }
        }

        return (servers, issues, repairs);
    }

    static (McpServerSpec Spec, List<string> Issues, List<string> Repairs) ParseServerElement(string name, JsonElement el)
    {
        var issues = new List<string>();
        var repairs = new List<string>();

        var command = (el.Str("command") ?? "").Trim();
        var args = new List<string>();
        if (el.TryGetProperty("args", out var argsEl))
        {
            if (argsEl.ValueKind == JsonValueKind.Array)
                args.AddRange(argsEl.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.ToString()));
            else if (argsEl.ValueKind == JsonValueKind.String && argsEl.GetString() is { Length: > 0 } argStr)
            {
                issues.Add($"[{name}] 'args' estaba como texto en lugar de arreglo.");
                args.AddRange(SplitCommandLine(argStr));
                repairs.Add($"[{name}] Convertí 'args' a arreglo de argumentos.");
            }
        }

        // Auto-split inline arguments inside 'command' (e.g. "command": "node -e \"...\"" or "npx -y @pkg/server").
        if (command.Length > 0 && command.Any(char.IsWhiteSpace) && !File.Exists(command.Trim('"')))
        {
            var split = SplitCommandLine(command);
            if (split.Count > 1)
            {
                issues.Add($"[{name}] 'command' tenía el ejecutable y los argumentos pegados en una sola cadena.");
                command = split[0];
                args.InsertRange(0, split.Skip(1));
                repairs.Add($"[{name}] Separé ejecutable '{command}' y moví {split.Count - 1} argumento(s) a 'args'.");
            }
        }

        // Windows .cmd/.bat launcher awareness (npx -> npx.cmd when present on Windows).
        if (command.Length > 0 && !Path.HasExtension(command) && WindowsBatchLaunchers.Contains(command))
        {
            var resolved = ResolveExecutableOnPath(command);
            if (resolved != null && resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add($"[{name}] En Windows '{command}' es un script por lotes ('{Path.GetFileName(resolved)}') que falla sin extensión en stdio directo.");
                command = command.ToLowerInvariant() + ".cmd";
                repairs.Add($"[{name}] Configuré '{command}' para ejecución stdio nativa en Windows.");
            }
        }

        var url = (el.Str("url") ?? "").Trim();
        foreach (var altUrl in new[] { "serverUrl", "httpUrl", "endpoint", "sseUrl" })
        {
            if (url.Length == 0 && el.Str(altUrl) is { Length: > 0 } foundUrl)
            {
                issues.Add($"[{name}] Usaba '{altUrl}' en lugar de 'url'.");
                url = foundUrl.Trim();
                repairs.Add($"[{name}] Normalicé '{altUrl}' -> 'url'.");
            }
        }

        if (url.Length > 0 && !url.Contains("://", StringComparison.Ordinal))
        {
            var isLocal = url.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || url.StartsWith("127.0.0.1", StringComparison.Ordinal);
            issues.Add($"[{name}] A la URL '{url}' le faltaba el esquema http(s)://.");
            url = (isLocal ? "http://" : "https://") + url;
            repairs.Add($"[{name}] Agregué esquema a '{url}'.");
        }

        var cwd = (el.Str("cwd") ?? el.Str("workingDirectory") ?? "").Trim();
        var disabled = el.Bool("disabled") == true || el.Bool("off") == true || el.Bool("enabled") == false;

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (el.TryGetProperty("env", out var envEl) && envEl.ValueKind == JsonValueKind.Object)
            foreach (var p in envEl.EnumerateObject())
                env[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (el.TryGetProperty("headers", out var hdrEl) && hdrEl.ValueKind == JsonValueKind.Object)
            foreach (var p in hdrEl.EnumerateObject())
                headers[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();

        if (command.Length == 0 && url.Length == 0)
            issues.Add($"[{name}] Falta definir 'command' (para MCP local stdio) o 'url' (para MCP HTTP/SSE).");
        if (command.Length > 0 && url.Length > 0)
            issues.Add($"[{name}] Tiene 'command' y 'url' al mismo tiempo; usa solo uno.");

        foreach (var (ek, ev) in env)
            if (string.IsNullOrWhiteSpace(ev))
                issues.Add($"[{name}] La variable env '{ek}' está vacía.");

        foreach (var (hk, hv) in headers)
            if (string.IsNullOrWhiteSpace(hv))
                issues.Add($"[{name}] El encabezado '{hk}' está vacío.");

        return (new McpServerSpec
        {
            Command = command,
            Args = args,
            Cwd = cwd,
            Env = env,
            Url = url,
            Headers = headers,
            Disabled = disabled
        }, issues, repairs);
    }

    public static string SerializeStandardConfig(IReadOnlyDictionary<string, McpServerSpec> servers)
    {
        var mcpServers = new JsonObject();
        foreach (var (name, s) in servers.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var node = new JsonObject();
            if (s.Command.Length > 0) node["command"] = s.Command;
            if (s.Args.Count > 0)
            {
                var arr = new JsonArray();
                foreach (var a in s.Args) arr.Add(a);
                node["args"] = arr;
            }
            if (s.Cwd.Length > 0) node["cwd"] = s.Cwd;
            if (s.Url.Length > 0) node["url"] = s.Url;
            if (s.Env.Count > 0)
            {
                var envObj = new JsonObject();
                foreach (var (ek, ev) in s.Env) envObj[ek] = ev;
                node["env"] = envObj;
            }
            if (s.Headers.Count > 0)
            {
                var hdrObj = new JsonObject();
                foreach (var (hk, hv) in s.Headers) hdrObj[hk] = hv;
                node["headers"] = hdrObj;
            }
            if (s.Disabled) node["disabled"] = true;
            mcpServers[name] = node;
        }
        var root = new JsonObject { ["mcpServers"] = mcpServers };
        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }) + "\n";
    }

    /// <summary>Redacts env and header secret values so inspection never leaks tokens or keys into model context or logs.</summary>
    public object RedactSpec(McpServerSpec spec)
    {
        string DescribeSecret(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "[EMPTY — MISSING VALUE]";
            if (VarPlaceholderRx().Match(raw) is { Success: true } m)
            {
                var expanded = ExpandHomeAndEnv(raw, _k.Secrets);
                if (expanded == raw) return $"[UNRESOLVED PLACEHOLDER: {m.Value}]";
                return $"[RESOLVED FROM {m.Groups[2].Value}, {expanded.Length} chars]";
            }
            return $"[SET, {raw.Length} chars]";
        }

        return new
        {
            command = spec.Command.Length > 0 ? spec.Command : (string?)null,
            args = spec.Args.Count > 0 ? spec.Args : (List<string>?)null,
            cwd = spec.Cwd.Length > 0 ? spec.Cwd : (string?)null,
            url = spec.Url.Length > 0 ? spec.Url : (string?)null,
            env = spec.Env.Count > 0 ? spec.Env.ToDictionary(p => p.Key, p => DescribeSecret(p.Value)) : (Dictionary<string, string>?)null,
            headers = spec.Headers.Count > 0 ? spec.Headers.ToDictionary(p => p.Key, p => DescribeSecret(p.Value)) : (Dictionary<string, string>?)null,
            disabled = spec.Disabled
        };
    }

    ProcessStartInfo BuildStdioStartInfo(McpServerSpec spec)
    {
        var cmdExpanded = ExpandHomeAndEnv(spec.Command, _k.Secrets);
        var resolved = ResolveExecutableOnPath(cmdExpanded) ?? cmdExpanded;
        var isBatch = resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                      resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

        ProcessStartInfo psi;
        if (isBatch)
        {
            psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            // Pass batch command via cmd.exe /c with exact individual arguments.
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(resolved);
            foreach (var a in spec.Args)
                psi.ArgumentList.Add(ExpandHomeAndEnv(a, _k.Secrets));
        }
        else
        {
            psi = new ProcessStartInfo(resolved)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in spec.Args)
                psi.ArgumentList.Add(ExpandHomeAndEnv(a, _k.Secrets));
        }

        if (!string.IsNullOrWhiteSpace(spec.Cwd))
        {
            var cwd = ExpandHomeAndEnv(spec.Cwd, _k.Secrets);
            if (Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        }

        foreach (var (ek, ev) in spec.Env)
            psi.Environment[ek] = ExpandHomeAndEnv(ev, _k.Secrets);

        return psi;
    }

    async Task ConnectEntryAsync(Entry entry, CancellationToken c)
    {
        entry.Dispose();
        if (entry.Spec.Disabled)
        {
            entry.State = "off";
            entry.Error = null;
            entry.Tools = [];
            return;
        }
        if (entry.Spec.Command.Length == 0 && entry.Spec.Url.Length == 0)
        {
            entry.State = "failed";
            entry.Error = "Falta 'command' o 'url'.";
            entry.Tools = [];
            return;
        }

        entry.State = "starting";
        var sw = Stopwatch.StartNew();
        IMcpClientSession? session = null;
        try
        {
            if (entry.Spec.Url.Length > 0)
            {
                var expandedUrl = ExpandHomeAndEnv(entry.Spec.Url, _k.Secrets);
                if (!Uri.TryCreate(expandedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
                    throw new ArgumentException($"URL MCP no válida: {entry.Spec.Url}");
                if (uri.Scheme == "http" && !uri.IsLoopback)
                    throw new ArgumentException("Un servidor MCP remoto debe usar https:// (http:// solo se permite en localhost).");
                var expandedHeaders = entry.Spec.Headers.ToDictionary(
                    p => p.Key,
                    p => ExpandHomeAndEnv(p.Value, _k.Secrets),
                    StringComparer.OrdinalIgnoreCase);
                session = new HttpMcpSession(_http, uri, expandedHeaders);
            }
            else
            {
                var psi = BuildStdioStartInfo(entry.Spec);
                session = new StdioMcpSession(psi);
            }

            await session.InitializeAsync(c);
            var tools = await session.ListToolsAsync(entry.Name, c);
            sw.Stop();

            entry.Session = session;
            entry.ServerVersion = session.ServerVersion;
            entry.Tools = tools;
            entry.ConnectMs = sw.ElapsedMilliseconds;
            entry.State = "ready";
            entry.Error = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var stderr = session?.StderrTail;
            session?.Dispose();
            entry.Session = null;
            entry.Tools = [];
            entry.State = "failed";
            entry.Error = ex.Message + (!string.IsNullOrWhiteSpace(stderr) && !ex.Message.Contains(stderr, StringComparison.Ordinal) ? $" | stderr: {stderr}" : "");
            Log.Info($"mcp '{entry.Name}' failed: {entry.Error}");
        }
    }

    public async Task ReloadAsync(CancellationToken c = default)
    {
        if (_disposed) return;
        await _reloadGate.WaitAsync(c);
        try
        {
            EnsureConfigExists();
            string raw;
            try { raw = await File.ReadAllTextAsync(ConfigPath, c); }
            catch (Exception ex) { Log.Info("mcp.json read error: " + ex.Message); return; }

            var (wanted, _, _) = ParseFlexibleConfig(raw);
            var toConnect = new List<Entry>();

            lock (_gate)
            {
                foreach (var oldName in _entries.Keys.Where(n => !wanted.ContainsKey(n)).ToArray())
                {
                    _entries[oldName].Dispose();
                    _entries.Remove(oldName);
                }

                foreach (var (name, spec) in wanted)
                {
                    if (_entries.TryGetValue(name, out var existing) &&
                        SameSpec(existing.Spec, spec) &&
                        (spec.Disabled && existing.State == "off" || !spec.Disabled && existing.State == "ready" && existing.Session?.Alive == true))
                    {
                        continue;
                    }
                    existing?.Dispose();
                    var entry = new Entry { Name = name, Spec = spec };
                    _entries[name] = entry;
                    toConnect.Add(entry);
                }
            }

            await Task.WhenAll(toConnect.Select(e => ConnectEntryAsync(e, c)));
        }
        finally { _reloadGate.Release(); }
    }

    static bool SameSpec(McpServerSpec a, McpServerSpec b) =>
        a.Command == b.Command &&
        a.Cwd == b.Cwd &&
        a.Url == b.Url &&
        a.Disabled == b.Disabled &&
        a.Args.SequenceEqual(b.Args) &&
        a.Env.Count == b.Env.Count && a.Env.All(kv => b.Env.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
        a.Headers.Count == b.Headers.Count && a.Headers.All(kv => b.Headers.TryGetValue(kv.Key, out var v) && v == kv.Value);

    public async Task<List<McpDiagnostic>> InspectAsync(string? serverFilter, bool repairAndSave, CancellationToken c = default)
    {
        EnsureConfigExists();
        var raw = File.Exists(ConfigPath) ? await File.ReadAllTextAsync(ConfigPath, c) : "{\n  \"mcpServers\": {}\n}\n";
        var (parsed, fileIssues, fileRepairs) = ParseFlexibleConfig(raw);

        // Extra environment/executable diagnostics per server.
        var perServerIssues = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var perServerRepairs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in parsed.Keys.ToArray())
        {
            var s = parsed[key];
            var sIssues = new List<string>();
            var sRepairs = new List<string>();

            if (s.Command.Length > 0)
            {
                var expandedCmd = ExpandHomeAndEnv(s.Command, _k.Secrets);
                var resolved = ResolveExecutableOnPath(expandedCmd);
                if (resolved == null)
                    sIssues.Add($"Ejecutable '{s.Command}' no se encontró en PATH ni en la ruta indicada.");
            }
            if (s.Cwd.Length > 0 && !Directory.Exists(ExpandHomeAndEnv(s.Cwd, _k.Secrets)))
            {
                sIssues.Add($"La carpeta cwd '{s.Cwd}' no existe.");
                if (repairAndSave)
                {
                    parsed[key] = s with { Cwd = "" };
                    sRepairs.Add($"Limpié cwd inexistente '{s.Cwd}'.");
                }
            }
            foreach (var (ek, ev) in s.Env)
            {
                if (VarPlaceholderRx().Match(ev) is { Success: true } m && ExpandHomeAndEnv(ev, _k.Secrets) == ev)
                    sIssues.Add($"La variable '{ek}' referencia {m.Value}, pero no está definida en el entorno ni en secretos.");
            }

            perServerIssues[key] = sIssues;
            perServerRepairs[key] = sRepairs;
        }

        if (repairAndSave)
        {
            var normalizedJson = SerializeStandardConfig(parsed);
            if (!string.Equals(raw.Replace("\r\n", "\n").Trim(), normalizedJson.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(ConfigPath, normalizedJson, new UTF8Encoding(false), c);
            }
        }

        await ReloadAsync(c);

        Entry[] snapshot;
        lock (_gate)
        {
            snapshot = _entries.Values
                .Where(e => string.IsNullOrWhiteSpace(serverFilter) ||
                            e.Name.Contains(serverFilter.Trim(), StringComparison.OrdinalIgnoreCase) ||
                            NormalizeServerSlug(serverFilter) == e.Name)
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        // Reconnect any filtered server currently in failed state so inspection reflects a fresh live probe.
        foreach (var e in snapshot.Where(x => !x.Spec.Disabled && (x.State != "ready" || x.Session?.Alive != true)))
            await ConnectEntryAsync(e, c);

        var report = new List<McpDiagnostic>();
        foreach (var e in snapshot)
        {
            var combinedIssues = fileIssues
                .Concat(perServerIssues.GetValueOrDefault(e.Name) ?? [])
                .Where(msg => !msg.StartsWith('[') || msg.StartsWith($"[{e.Name}]", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var combinedRepairs = fileRepairs
                .Concat(perServerRepairs.GetValueOrDefault(e.Name) ?? [])
                .Where(msg => !msg.StartsWith('[') || msg.StartsWith($"[{e.Name}]", StringComparison.OrdinalIgnoreCase))
                .ToList();

            report.Add(new McpDiagnostic(
                Server: e.Name,
                State: e.State,
                Transport: e.Spec.Url.Length > 0 ? "http" : "stdio",
                Issues: combinedIssues,
                RepairsApplied: repairAndSave ? combinedRepairs : new List<string>(),
                Tools: [.. e.Tools.Select(t => t.Name)],
                ServerVersion: e.ServerVersion,
                ConnectMs: e.ConnectMs,
                Error: e.Error,
                StderrTail: e.Session?.StderrTail is { Length: > 0 } st ? st : null,
                RedactedConfig: RedactSpec(e.Spec)));
        }
        return report;
    }

    public async Task<McpDiagnostic> ConfigureServerAsync(
        string? name,
        string? command,
        IReadOnlyList<string>? args,
        string? cwd,
        string? url,
        IReadOnlyDictionary<string, string>? envUpdates,
        IReadOnlyDictionary<string, string>? headerUpdates,
        bool? disabled,
        string? rawPasted,
        CancellationToken c = default)
    {
        EnsureConfigExists();
        var existingRaw = File.Exists(ConfigPath) ? await File.ReadAllTextAsync(ConfigPath, c) : "{\n  \"mcpServers\": {}\n}\n";
        var (servers, _, _) = ParseFlexibleConfig(existingRaw);

        string targetName;
        if (!string.IsNullOrWhiteSpace(rawPasted))
        {
            var (pastedMap, pIssues, _) = ParseFlexibleConfig(rawPasted);
            if (pastedMap.Count == 0)
                throw new ArgumentException(pIssues.FirstOrDefault() ?? "No pude interpretar la configuración MCP proporcionada.");

            var first = pastedMap.First();
            targetName = !string.IsNullOrWhiteSpace(name) ? NormalizeServerSlug(name) : first.Key;
            var merged = MergePreservingSecrets(servers.GetValueOrDefault(targetName), first.Value);
            servers[targetName] = merged;
            foreach (var extra in pastedMap.Skip(1))
                servers[extra.Key] = MergePreservingSecrets(servers.GetValueOrDefault(extra.Key), extra.Value);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Especifica el nombre del servidor MCP ('server') o 'raw_pasted'.");
            targetName = NormalizeServerSlug(name);
            var prior = servers.GetValueOrDefault(targetName) ?? new McpServerSpec();

            var nextEnv = new Dictionary<string, string>(prior.Env, StringComparer.OrdinalIgnoreCase);
            if (envUpdates != null)
                foreach (var (ek, ev) in envUpdates)
                    if (!ev.StartsWith("[SET,", StringComparison.OrdinalIgnoreCase) && !ev.StartsWith("[RESOLVED", StringComparison.OrdinalIgnoreCase))
                        nextEnv[ek] = ev;

            var nextHeaders = new Dictionary<string, string>(prior.Headers, StringComparer.OrdinalIgnoreCase);
            if (headerUpdates != null)
                foreach (var (hk, hv) in headerUpdates)
                    if (!hv.StartsWith("[SET,", StringComparison.OrdinalIgnoreCase) && !hv.StartsWith("[RESOLVED", StringComparison.OrdinalIgnoreCase))
                        nextHeaders[hk] = hv;

            var candidate = new McpServerSpec
            {
                Command = command != null ? command.Trim() : prior.Command,
                Args = args != null ? args.ToList() : prior.Args.ToList(),
                Cwd = cwd != null ? cwd.Trim() : prior.Cwd,
                Url = url != null ? url.Trim() : prior.Url,
                Env = nextEnv,
                Headers = nextHeaders,
                Disabled = disabled ?? prior.Disabled
            };

            // Run through ParseFlexibleConfig normalization so inline commands & Windows .cmd launchers are auto-fixed immediately!
            var tempJson = SerializeStandardConfig(new Dictionary<string, McpServerSpec> { [targetName] = candidate });
            var (normalized, _, _) = ParseFlexibleConfig(tempJson);
            servers[targetName] = normalized[targetName];
        }

        await File.WriteAllTextAsync(ConfigPath, SerializeStandardConfig(servers), new UTF8Encoding(false), c);
        var diagnostics = await InspectAsync(targetName, repairAndSave: false, c);
        return diagnostics.FirstOrDefault() ?? new McpDiagnostic(targetName, "failed", "unknown", ["No se encontró el servidor tras guardar."], [], [], null, null, "Not found", null, new { });
    }

    static McpServerSpec MergePreservingSecrets(McpServerSpec? prior, McpServerSpec incoming)
    {
        if (prior == null) return incoming;
        var env = new Dictionary<string, string>(prior.Env, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in incoming.Env)
            if (!string.IsNullOrWhiteSpace(v) && !v.StartsWith("[SET,", StringComparison.OrdinalIgnoreCase))
                env[k] = v;

        var headers = new Dictionary<string, string>(prior.Headers, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in incoming.Headers)
            if (!string.IsNullOrWhiteSpace(v) && !v.StartsWith("[SET,", StringComparison.OrdinalIgnoreCase))
                headers[k] = v;

        return incoming with { Env = env, Headers = headers };
    }

    public async Task<bool> RemoveServerAsync(string name, CancellationToken c = default)
    {
        EnsureConfigExists();
        var slug = NormalizeServerSlug(name);
        var raw = File.Exists(ConfigPath) ? await File.ReadAllTextAsync(ConfigPath, c) : "{}";
        var (servers, _, _) = ParseFlexibleConfig(raw);
        var removed = servers.Remove(slug) || servers.Remove(name);
        if (!removed) return false;
        await File.WriteAllTextAsync(ConfigPath, SerializeStandardConfig(servers), new UTF8Encoding(false), c);
        await ReloadAsync(c);
        return true;
    }

    public async Task<string> CallToolAsync(string serverName, string toolName, JsonElement args, CancellationToken c = default)
    {
        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(serverName, out entry);
            entry ??= _entries.TryGetValue(NormalizeServerSlug(serverName), out var bySlug) ? bySlug : null;
        }
        if (entry == null)
        {
            await ReloadAsync(c);
            lock (_gate)
            {
                _entries.TryGetValue(serverName, out entry);
                entry ??= _entries.TryGetValue(NormalizeServerSlug(serverName), out var bySlug) ? bySlug : null;
            }
        }
        if (entry == null)
            throw new KeyNotFoundException($"No existe ningún servidor MCP llamado '{serverName}' en {ConfigPath}.");
        if (entry.Spec.Disabled)
            throw new InvalidOperationException($"El servidor MCP '{entry.Name}' está desactivado en mcp.json.");

        if (entry.Session == null || !entry.Session.Alive || entry.State != "ready")
            await ConnectEntryAsync(entry, c);

        if (entry.Session == null || entry.State != "ready")
            throw new InvalidOperationException($"El servidor MCP '{entry.Name}' no pudo iniciar: {entry.Error}");

        var output = await entry.Session.CallToolAsync(toolName, args, c);
        _k.Usage.Add("mcp:" + entry.Name);
        return output;
    }

    public List<McpToolSpec> ReadyTools()
    {
        lock (_gate)
            return [.. _entries.Values.Where(e => e.State == "ready" && !e.Spec.Disabled).SelectMany(e => e.Tools)];
    }

    internal (int Connected, int Configured) Connections()
    {
        lock (_gate)
            return (_entries.Values.Count(e => !e.Spec.Disabled && e.State == "ready" && e.Session?.Alive == true), _entries.Count);
    }

    public object StatusReport()
    {
        lock (_gate)
        {
            return new
            {
                configPath = ConfigPath,
                servers = _entries.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Select(e => new
                {
                    name = e.Name,
                    state = e.State,
                    transport = e.Spec.Url.Length > 0 ? "http" : "stdio",
                    version = e.ServerVersion,
                    toolCount = e.Tools.Count,
                    tools = e.Tools.Select(t => t.Name).ToArray(),
                    connectMs = e.ConnectMs,
                    error = e.Error
                }).ToArray()
            };
        }
    }

    internal static void ExtractToolsFromResult(string serverName, JsonElement result, List<McpToolSpec> dest)
    {
        if (!result.TryGetProperty("tools", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        var slug = NormalizeServerSlug(serverName);
        foreach (var item in arr.EnumerateArray())
        {
            var rawName = item.Str("name") ?? "";
            if (rawName.Length == 0) continue;
            var safeTool = Regex.Replace(rawName, @"[^a-zA-Z0-9_\-]", "_");
            var qualified = $"mcp__{slug}__{safeTool}";
            if (qualified.Length > 63) qualified = qualified[..63];
            var desc = item.Str("description") ?? $"Tool '{rawName}' from MCP server '{serverName}'.";
            JsonElement schema;
            if (item.TryGetProperty("inputSchema", out var sc) && sc.ValueKind == JsonValueKind.Object)
            {
                var node = JsonNode.Parse(sc.GetRawText()) as JsonObject ?? new JsonObject();
                node.Remove("$schema");
                if (!node.ContainsKey("type")) node["type"] = "object";
                schema = Json.Read<JsonElement>(node.ToJsonString());
            }
            else
            {
                schema = Json.Element(new { type = "object", properties = new { } });
            }
            dest.Add(new McpToolSpec(serverName, rawName, qualified, $"[MCP:{serverName}] {desc}", schema));
        }
    }

    internal static string FormatCallResult(JsonElement result)
    {
        var isErr = result.Bool("isError") == true;
        var parts = new List<string>();
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                var type = block.Str("type") ?? "text";
                if (type == "text" && block.Str("text") is { Length: > 0 } txt)
                    parts.Add(txt);
                else if (type == "resource" && block.TryGetProperty("resource", out var res))
                    parts.Add(res.Str("text") ?? res.GetRawText());
                else
                    parts.Add($"[{type} block]");
            }
        }
        if (parts.Count == 0 && result.TryGetProperty("structuredContent", out var sc))
            parts.Add(sc.GetRawText());
        if (parts.Count == 0)
            parts.Add(result.GetRawText());

        var joined = string.Join("\n", parts);
        return isErr ? $"MCP TOOL ERROR: {joined}" : joined;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        lock (_gate)
        {
            _debounce?.Dispose();
            foreach (var e in _entries.Values) e.Dispose();
            _entries.Clear();
        }
        _reloadGate.Dispose();
        _http.Dispose();
    }
}
