using System.Text.Json;
using Itachi.Core;

namespace Itachi.Service;

internal sealed partial class SkillLibrary
{
    internal sealed record PublicHit(string Id, string Name, string Source, string Description);
    internal sealed record PublicResults(PublicHit[] Matches, string[] Searched, string[] Unavailable);
    sealed record Repository(string Name, string? Skill);
    static bool Part(string name) => name.Length is > 0 and <= 120 && name is not "." and not ".." &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_');

    internal static bool RepoName(string? name) => name?.Split('/') is [var owner, var repo] && Part(owner) && Part(repo);
    internal static string? Publisher(Guide guide)
    {
        if (!Uri.TryCreate(guide.Source, UriKind.Absolute, out var url) || !PublicManifest(url)) return null;
        var parts = url.AbsolutePath.Trim('/').Split('/');
        return url.IdnHost == "raw.githubusercontent.com" && parts.Length >= 4
            ? parts[0] + "/" + parts[1] : url.IdnHost;
    }
    internal static bool GuidePath(string? path) => path != null && path.Split('/') is [.., "SKILL.md"] &&
        path.Split('/').All(Part);
    static bool SourceError(Exception e) => e is HttpRequestException or IOException or JsonException
        or TimeoutException or OperationCanceledException or InvalidOperationException or KeyNotFoundException or ArgumentException;

    internal static bool PublicTopic(string topic) => !string.IsNullOrWhiteSpace(topic) && !InlineSearch.ContainsSecretOrPath(topic) &&
        !topic.Any(char.IsControl) && topic.IndexOfAny(['\\', ':', '@', '?', '&', '=', '#']) < 0 && !topic.StartsWith('/');

    static async Task<List<Repository>> DirectoryHits(string topic, CancellationToken c)
    {
        var json = Json.Read<JsonElement>(await Client.GetStringAsync(
            "https://skills.sh/api/search?q=" + Uri.EscapeDataString(topic) + "&limit=12", c));
        var hits = new List<Repository>();
        foreach (var row in json.GetProperty("skills").EnumerateArray())
            if (row.Str("source") is { } source && RepoName(source) && row.Str("skillId") is { } id && Part(id))
                hits.Add(new(source, id));
        return hits;
    }

    static async Task<List<Repository>> GithubHits(string topic, CancellationToken c)
    {
        if (RepoName(topic)) return [new(topic, null)];
        var json = Json.Read<JsonElement>(await Client.GetStringAsync(
            "https://api.github.com/search/repositories?q=" + Uri.EscapeDataString(topic + " agent skill") + "&per_page=8", c));
        var hits = new List<Repository>();
        foreach (var row in json.GetProperty("items").EnumerateArray())
            if (row.Str("full_name") is { } repo && RepoName(repo) && row.Bool("archived") != true && row.Bool("disabled") != true)
                hits.Add(new(repo, null));
        return hits;
    }

