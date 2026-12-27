using System.Diagnostics;

namespace Itachi.Service;

// The HUD needs counts, never token values, tool definitions, filenames or account identifiers.
internal sealed class AccountSummary(Kernel k)
{
    internal sealed record Account(string Id, string State);
    internal sealed record Counts(int Ready, int Total);
    internal sealed record Snapshot(Account[] Accounts, Counts Mcp, Counts Skills);
    readonly object gate = new();
    Task<string>? login;
    long refresh;

    internal static string LoginState(int exit, string result) =>
        exit == 0 && result.Trim().Equals("Logged in using ChatGPT", StringComparison.OrdinalIgnoreCase)
            ? "connected" : result.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
                exit == 0 && result.Contains("API key", StringComparison.OrdinalIgnoreCase) ? "setup" : "unknown";

    internal static async Task<string> Probe(CancellationToken stop, string? home = null)
    {
        try
        {
            if (CodexJobs.Cli() is not { } exe) return "unavailable";
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                RedirectStandardOutput = true, RedirectStandardInput = true, ArgumentList = { "login", "status" }
            };
            if (home != null) start.Environment["CODEX_HOME"] = home;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var process = Process.Start(start);
            if (process == null) return "unknown";
            process.StandardInput.Close();
            using var cancel = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, error);
            return LoginState(process.ExitCode, (await output) + "\n" + (await error));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception) { return "unknown"; }
    }

    internal async Task<Snapshot> Read(CancellationToken stop)
    {
        Task<string> session;
        lock (gate)
        {
            if (login == null || login.IsCompleted && Environment.TickCount64 >= refresh)
            {
                refresh = Environment.TickCount64 + 30000;
                login = Task.Run(() => Probe(stop));
            }
            session = login;
        }
        var state = await session.WaitAsync(stop);
        var connections = k.Connectors ?? throw new InvalidOperationException("Connectors unavailable");
        Account Connector(string id) => new(id, connections.All.Single(x => x.Id == id).Missing() != null
            ? "setup" : connections.State(id) ?? "waiting");
        var mcp = k.Mcp.Connections();
        var library = k.Assistant.Goals.Skills;
        var guides = library.Installed();
        var tested = guides.Count(g => library.Status(g) is { IncludeTools: true } receipt &&
            receipt.Checks.Any(x => x.Ready && !string.IsNullOrWhiteSpace(x.TestedTool)));
        return new([Connector("github"), Connector("calendar"), Connector("drive"), new("chatgpt", state)],
            new(mcp.Connected, mcp.Configured), new(tested, guides.Count));
    }
}
