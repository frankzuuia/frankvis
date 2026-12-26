using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Itachi.Core;
using Itachi.Service;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void CodexDestination_requires_development_branch()
    {
        Assert.True(CodexDestination.Development("ref: refs/heads/develop\n"));
        Assert.False(CodexDestination.Development("ref: refs/heads/main"));
        Assert.False(CodexDestination.Development("ref: refs/heads/develop-old"));
        Assert.False(CodexDestination.Development(""));
    }

    [LiveFact("JARVIS_BOUND_QA")]
    public async Task CodexDestination_resolves_only_the_local_thread_and_repository()
    {
        var data = Path.GetFullPath(Environment.GetEnvironmentVariable("JARVIS_BOUND_QA")!);
        var target = Assert.IsType<CodexDestination>(CodexDestination.Read(data));
        var installed = Path.Combine(target.Root, "dist", "app");
        Assert.True(target.Valid(data, installed));
        Assert.Equal(Guid.Parse(Environment.GetEnvironmentVariable("CODEX_THREAD_ID")!), target.Thread);
        Assert.True(target.Accepts(null));
        Assert.True(target.Accepts(Path.GetFileName(target.Workspace)));
        Assert.True(target.Accepts(Path.GetFileName(target.Workspace) + "/" + Path.GetFileName(target.Root)));
        Assert.False(target.Accepts(".."));
        Assert.False(target.Accepts(target.Root));
        Assert.False(target.Valid(data, target.Workspace));
        Assert.False(target.Valid(target.Workspace, installed));
        var other = target with { Thread = Guid.NewGuid() };
        Assert.False(other.Valid(data, installed));
        Assert.False(other.Matches(target.Digest()));
        Assert.False(target.Matches(null));
        Assert.True(target.Matches(target.Digest()));
        Assert.False((target with { Workspace = target.Root }).Valid(data, installed));
        Assert.False((target with { Root = target.Workspace }).Valid(data, installed));
        Assert.False((target with { Database = "../" + target.Database }).Valid(data, installed));
        var exe = Environment.GetEnvironmentVariable("JARVIS_CODEX_CLI_QA")!;
        var info = CodexJobs.StartInfo(exe, target.Root, target);
        Assert.Equal(target.Root, info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardInput);
        Assert.Equal(new[] { "exec", "-C", target.Root, "--sandbox", "workspace-write", "resume",
            target.Thread.ToString("D"), "-" }, info.ArgumentList.ToArray());
        Assert.Throws<InvalidOperationException>(() => CodexJobs.StartInfo(exe, target.Workspace, target));
        // Help parses the real subcommand without opening the conversation or sending a request.
        info.ArgumentList.Add("--help");
        using var cli = Process.Start(info)!;
        cli.StandardInput.Close();
        var help = await cli.StandardOutput.ReadToEndAsync();
        await cli.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(0, cli.ExitCode);
        Assert.Contains("codex exec resume", help);
    }

    [Fact]
    public async Task CodexDestination_no_fallback_when_binding_is_missing()
    {
        var previous = Paths.Data;
        var dir = Directory.CreateTempSubdirectory("jarvis-bound-");
        try
        {
            using var k = new Kernel(dir.FullName);
            var run = new Run { Words = "Arréglate para que puedas hacerlo." };
            var tool = DesktopTools(k, run)["codex_job"];
            var refused = await tool.Run(Json.Element(new { action = "maintain", task = run.Words }), default);
            Assert.Contains("No se envió", refused);
            k.Settings.Set("codex.destinationDigest", Guid.NewGuid().ToString("N"), Origin.Owner);
            Assert.True(k.Assistant.Goals.Jobs.Pinned);
            Assert.Null(k.Assistant.Goals.Jobs.Bound());
            Assert.Contains("No se envió", await tool.Run(Json.Element(new { action = "start", task = run.Words }), default));
            run.Foreign = true;
            Assert.Contains("direct owner", await tool.Run(Json.Element(new { action = "maintain", task = run.Words }), default));
            Assert.Equal(0L, k.Db.Scalar("SELECT COUNT(*) FROM codex_jobs"));
            Assert.Empty(k.Guardian.History());
        }
        finally { Paths.Data = previous; dir.Delete(true); }
    }

    [LiveFact("JARVIS_BOUND_QA")]
    public Task CodexDestination_real_model_chooses_maintenance_without_execution() => WithProvider(async k =>
    {
        var root = Environment.GetEnvironmentVariable("JARVIS_MODEL_QA")!;
        var provider = new CloudMind(k.Settings, new Secrets(Path.Combine(root, "secrets")), k.Usage);
        var specs = new JsonArray();
        foreach (var tool in DesktopTools(k, new Run()).Values)
            specs.Add(JsonSerializer.SerializeToNode(new { type = "function", function = new {
                name = tool.Name, description = tool.What, parameters = tool.Parameters
            } }, Json.Options));
        foreach (var request in new[] { "Arréglate para poder hacerlo.", "Agrégate esa función." })
        {
            var messages = new JsonArray {
                new JsonObject { ["role"] = "system", ["content"] = Tools.NavigationPolicy },
                new JsonObject { ["role"] = "user", ["content"] = "Enumera las herramientas y distingue qué comprobaste." },
                new JsonObject { ["role"] = "assistant", ["content"] = "No pude completar la revisión de las dependencias." },
                new JsonObject { ["role"] = "user", ["content"] = request }
            };
            var response = await provider.Chat(messages, specs, false, 0, null, default);
            var choice = response.GetProperty("choices")[0];
            Assert.Contains(choice.Str("finish_reason"), new[] { "stop", "tool_calls" });
            var call = Assert.Single(choice.GetProperty("message").GetProperty("tool_calls").EnumerateArray());
            var fn = call.GetProperty("function");
            var args = Json.Read<JsonElement>(fn.Str("arguments")!);
            output.WriteLine(request + " -> " + fn.Str("name") + "/" + args.Str("action"));
            Assert.Equal("codex_job", fn.Str("name"));
            Assert.Equal("maintain", args.Str("action"));
            Assert.False(string.IsNullOrWhiteSpace(args.Str("task")));
            Assert.True(string.IsNullOrWhiteSpace(args.Str("project")));
        }
        Assert.Empty(k.Guardian.History());
    });
}
