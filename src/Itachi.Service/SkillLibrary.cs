using System.Collections.Concurrent;
using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;

namespace Itachi.Service;

// Store reviewed text separately from provisioned runtimes. Guide code is never executed.
internal sealed partial class SkillLibrary(string data)
{
    internal sealed record Guide(string Name, string Description, string Source, string Body)
    {
        public string Key => Ids.Hash(Json.Write(new { Name, Description, Source, Body }));
    }

    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2_000_000,
        DefaultRequestHeaders = { { "User-Agent", "Jarvis-Skill-Catalog" } }
    };
    const string Public = "https://api.github.com/repos/openai/skills/contents/skills/.curated";
    readonly string home = Path.Combine(data, "skills");
    readonly ConcurrentDictionary<string, Guide> choices = new();
    readonly ConcurrentDictionary<string, string> online = new();
    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static EnumerationOptions Options => new() { RecurseSubdirectories = true, IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden };
    static Guide? Parse(string source, string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        if (lines.Length < 4 || lines[0].Trim('\uFEFF', ' ') != "---") return null;
        var end = Array.IndexOf(lines, "---", 1);
        if (end < 2) return null;
        string Meta(string key) => lines[1..end].FirstOrDefault(l => l.StartsWith(key + ":", StringComparison.Ordinal))?
            [(key.Length + 1)..].Trim().Trim('"', '\'') ?? "";
        var name = Meta("name");
        if (name.Length == 0 || name.Any(char.IsControl)) return null;
        return new(name, Meta("description"), source, text);
    }

    internal List<Guide> Installed()
    {
        List<Guide> result = [];
        if (!Directory.Exists(home) || !Plain(home)) return result;
        foreach (var path in Directory.EnumerateFiles(home, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (!Plain(path) || new FileInfo(path).Length > 4_000_000) continue;
                var g = Json.Read<Guide>(File.ReadAllText(path));
                if (g != null && g.Key == Path.GetFileNameWithoutExtension(path) && g.Body != null && Parse(g.Source, g.Body) == g)
                    result.Add(g);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    internal async Task<string> Search(string query, CancellationToken c, bool localOnly = false)
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sources = new[] { Path.Combine(user, ".codex", "skills"), Path.Combine(user, ".agents", "skills"),
            Path.Combine(user, ".codex", "plugins", "cache") };
        var all = new Dictionary<string, Guide>();
        foreach (var root in sources.Where(Directory.Exists).Where(Plain))
        foreach (var path in Directory.EnumerateFiles(root, "SKILL.md", Options))
        {
            c.ThrowIfCancellationRequested();
            try
            {
                if (new FileInfo(path).Length > 512_000 || !Plain(path)) continue;
                var relative = Path.GetRelativePath(user, path);
                var g = Parse(relative, await File.ReadAllTextAsync(path, c));
                if (g == null) continue;
                all.TryAdd(Ids.Hash(g.Body), g);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var candidates = new List<(string id, string name, string description, string source)>();
        foreach (var g in all.Values)
        {
            choices[g.Key] = g;
            candidates.Add((g.Key, g.Name, g.Description, g.Source));
        }
        var offline = false;
        if (!localOnly) try
        {
            var catalog = Json.Read<JsonElement>(await Client.GetStringAsync(Public, c));
            foreach (var dir in catalog.EnumerateArray())
            {
                if (dir.Str("type") != "dir" || dir.Str("name") is not { Length: > 0 } n ||
                    !n.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) continue;
                var id = Ids.Hash(Public + "/" + n);
                online[id] = n;
                candidates.Add((id, n, "", "openai/skills"));
            }
        }
        catch (Exception ex) when (!c.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
        { offline = true; }
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int Score((string id, string name, string description, string source) item) =>
            words.Count(w => (item.name + " " + item.description).Contains(w, StringComparison.OrdinalIgnoreCase));
        var ranked = candidates.OrderByDescending(Score).ToList();
        return Json.Write(new { offline, matches = ranked.Where(x => Score(x) > 0).Select(x => new { id = x.id[..16], x.name, x.description, x.source }),
            catalog = ranked.Select(x => new { id = x.id[..16], x.name, source = x.source.Split(Path.DirectorySeparatorChar)[0] }) });
    }

    internal async Task<Guide?> Preview(string id, CancellationToken c)
    {
        if (id.Length < 16) return null;
        var matches = choices.Keys.Concat(online.Keys).Where(k => k.StartsWith(id, StringComparison.Ordinal)).Distinct().ToArray();
        if (matches.Length != 1) return null;
        if (choices.TryGetValue(matches[0], out var local)) return local;
        if (!online.TryGetValue(matches[0], out var n)) return null;
        var url = "https://raw.githubusercontent.com/openai/skills/main/skills/.curated/" + n + "/SKILL.md";
        var body = await Client.GetStringAsync(url, c);
        var remote = body.Length <= 512_000 ? Parse(url, body) : null;
        if (remote != null) choices[remote.Key] = remote;
        return remote;
    }

    internal sealed record Requirement(string Kind, string Name, string Evidence, string? Version = null);
    internal sealed record Plan(Guide Guide, Requirement[] Needs)
    {
        internal string Digest => Ids.Hash(Json.Write(new { Guide.Key, Needs }));
    }
    internal sealed record Display(Plan[] Plans, Guid Turn, DateTime Expires);
    Display? displayed;
    internal void Show(Plan[] plans, Guid turn) =>
        Interlocked.Exchange(ref displayed, new(plans, turn, DateTime.UtcNow.AddMinutes(10)));
    internal void Forget() => Interlocked.Exchange(ref displayed, null);
    internal bool Showing(Guid turn) => Volatile.Read(ref displayed)?.Turn == turn;
    internal Display? Pending(Guid turn)
    {
        var view = Volatile.Read(ref displayed);
        return view != null && view.Expires > DateTime.UtcNow && view.Turn != turn ? view : null;
    }
    internal bool Consume(Display view) => view.Expires > DateTime.UtcNow &&
        ReferenceEquals(Interlocked.CompareExchange(ref displayed, null, view), view);

    internal Outcome Install(Guide g)
    {
        if (!choices.TryGetValue(g.Key, out var known) || known != g) return new(false, "La guía no se ha inspeccionado.");
        Directory.CreateDirectory(home);
        if (!Plain(home)) return new(false, "El destino no es una carpeta local normal.");
        var final = Path.Combine(home, g.Key + ".json");
        var temp = Path.Combine(home, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!File.Exists(final))
            {
                using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                    writer.Write(Json.Write(g));
                File.Move(temp, final, false);
            }
            return Installed().Contains(g) ? new(true, $"Guía {g.Name} guardada y comprobada.", true)
                : new(false, "No pude verificar la guía instalada.");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
