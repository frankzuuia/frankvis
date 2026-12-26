using System.Diagnostics;
using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Itachi.Tests;

[CollectionDefinition(nameof(ApplicationResolutionTests), DisableParallelization = true)]
public sealed class ApplicationCollection { }

[Collection(nameof(ApplicationResolutionTests))]
public sealed partial class ApplicationResolutionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Ruvik", 0)]
    [InlineData("Rujavick", 0)]
    [InlineData("Rohavik", .78)]
    [InlineData("Ruhavik", 1)]
    public void Window_and_button_scoring_is_unchanged(string heard, double original) =>
        Assert.Equal(original, Itachi.Hands.Match.Score(heard, "Ruhavik"));

    [Theory]
    [InlineData("length", "option_0", 1, false)]
    [InlineData("max_tokens", "option_0", 1, false)]
    [InlineData("content_filter", "option_0", 1, false)]
    [InlineData("tool_calls", "option_0", 2, false)]
    [InlineData("tool_calls", "option_1", 1, false)]
    [InlineData("tool_calls", "../run.exe", 1, false)]
    [InlineData("tool_calls", "previous", 1, false)]
    [InlineData("tool_calls", "option_0", 1, true)]
    [InlineData("stop", "option_0", 1, true)]
    public void Selection_contract(string finish, string key, int count, bool valid)
    {
        var call = new { function = new { name = "resolve_application", arguments = Json.Write(new { choice = key }) } };
        var input = Json.Element(new { finish_reason = finish, message = new { tool_calls = Enumerable.Repeat(call, count) } });
        Assert.Equal(valid ? key : null, Cortex.ReadApplicationChoice(input, ["option_0"]));
    }

    [Theory]
    [InlineData("resolve_application", "{")]
    [InlineData("resolve_application", "{\"choice\":null}")]
    [InlineData("resolve_application", "{\"choice\":\"option_0\",\"path\":\"other\"}")]
    [InlineData("resolve_application", "{\"choice\":\"option_0\",\"choice\":\"option_0\"}")]
    [InlineData("app_open", "{\"choice\":\"option_0\"}")]
    public void Reject_invalid_or_overprivileged_calls(string name, string arguments)
    {
        var input = Json.Element(new { finish_reason = "tool_calls", message = new {
            tool_calls = new[] { new { function = new { name, arguments } } }
        } });
        Assert.Null(Cortex.ReadApplicationChoice(input, ["option_0"]));
    }

    [Fact]
    public async Task Concurrent_requests_share_one_task_until_turn_ends()
    {
        var turn = new Run();
        int executions = 0;
        Task<Reply> Count() => Task.FromResult(new Reply(Interlocked.Increment(ref executions).ToString()));
        var group = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ =>
            Task.Run(() => turn.OncePerApplication("same", Count))));
        Assert.All(group, item => Assert.Same(group[0], item));
        Assert.Equal(1, executions);
        await turn.OncePerApplication("different", Count);
        Assert.Equal(2, executions);
        turn.Turn();
        await turn.OncePerApplication("same", Count);
        Assert.Equal(3, executions);
    }

    [Fact]
    public async Task Cancelled_action_is_not_replayed_during_the_same_turn()
    {
        var run = new Run();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var cancelled = run.OncePerApplication("requested", () => Task.FromCanceled<Reply>(source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Same(cancelled, run.OncePerApplication("requested", () => throw new InvalidOperationException()));
    }

    [Fact]
    public void Empty_request_does_not_offer_an_application() =>
        Assert.Empty(HandsService.FindApplications("    "));

    [Fact]
    public async Task Actual_catalog_preserves_identity_and_rejects_disarmed_execution()
    {
        var programs = HandsService.Shortcuts(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
        var label = programs.First(p => p.Name.Length > 0).Name;
        var apps = HandsService.FindApplications(label);
        var target = apps.First(x => x.Name == label);
        Assert.Contains(HandsService.FindApplications(label), target.SameAs);
        Assert.False(HandsService.InputArmed);
        Assert.False((await HandsService.OpenApplication(target, default)).Ok);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HandsService.OpenApplication(target, new(true)));
    }

    sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute(string variable)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
                Skip = $"Requires explicit opt-in via {variable}.";
        }
    }

    [LiveFact("JARVIS_CATALOG_QA")]
    public void Recorded_variants_retrieve_the_actual_desktop_shortcut()
    {
        var original = Assert.Single(HandsService.FindApplications("Ruhavik"));
        foreach (var name in new[] { "Ruvik", "Rujavick", "Rohavik", "R U H A V I K", "que abriste hace rato de Ruvik" })
        {
            var candidate = Assert.Single(HandsService.FindApplications(name));
            Assert.True(original.SameAs(candidate), name);
            Assert.Equal("Ruhavik", candidate.Name);
            Assert.DoesNotContain(".lnk", Json.Write(candidate), StringComparison.OrdinalIgnoreCase);
        }
    }

    // Use the configured provider with a disposable ledger. The encrypted store stays in its original directory.
    static async Task WithProvider(Func<Kernel, Task> action)
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("JARVIS_MODEL_QA")!);
        var folder = Directory.CreateTempSubdirectory("jarvis-catalog-");
        var previous = Paths.Data;
        try
        {
            using var read = new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource = Path.Combine(root, "itachi.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            read.Open();
            using var kernel = new Kernel(folder.FullName, minds: k =>
            {
                using var query = read.CreateCommand();
                query.CommandText = "SELECT key,value FROM settings WHERE key IN ('mind.cloud','cloud.provider','gemini.model','cloud.model.gemini','lang','cloud.day','gemini.day')";
                using var settings = query.ExecuteReader();
                while (settings.Read()) k.Settings.Set(settings.GetString(0), settings.GetString(1), Origin.Owner);
                Assert.True(k.Settings.Flag("mind.cloud"));
                var provider = new CloudMind(k.Settings, new Secrets(Path.Combine(root, "secrets")), k.Usage);
                Assert.Equal("gemini", provider.Chosen.Id);
                Assert.True(provider.Available);
                return [provider];
            });
            await action(kernel);
        }
        finally
        {
            Paths.Data = previous;
            folder.Delete(true);
        }
    }

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Real_provider_selects_without_effects() => WithProvider(async k =>
    {
        foreach (var phrase in new[] { "Abre Ruvik.", "Abre la aplicación de Rujavick.", "Abre la aplicación que abriste hace rato de Ruvik." })
        {
            var timer = Stopwatch.StartNew();
            var request = Router.Read(phrase)!;
            var choice = await k.Assistant.Apps.Resolve(request["app"]!, phrase, "es", default);
            output.WriteLine($"{phrase} => {choice.App?.Name} ({timer.ElapsedMilliseconds} ms)");
            Assert.Equal("Ruhavik", choice.App?.Target?.Name);
        }
        var options = new Dictionary<string, string> { ["option_0"] = "Ruhavik" };
        Assert.Equal("unrelated", await k.Cortex.ChooseApplication("No abras Ruvik.", options, false, true, default));
        Assert.Equal("unrelated", await k.Cortex.ChooseApplication("¿Quién ganó el mundial?", new Dictionary<string, string>(), true, false, default));
        Assert.Equal(0L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='app.launch'"));
    });

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Canonical_grant_applies_to_misheard_application() => WithProvider(async k =>
    {
        k.Guardian.SetGrant("app.launch", "Ruhavik", "never", Origin.Owner);
        var reply = await k.Assistant.Ask("Abre Ruvik.", "voice", false);
        Assert.False(reply.Ok);
        Assert.False(k.Assistant.Apps.HasRecent);
        Assert.Equal("denied", k.Db.Scalar("SELECT phase FROM ledger WHERE capability='app.launch'"));
        Assert.Equal(0L, k.Db.Scalar("SELECT COUNT(*) FROM events WHERE type='action.finished'"));
    });

    [LiveFact("JARVIS_LAUNCH_QA")]
    public Task Launch_once_then_recall_and_forget() => WithProvider(async k =>
    {
        Assert.Equal("Ruhavik", Environment.GetEnvironmentVariable("JARVIS_LAUNCH_QA"));
        var expected = Assert.Single(HandsService.FindApplications("Ruhavik"));
        Assert.True(expected.SameAs(Assert.Single(HandsService.FindApplications("Ruvik"))));
        Assert.Equal("Ruhavik", expected.Name);
        Assert.False(HandsService.InputArmed);
        try
        {
            HandsService.InputArmed = true;
            var timer = Stopwatch.StartNew();
            var result = await k.Assistant.Ask("Abre la aplicación de Ruvik.", "voice", false);
            output.WriteLine($"Launch {timer.ElapsedMilliseconds} ms: {result.Text}");
            Assert.True(result.Ok, result.Text);
            Assert.Null(result.Approval);
            Assert.Contains("Ruhavik", result.Text);
            var phase = k.Db.Scalar("SELECT phase FROM ledger WHERE capability='app.launch' ORDER BY seq DESC LIMIT 1");
            var recall = await k.Assistant.Ask("¿Cuál fue la aplicación que abriste hace rato?", "voice", false);
            output.WriteLine($"Recall {recall.Ms} ms: {recall.Intent} / {recall.Text}");
            Assert.Equal("app.recall", recall.Intent);
            Assert.StartsWith(expected.Name, recall.Text);
            var previous = await k.Assistant.Apps.Resolve("la anterior", "Abre la aplicación anterior.", "es", default);
            Assert.Equal(expected.Identity, previous.App?.Key);
            await k.Assistant.Ask("Olvida el contexto", "typed", false);
            Assert.False(k.Assistant.Apps.HasRecent);
            Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='app.launch' AND phase='allowed'"));
            Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM events WHERE type='action.finished'"));
            Assert.Equal("verified", phase);
            Assert.Equal(expected.Name, recall.Text);
        }
        finally { HandsService.InputArmed = false; }
    });
}
