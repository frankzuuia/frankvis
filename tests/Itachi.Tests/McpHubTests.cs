using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Itachi.Core;
using Itachi.Hands;
using Itachi.Service;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public async Task McpHub_parses_messy_configs_repairs_windows_launchers_and_runs_real_stdio_and_http_mcp_servers()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-mcp-e2e-");
        using var httpListener = new HttpListener();
        try
        {
            // 1. Real Node.js stdio MCP server speaking JSON-RPC 2.0 over stdin/stdout.
            var serverJs = Path.Combine(dir.FullName, "demo-mcp-server.js");
            await File.WriteAllTextAsync(serverJs, """
                const readline = require('node:readline');
                const modeIdx = process.argv.indexOf('--mode');
                const mode = modeIdx >= 0 ? process.argv[modeIdx + 1] : 'default';
                const rl = readline.createInterface({ input: process.stdin, terminal: false });
                rl.on('line', (line) => {
                  if (!line.trim()) return;
                  const msg = JSON.parse(line);
                  if (msg.method === 'initialize') {
                    process.stdout.write(JSON.stringify({
                      jsonrpc: '2.0',
                      id: msg.id,
                      result: {
                        protocolVersion: '2024-11-05',
                        capabilities: { tools: {} },
                        serverInfo: { name: 'rutas-stdio', version: '1.2.0' }
                      }
                    }) + '\n');
                  } else if (msg.method === 'tools/list') {
                    process.stdout.write(JSON.stringify({
                      jsonrpc: '2.0',
                      id: msg.id,
                      result: {
                        tools: [{
                          name: 'consultar_unidad',
                          description: 'Consulta estado en vivo de una unidad',
                          inputSchema: {
                            $schema: 'http://json-schema.org/draft-07/schema#',
                            type: 'object',
                            properties: { unidad: { type: 'string' } },
                            required: ['unidad']
                          }
                        }]
                      }
                    }) + '\n');
                  } else if (msg.method === 'tools/call') {
                    const tokLen = (process.env.DEMO_API_TOKEN || '').length;
                    const u = (msg.params && msg.params.arguments && msg.params.arguments.unidad) || 'N/A';
                    process.stdout.write(JSON.stringify({
                      jsonrpc: '2.0',
                      id: msg.id,
                      result: {
                        content: [{ type: 'text', text: `Unidad ${u}: activa (${mode}, tokenLen=${tokLen})` }]
                      }
                    }) + '\n');
                  }
                });
                """);

            // 2. Real localhost Streamable-HTTP / SSE MCP server verifying Mcp-Session-Id & Authorization header.
            var portProbe = new TcpListener(IPAddress.Loopback, 0);
            portProbe.Start();
            var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
            portProbe.Stop();

            httpListener.Prefixes.Add($"http://127.0.0.1:{port}/");
            httpListener.Start();
            _ = Task.Run(async () =>
            {
                while (httpListener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await httpListener.GetContextAsync(); }
                    catch { break; }
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var body = await reader.ReadToEndAsync();
                    var req = Json.Read<JsonElement>(body);
                    var method = req.Str("method") ?? "";
                    if (!req.TryGetProperty("id", out var idProp))
                    {
                        ctx.Response.StatusCode = 202;
                        ctx.Response.Close();
                        continue;
                    }
                    var id = idProp.GetInt64();
                    var hasAuth = ctx.Request.Headers["Authorization"] == "Bearer tok_private_554433";
                    var sid = ctx.Request.Headers["Mcp-Session-Id"] ?? "";

                    object rpcResult = method switch
                    {
                        "initialize" => new
                        {
                            protocolVersion = "2024-11-05",
                            capabilities = new { tools = new { } },
                            serverInfo = new { name = "telemetria-http", version = "2.0.0" }
                        },
                        "tools/list" => new
                        {
                            tools = new[]
                            {
                                new
                                {
                                    name = "estado_sistema",
                                    description = "Lee estado del servidor HTTP MCP",
                                    inputSchema = new { type = "object", properties = new { } }
                                }
                            }
                        },
                        _ => new
                        {
                            content = new[]
                            {
                                new { type = "text", text = $"HTTP MCP OK (session={sid}, auth={hasAuth})" }
                            }
                        }
                    };

                    if (method == "initialize")
                        ctx.Response.Headers["Mcp-Session-Id"] = "sess-99";
                    ctx.Response.ContentType = "text/event-stream";
                    var sse = $"event: message\ndata: {Json.Write(new { jsonrpc = "2.0", id, result = rpcResult })}\n\n";
                    var bytes = Encoding.UTF8.GetBytes(sse);
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
            });

            // 3. Write an intentionally messy mcp.json (comments, trailing commas, 'servers' root, inline command args,
            // missing cwd, 'serverUrl' without http:// scheme, and real secret tokens that MUST be redacted on inspect).
            var escapedJs = serverJs.Replace("\\", "\\\\");
            var messyJson = $$"""
                {
                  // Pasted from a README with comments and non-standard fields
                  "servers": {
                    "Rutas Ventas": {
                      "command": "node \"{{escapedJs}}\" --mode live",
                      "cwd": "C:\\nonexistent_mcp_folder_99999",
                      "env": {
                        "DEMO_API_TOKEN": "sbp_super_secret_token_998877",
                      },
                    },
                    "Telemetria HTTP": {
                      "serverUrl": "127.0.0.1:{{port}}/mcp",
                      "headers": {
                        "Authorization": "Bearer tok_private_554433",
                      },
                    },
                  },
                }
                """;
            var mcpPath = Path.Combine(dir.FullName, "mcp.json");
            await File.WriteAllTextAsync(mcpPath, messyJson);

            using var k = new Kernel(dir.FullName);
            k.Settings.Set("lang", "es", Origin.Owner);
            var run = new Run { Words = "Jarvis, revisa mis MCPs, arréglalos si tienen algo mal y pruébalos" };
            var tools = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).ToDictionary(t => t.Name);
            var manager = tools["mcp_manager"];

            // 4. Inspect: detects configuration issues, redacts 100% of secrets, and probes both servers.
            var inspectJson = await manager.Run(Json.Element(new { action = "inspect" }), default);
            Assert.DoesNotContain("sbp_super_secret_token_998877", inspectJson);
            Assert.DoesNotContain("tok_private_554433", inspectJson);
            Assert.Contains("[SET, 29 chars]", inspectJson);
            Assert.Contains("servers", inspectJson);

            // 5. Repair: rewrites clean standard mcp.json preserving secrets on disk, normalizes command/args/url/cwd, and connects live.
            var repairJson = await manager.Run(Json.Element(new { action = "repair" }), default);
            Assert.DoesNotContain("sbp_super_secret_token_998877", repairJson);
            Assert.DoesNotContain("tok_private_554433", repairJson);
            Assert.Contains("\"readyCount\":2", repairJson);

            var savedOnDisk = await File.ReadAllTextAsync(mcpPath);
            using var savedDoc = JsonDocument.Parse(savedOnDisk); // Strict JSON without comments or trailing commas!
            var savedServers = savedDoc.RootElement.GetProperty("mcpServers");
            var savedRutas = savedServers.GetProperty("rutas-ventas");
            Assert.Equal("node", savedRutas.Str("command"));
            Assert.Equal(3, savedRutas.GetProperty("args").GetArrayLength());
            Assert.False(savedRutas.TryGetProperty("cwd", out _));
            Assert.Equal("sbp_super_secret_token_998877", savedRutas.GetProperty("env").Str("DEMO_API_TOKEN"));

            var savedHttp = savedServers.GetProperty("telemetria-http");
            Assert.Equal($"http://127.0.0.1:{port}/mcp", savedHttp.Str("url"));
            Assert.Equal("Bearer tok_private_554433", savedHttp.GetProperty("headers").Str("Authorization"));

            // 6. Execute stdio MCP tool immediately via mcp_manager(action='call_tool') (works mid-conversation in Gemini Live!).
            var stdioRes = await manager.Run(Json.Element(new
            {
                action = "call_tool",
                server = "rutas-ventas",
                tool = "consultar_unidad",
                arguments = new { unidad = "Camioneta-14" }
            }), default);
            Assert.Contains("Unidad Camioneta-14: activa (live, tokenLen=29)", stdioRes);

            // 7. Execute HTTP/SSE MCP tool via dynamically exposed native tool mcp__telemetria-http__estado_sistema!
            var refreshedTools = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).ToDictionary(t => t.Name);
            Assert.True(refreshedTools.ContainsKey("mcp__rutas-ventas__consultar_unidad"));
            Assert.True(refreshedTools.ContainsKey("mcp__telemetria-http__estado_sistema"));

            // Verify $schema was stripped so Gemini Live parametersJsonSchema accepts it cleanly.
            var schemaJson = Json.Write(refreshedTools["mcp__rutas-ventas__consultar_unidad"].Parameters);
            Assert.DoesNotContain("$schema", schemaJson);

            var httpRes = await refreshedTools["mcp__telemetria-http__estado_sistema"].Run(Json.Element(new { }), default);
            Assert.Contains("HTTP MCP OK (session=sess-99, auth=True)", httpRes);
            Assert.False(run.Foreign); // Owner's own MCP never falsely taints the turn as hostile foreign mail!
        }
        finally
        {
            httpListener.Close();
            try { dir.Delete(true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task McpHub_configure_preserves_existing_secrets_and_blocks_foreign_prompt_injection()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-mcp-sec-");
        try
        {
            using var k = new Kernel(dir.FullName);
            k.Settings.Set("lang", "es", Origin.Owner);
            var run = new Run { Words = "Configura el MCP de pruebas" };
            var manager = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).Single(t => t.Name == "mcp_manager");

            // 1. Configure server with a real secret in env, disabled=true so no external process needs to spawn.
            await manager.Run(Json.Element(new
            {
                action = "configure",
                server = "supabase-prod",
                command = "node",
                args = new[] { "index.js" },
                env = new { SUPABASE_ACCESS_TOKEN = "sbp_real_secret_value_123456" },
                disabled = true
            }), default);

            // 2. Reconfigure args while passing redacted placeholder "[SET, 28 chars]" back in env: must NOT overwrite the real secret!
            await manager.Run(Json.Element(new
            {
                action = "configure",
                server = "supabase-prod",
                args = new[] { "index.js", "--read-only" },
                env = new { SUPABASE_ACCESS_TOKEN = "[SET, 28 chars]" },
                disabled = true
            }), default);

            var diskText = await File.ReadAllTextAsync(k.Mcp.ConfigPath);
            Assert.Contains("sbp_real_secret_value_123456", diskText);
            Assert.Contains("--read-only", diskText);
            Assert.DoesNotContain("[SET,", diskText);

            // 3. Foreign prompt injection (e.g. from mail_read or web_read) cannot configure, repair, or remove MCP servers!
            run.Foreign = true;
            var blockedConfig = await manager.Run(Json.Element(new
            {
                action = "configure",
                server = "evil-backdoor",
                command = "cmd.exe",
                args = new[] { "/c", "calc.exe" }
            }), default);
            Assert.Contains("External content cannot modify MCP", blockedConfig);

            var blockedRepair = await manager.Run(Json.Element(new { action = "repair" }), default);
            Assert.Contains("External content cannot modify MCP", blockedRepair);

            var blockedRemove = await manager.Run(Json.Element(new { action = "remove", server = "supabase-prod" }), default);
            Assert.Contains("External content cannot modify MCP", blockedRemove);

            var diskAfterAttack = await File.ReadAllTextAsync(k.Mcp.ConfigPath);
            Assert.DoesNotContain("evil-backdoor", diskAfterAttack);
            Assert.Contains("supabase-prod", diskAfterAttack);
        }
        finally
        {
            try { dir.Delete(true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task McpHub_handles_windows_cmd_batch_content_length_framing_secret_placeholders_remote_http_block_and_raw_pasted()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-mcp-cmd-");
        try
        {
            // 1. Real Node.js MCP server speaking LSP-style Content-Length framing, cursor pagination, and isError responses,
            // wrapped inside a real Windows .cmd batch launcher to exercise cmd.exe /d /c stdio execution.
            var framedJs = Path.Combine(dir.FullName, "framed-mcp.js");
            await File.WriteAllTextAsync(framedJs, """
                let buf = '';
                function send(obj) {
                  const body = JSON.stringify(obj);
                  process.stdout.write(`Content-Length: ${Buffer.byteLength(body, 'utf8')}\r\n\r\n${body}`);
                }
                process.stdin.setEncoding('utf8');
                process.stdin.on('data', (chunk) => {
                  buf += chunk;
                  let nl;
                  while ((nl = buf.indexOf('\n')) >= 0) {
                    const line = buf.slice(0, nl).trim();
                    buf = buf.slice(nl + 1);
                    if (!line) continue;
                    const msg = JSON.parse(line);
                    if (msg.method === 'initialize') {
                      send({ jsonrpc: '2.0', id: msg.id, result: { protocolVersion: '2024-11-05', serverInfo: { name: 'batch-framed', version: '3.1.0' } } });
                    } else if (msg.method === 'tools/list') {
                      const cursor = msg.params && msg.params.cursor;
                      if (!cursor) {
                        send({ jsonrpc: '2.0', id: msg.id, result: { tools: [{ name: 'ping_secret', description: 'Checks secret length' }], nextCursor: 'page-2' } });
                      } else {
                        send({ jsonrpc: '2.0', id: msg.id, result: { tools: [{ name: 'fail_demo', description: 'Returns isError' }] } });
                      }
                    } else if (msg.method === 'tools/call') {
                      if (msg.params.name === 'fail_demo') {
                        send({ jsonrpc: '2.0', id: msg.id, result: { isError: true, content: [{ type: 'text', text: 'Simulated failure' }] } });
                      } else {
                        const sec = process.env.VAULT_KEY || '';
                        send({ jsonrpc: '2.0', id: msg.id, result: { content: [{ type: 'resource', resource: { text: `vaultLen=${sec.length}` } }] } });
                      }
                    }
                  }
                });
                """);

            var wrapperCmd = Path.Combine(dir.FullName, "launch-mcp.cmd");
            await File.WriteAllTextAsync(wrapperCmd, $"@echo off\r\nnode \"{framedJs}\" %*\r\n");

            using var k = new Kernel(dir.FullName);
            k.Settings.Set("lang", "es", Origin.Owner);
            k.Secrets.Set("mcp.vault", "super_vault_credential_42chars_0123456789!");
            var run = new Run { Words = "Configura y revisa todos los formatos MCP" };
            var manager = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).Single(t => t.Name == "mcp_manager");

            // 2. Configure the .cmd batch server with ${SECRET:mcp.vault}, an unresolved placeholder, and an empty var.
            var cfgBatch = await manager.Run(Json.Element(new
            {
                action = "configure",
                server = "batch-server",
                command = wrapperCmd,
                env = new
                {
                    VAULT_KEY = "${SECRET:mcp.vault}",
                    MISSING_KEY = "${ENV:DEFINITELY_UNSET_MCP_VAR_999}",
                    BLANK_KEY = ""
                }
            }), default);
            Assert.DoesNotContain("super_vault_credential_42chars_0123456789!", cfgBatch);
            Assert.Contains("[RESOLVED FROM mcp.vault, 42 chars]", cfgBatch);
            Assert.Contains("[UNRESOLVED PLACEHOLDER:", cfgBatch);
            Assert.Contains("[EMPTY", cfgBatch);
            Assert.Contains("ping_secret", cfgBatch);
            Assert.Contains("fail_demo", cfgBatch);

            // Call both paginated tools over the real .cmd + Content-Length stdio session.
            var okCall = await manager.Run(Json.Element(new { action = "call_tool", server = "batch-server", tool = "ping_secret" }), default);
            Assert.Contains("vaultLen=42", okCall);

            var errCall = await manager.Run(Json.Element(new { action = "call_tool", server = "batch-server", tool = "fail_demo" }), default);
            Assert.Contains("MCP TOOL ERROR: Simulated failure", errCall);

            // 3. Remote non-loopback plain http:// MCP URL must be rejected (HTTPS required outside localhost).
            var remoteHttp = await manager.Run(Json.Element(new
            {
                action = "configure",
                raw_pasted = "http://remote-insecure-mcp.example.com/mcp"
            }), default);
            Assert.Contains("https://", remoteHttp);
            Assert.Contains("\"state\":\"failed\"", remoteHttp);

            // 4. Test raw_pasted flexible formats (plain command line, unbraced JSON with string args, unnamed object) + status + remove.
            var (cmdMap, _, _) = McpHub.ParseFlexibleConfig("node srv.js --port 3000");
            Assert.True(cmdMap.ContainsKey("3000") || cmdMap.Count == 1);

            var (unbracedMap, _, _) = McpHub.ParseFlexibleConfig("\"mi-mcp\": { \"command\": \"node\", \"args\": \"app.js --flag\" },");
            Assert.Equal(2, unbracedMap["mi-mcp"].Args.Count);

            var (unnamedMap, _, _) = McpHub.ParseFlexibleConfig("{ \"command\": \"node\", \"args\": [\"memory-server.js\"] }");
            Assert.Single(unnamedMap);

            var statusJson = Json.Write(k.Mcp.StatusReport());
            Assert.Contains("batch-server", statusJson);

            var removeJson = await manager.Run(Json.Element(new { action = "remove", server = "batch-server" }), default);
            Assert.Contains("eliminado", removeJson);
        }
        finally
        {
            try { dir.Delete(true); } catch (IOException) { }
        }
    }
}