    static async Task<List<Guide>> RepositoryGuides(string repo, HashSet<string> names, bool any, string topic, CancellationToken c)
    {
        var tree = Json.Read<JsonElement>(await Client.GetStringAsync(
            $"https://api.github.com/repos/{repo}/git/trees/HEAD?recursive=1", c));
        var revision = tree.Str("sha");
        if (revision == null || revision.Length is not (40 or 64) || !revision.All(char.IsAsciiHexDigit)) return [];
        var paths = tree.GetProperty("tree").EnumerateArray().Where(x => x.Str("type") == "blob" &&
            x.Str("mode") is "100644" or "100755" && x.Num("size") is > 0 and <= 512000).Select(x => x.Str("path"))
            .OfType<string>().Where(GuidePath).ToArray();
        string Slug(string path) => path.Split('/') is [.., var name, _] ? name : repo.Split('/')[1];
        var words = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var selected = paths.Where(p => names.Contains(Slug(p)) || any && (paths.Length == 1 || RepoName(topic) ||
            words.Any(word => Slug(p).Contains(word, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(p => names.Contains(Slug(p))).ThenBy(p => p.Length);
        var guides = new List<Guide>();
        foreach (var path in selected.Take(3))
        {
            c.ThrowIfCancellationRequested();
            var source = $"https://raw.githubusercontent.com/{repo}/{revision}/{path}";
            var body = await Client.GetStringAsync(source, c);
            if (body.Length <= 512000 && Parse(source, body) is { } guide &&
                !string.IsNullOrWhiteSpace(guide.Description) && guide.Name.Length <= 128 &&
                guide.Name.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' or ' ')) guides.Add(guide);
        }
        return guides;
    }

    internal static bool PublicManifest(Uri u) => u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps &&
        u.IsDefaultPort && u.UserInfo.Length == 0 && !u.IsLoopback && u.HostNameType == UriHostNameType.Dns &&
        u.Host.Contains('.') && u.Query.Length == 0 && u.Fragment.Length == 0 && GuidePath(u.AbsolutePath.TrimStart('/'));

    internal async Task<PublicResults> Discover(string topic, string scope, CancellationToken c, InlineSearch? web = null)
    {
        if (!PublicTopic(topic)) throw new ArgumentException("Usa únicamente el tema público de la guía.");
        var sources = new List<string>();
        var failed = new List<string>();
        var candidates = new List<Repository>();
        async Task Source(string name, Func<string, CancellationToken, Task<List<Repository>>> search)
        {
            try { candidates.AddRange(await search(topic, c)); sources.Add(name); }
            catch (Exception e) when (!c.IsCancellationRequested && SourceError(e)) { failed.Add(name); }
        }
        var links = new List<Uri>();
        var research = scope != "github" && web != null
            ? web.Answer($"Find the public agent skill for {topic}. Cite direct SKILL.md URLs and GitHub repository URLs only.", "es", c, links)
            : null;
        if (scope != "github") await Source("skills.sh", DirectoryHits);
        await Source("GitHub", GithubHits);
        var matches = new List<PublicHit>();
        var seen = new HashSet<string>();
        if (research != null)
        {
            try
            {
                var result = await research;
                if (!result.Ok || links.Count == 0) failed.Add("web");
                else sources.Add("web");
            }
            catch (Exception e) when (!c.IsCancellationRequested && SourceError(e)) { failed.Add("web"); }
            c.ThrowIfCancellationRequested();
            foreach (var url in links.Distinct())
            {
                var parts = url.AbsolutePath.Trim('/').Split('/');
                if (url.IdnHost is "github.com" or "raw.githubusercontent.com" && parts.Length >= 2 &&
                    RepoName(parts[0] + "/" + parts[1]))
                {
                    candidates.Add(new(parts[0] + "/" + parts[1], parts.Length >= 4 && parts[^1] == "SKILL.md" ? parts[^2] : null));
                    continue;
                }
                if (!PublicManifest(url)) continue;
                try
                {
                    var body = await Web.Text(url.AbsoluteUri, 512000, c);
                    if (Parse(url.AbsoluteUri, body) is not { } guide || !Part(guide.Name) ||
                        string.IsNullOrWhiteSpace(guide.Description) || !seen.Add(Ids.Hash(body))) continue;
                    choices[guide.Key] = guide;
                    matches.Add(new(guide.Key[..16], guide.Name, guide.Source, guide.Description));
                }
                catch (Exception e) when (!c.IsCancellationRequested && SourceError(e)) { failed.Add(url.IdnHost); }
            }
        }
        foreach (var group in candidates.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            c.ThrowIfCancellationRequested();
            var names = group.Select(x => x.Skill).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            try
            {
                var guides = await RepositoryGuides(group.Key, names, group.Any(x => x.Skill == null), topic, c);
                foreach (var guide in guides)
                {
                    if (!seen.Add(Ids.Hash(guide.Body))) continue;
                    choices[guide.Key] = guide;
                    matches.Add(new(guide.Key[..16], guide.Name, guide.Source, guide.Description));
                }
            }
            catch (Exception e) when (!c.IsCancellationRequested && SourceError(e)) { failed.Add(group.Key); }
            // A panel has one title, one installation note and room for four candidate cards.
            if (matches.Count >= 4) break;
        }
        return new([.. matches.Take(4)], [.. sources], [.. failed]);
    }
}
