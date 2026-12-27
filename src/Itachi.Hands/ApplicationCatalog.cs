using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Itachi.Core;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

public sealed partial class HandsService
{
    // Only the catalog can create a launch target. Neither a path nor shortcut arguments cross the model boundary.
    public sealed class ApplicationTarget
    {
        public string Name { get; }
        internal string Id { get; }
        internal string? Fingerprint { get; }
        public string Identity => Ids.Hash(Id + "\n" + Fingerprint);
        public string Source => Fingerprint == null ? Environment.SpecialFolder.Programs.ToString() :
            Path.GetFileName(Path.GetDirectoryName(Id)) ?? "";
        internal ApplicationTarget(string name, string id, string? fingerprint) =>
            (Name, Id, Fingerprint) = (name, id, fingerprint);

        public bool SameAs(ApplicationTarget other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Id, other.Id) && Fingerprint == other.Fingerprint;
    }

    // Some installers create the same shortcut twice. Different profiles, arguments or working directories matter.
    static string Signature(ApplicationTarget app)
    {
        if (app.Fingerprint == null || ReadShortcut(app.Id) is not { } item) return app.Identity;
        return Ids.Hash(Json.Write(new { app.Name, path = item.Path, args = item.Arguments, folder = item.Folder }));
    }

    static (string Path, string Arguments, string Folder)? ReadShortcut(string file)
    {
        object? shell = null, link = null;
        try
        {
            if (System.Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
            shell = Activator.CreateInstance(type);
            link = ((dynamic)shell!).CreateShortcut(file);
            dynamic shortcut = link;
            string path = shortcut.TargetPath;
            return Path.IsPathFullyQualified(path) ? (path, (string)shortcut.Arguments, (string)shortcut.WorkingDirectory) : null;
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        { return null; }
        finally
        {
            if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    // Only a direct, argument-free executable identifies a reusable app window.
    // Launchers with arguments can select different profiles, documents or emulator packages.
    internal static string? ReusableExecutable(string shortcut)
    {
        if (ReadShortcut(shortcut) is not { } item || !string.IsNullOrWhiteSpace(item.Arguments) ||
            !item.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(item.Path)) return null;
        return Path.GetFullPath(item.Path);
    }

    static string? Fingerprint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Compare every word span, so surrounding speech need not be removed by a language-specific parser.
    // This only retrieves names. A spelling distance never authorizes an approximate launch.
    static double Proximity(string[] words, string name)
    {
        var label = Match.Norm(name).Replace(" ", "");
        if (label.Length == 0) return 0;
        double best = 0;
        for (int i = 0; i < words.Length; i++)
        {
            var span = "";
            for (int j = i; j < words.Length; j++)
            {
                span += words[j];
                if (span.Length > label.Length * 2) break;
                var length = Math.Max(span.Length, label.Length);
                if (Math.Abs(span.Length - label.Length) * 2 >= length) continue;
                var d = Match.Distance(span, label);
                if (d == 99 || d * 2 >= length) continue;
                best = Math.Max(best, 1 - (double)d / length);
            }
        }
        return best;
    }

    public static IReadOnlyList<ApplicationTarget> FindApplications(string spoken, CancellationToken c = default)
    {
        var query = Match.Norm(spoken);
        if (query.Length == 0) return [];
        var words = query.Split(' ');
        var shortcuts = DesktopLinks().Concat(MenuLinks()).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var links = shortcuts.Select(x => Match.Norm(x.Name)).ToHashSet();
        var catalog = shortcuts.Concat(Apps().Where(a => !links.Contains(Match.Norm(a.Name)) && Launchable(a.Name)));
        var ranked = new List<((string Name, string Id) App, double Score)>();
        foreach (var item in catalog)
        {
            c.ThrowIfCancellationRequested();
            var score = Proximity(words, item.Name);
            if (score > 0) ranked.Add((item, score));
        }
        var shortlist = new List<ApplicationTarget>();
        foreach (var group in ranked.GroupBy(x => x.Score).OrderByDescending(g => g.Key))
        {
            foreach (var (item, _) in group)
            {
                c.ThrowIfCancellationRequested();
                var shortcut = links.Contains(Match.Norm(item.Name));
                var hash = shortcut ? Fingerprint(item.Id) : null;
                if (!shortcut || hash != null) shortlist.Add(new(item.Name, item.Id, hash));
            }
            if (shortlist.Count > 0) break;
        }
        return shortlist.Count < 2 ? shortlist : shortlist.DistinctBy(Signature).ToArray();
    }

    public static ApplicationTarget? ShortcutTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        string full;
        try { full = Path.GetFullPath(path); } catch (ArgumentException) { return null; }
        var match = DesktopLinks().Concat(MenuLinks()).FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Id), full, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Id)) return null;
        return Fingerprint(match.Id) is { } hash ? new(match.Name, match.Id, hash) : null;
    }

    public static bool DirectApplication(string name) =>
        Nick.ContainsKey(Match.Norm(name)) || WebNick.ContainsKey(Match.Norm(name)) ||
        Itachi.Core.Mind.BrowserCommand.Read("abre " + name) != null;

    public static async Task<Outcome> OpenApplication(ApplicationTarget target, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        if (!InputArmed) return new(false, "El control de aplicaciones está desactivado en esta sesión.");
        var current = await Task.Run(() => FindApplications(target.Name, c), c);
        if (!current.Any(target.SameAs))
            return new(false, $"El acceso de {target.Name} cambió o ya no está disponible.");
        double Score(string name) => Match.Score(target.Name, name);
        if (Desk.Find(target.Name) is { } up && !IsPrivateBrowserWindow(up.App, up.Title) &&
            (Score(Desk.Name(up)) >= .9 || Score(up.App) >= .9))
        {
            var focused = await Desk.Present(up, c);
            return new(focused, focused ? $"{target.Name} está al frente." : $"{target.Name} sigue en segundo plano.", focused);
        }
        return await LaunchInstalled((target.Name, target.Id), Score, c);
    }
}
