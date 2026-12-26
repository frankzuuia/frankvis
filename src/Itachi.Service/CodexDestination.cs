using Itachi.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Itachi.Service;

// Installed locally by the owner. Tool calls cannot supply a thread, a working directory or a branch.
internal sealed record CodexDestination(string Root, string Workspace, Guid Thread, string Home, string Database)
{
    internal const string Binding = "codex-project.json";
    internal string Digest() => Ids.Hash(Json.Write(this));
    internal bool Matches(string? digest) => !string.IsNullOrEmpty(digest) && digest == Digest();
    internal static bool Development(string head) => head.Trim() == "ref: refs/heads/develop";
    static string Full(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var local = value.StartsWith(@"\\?\", StringComparison.Ordinal) ? value[4..] : value;
        if (!Path.IsPathFullyQualified(local) || local.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Se requiere una carpeta local.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(local));
    }
    static bool Same(string a, string b) => Full(a).Equals(Full(b), StringComparison.OrdinalIgnoreCase);
    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static bool LocalPath(string path)
    {
        for (var folder = new DirectoryInfo(path); folder != null; folder = folder.Parent)
            if (!folder.Exists || !Plain(folder.FullName)) return false;
        return true;
    }

    internal static CodexDestination? Read(string data)
    {
        try
        {
            var file = Path.Combine(data, Binding);
            return LocalPath(data) && Plain(file) ? Json.Read<CodexDestination>(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }

    internal bool Valid(string data, string executableFolder)
    {
        try
        {
            if (Thread == Guid.Empty || string.IsNullOrWhiteSpace(Database) || Database != Path.GetFileName(Database) ||
                !Database.StartsWith("state_", StringComparison.Ordinal) || !Database.EndsWith(".sqlite", StringComparison.Ordinal))
                return false;
            var root = Full(Root);
            if (!Same(Path.Combine(root, "data"), data) || Directory.GetParent(root) is not { } parent || !Same(parent.FullName, Workspace)
                || !LocalPath(executableFolder) || !LocalPath(Home)
                || !Full(executableFolder).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
            var git = Path.Combine(root, ".git");
            var head = Path.Combine(git, "HEAD");
            if (!LocalPath(git) || !Plain(head) || !File.Exists(Path.Combine(root, "itachi.root"))
                || !Development(File.ReadAllText(head))) return false;
            var file = Path.Combine(Home, Database);
            if (!Plain(file)) return false;
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
            }.ToString());
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = "SELECT cwd,rollout_path FROM threads WHERE id=$id AND archived=0";
            query.Parameters.AddWithValue("$id", Thread.ToString("D"));
            using var rows = query.ExecuteReader();
            if (!rows.Read()) return false;
            var cwd = rows.GetString(0);
            var rollout = Full(rows.GetString(1));
            return (Same(cwd, Workspace) || Same(cwd, root)) &&
                rollout.StartsWith(Path.Combine(Full(Home), "sessions") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(rollout).EndsWith(Thread.ToString("D") + ".jsonl", StringComparison.OrdinalIgnoreCase)
                && File.Exists(rollout) && Plain(rollout) && LocalPath(Path.GetDirectoryName(rollout)!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or SqliteException or InvalidOperationException or InvalidCastException or NotSupportedException) { return false; }
    }

    internal bool Accepts(string? requested)
    {
        var project = requested?.Trim().Replace('\\', '/');
        var repo = Path.GetFileName(Root);
        var workspace = Path.GetFileName(Workspace);
        return string.IsNullOrEmpty(project) || new[] { repo, workspace, workspace + "/" + repo }
            .Contains(project, StringComparer.OrdinalIgnoreCase);
    }
}
