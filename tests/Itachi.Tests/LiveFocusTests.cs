using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;
using Microsoft.Data.Sqlite;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void Delayed_native_tool_only_receives_the_current_order()
    {
        var run = new Run { Words = "Sí, dale clic." };
        run.Turn();
        Assert.Empty(run.Words);
        Assert.Equal("Sí, dale clic.", run.OwnerInstruction);
        run.Words = "No lo abras";
        Assert.Equal(run.Words, run.OwnerInstruction);
        run.Turn(false);
        Assert.Empty(run.OwnerInstruction);
        run.Words = "Abre la ventana";
        run.Turn();
        run.InvalidateInstruction();
        Assert.Empty(run.OwnerInstruction);
    }

    [LiveFact("JARVIS_FOCUS_MODEL_QA")]
    public Task Gemini_chooses_navigation_from_the_real_tool_catalog() => WithProvider(async k =>
    {
        var root = Environment.GetEnvironmentVariable("JARVIS_MODEL_QA")!;
        var provider = new CloudMind(k.Settings, new Secrets(Path.Combine(root, "secrets")), k.Usage);
        var tools = Tools.For(k, k.Assistant, "spoken request", "es", new Run(), (_, s) => k.Show(s), s => k.Show(s));
        var specs = new JsonArray();
        foreach (var t in tools)
            specs.Add(JsonSerializer.SerializeToNode(new { type = "function", function = new {
                name = t.Name, description = t.What, parameters = t.Parameters
            } }, Json.Options));
        // Only send the test phrases and tool catalog. No screen, chat data or effects.
        foreach (var (phrase, goal) in new[] { ("Abre Brave", "Brave"), ("Abre WhatsApp", "WhatsApp"),
            ("Abre la ventana de Google AI Studio en Brave", "Google AI Studio"), ("Abre la de Ana Rutas", "Ana Rutas") })
        {
            var clock = Stopwatch.StartNew();
            var request = new JsonArray {
                new JsonObject { ["role"] = "system", ["content"] = Tools.NavigationPolicy },
                new JsonObject { ["role"] = "user", ["content"] = phrase }
            };
            var answer = await provider.Chat(request, specs, false, 0, null, default);
            var choice = answer.GetProperty("choices")[0];
            Assert.True(choice.Str("finish_reason") is "tool_calls" or "stop");
            var calls = choice.GetProperty("message").GetProperty("tool_calls");
            var function = calls[0].GetProperty("function");
            var tool = function.Str("name");
            using var args = JsonDocument.Parse(function.Str("arguments")!);
            output.WriteLine($"{phrase} first tool={tool} ({clock.ElapsedMilliseconds} ms)");
            Assert.Contains(tool, new[] { "windows_and_tabs", "app_open", "tab_focus", "window" });
            if (tool == "window") Assert.True(args.RootElement.Str("do") is "front" or "restore");
            if (tool != "windows_and_tabs")
                Assert.Equal(goal, args.RootElement.Str(tool == "tab_focus" ? "target" : "app"), ignoreCase: true);
        }
    });

    [LiveFact("JARVIS_FOCUS_QA")]
    public async Task Recorded_delayed_clicks_keep_owner_authority_after_inventory()
    {
        var root = Environment.GetEnvironmentVariable("JARVIS_FOCUS_QA")!;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(root, "itachi.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT (SELECT text FROM turns WHERE who='owner' AND at<=l.at ORDER BY at DESC LIMIT 1),
                   json_extract(detail,'$.args.press'), json_extract(detail,'$.args.app')
            FROM ledger l WHERE phase='asked' AND capability='input.act' AND length(trigger)=0
            AND l.at BETWEEN 1798084596000 AND 1798084628000 ORDER BY l.at
            """;
        using var rows = cmd.ExecuteReader();
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        try
        {
            using var k = new Kernel(dir.FullName);
            var run = new Run();
            var tools = Tools.For(k, k.Assistant, "spoken request", "es", run, (_, s) => k.Show(s), s => k.Show(s));
            var count = 0;
            while (rows.Read())
            {
                var words = rows.GetString(0);
                var label = rows.GetString(1);
                var app = rows.GetString(2);
                run.Words = words;
                await tools.Single(t => t.Name == "windows_and_tabs").Run(Json.Element(new { }), default);
                Assert.False(run.Foreign);
                Assert.True(run.Tainted);
                run.Turn();
                Verdict Decision(string owner, bool foreign, string capability = "input.act") =>
                    k.Guardian.Evaluate(new(capability, new { app, press = label }, Origin.Model, owner, owner,
                        true, Onscreen.OwnerAuthorized(owner, label, "row", foreign), foreign)).Verdict;
                Assert.Equal(Verdict.Allow, Decision(run.OwnerInstruction, run.Foreign));
                Assert.Equal(Verdict.Ask, Decision(run.OwnerInstruction, true));
                Assert.Equal(Verdict.Deny, Decision(run.OwnerInstruction, false, "message.send"));
                k.Settings.Set("autonomy", "balanced", Origin.Owner);
                Assert.Equal(Verdict.Ask, Decision(run.Words, false));
                Assert.Equal(Verdict.Allow, Decision(run.OwnerInstruction, run.Foreign));
                Assert.Equal(Verdict.Ask, Decision(run.OwnerInstruction, true));
                Assert.Equal(Verdict.Deny, Decision(run.OwnerInstruction, false, "message.send"));
                k.Settings.Set("autonomy", "autonomous", Origin.Owner);
                count++;
            }
            Assert.Equal(3, count);
        }
        finally { Paths.Data = previous; dir.Delete(true); }
    }

    [LiveFact("JARVIS_FOCUS_QA")]
    public async Task Real_native_tools_restore_the_browser_and_select_background_tabs()
    {
        var original = Desk.Front();
        var browser = Assert.Single(Desk.All(), w => w.App == "brave" && !HandsService.IsPrivateBrowserWindow(w.App, w.Title));
        var initial = browser.Title.Split(" - Brave")[0];
        var tabs = await HandsService.ListTabs();
        var originalCount = tabs.Count(t => t.Window == browser.Handle);
        foreach (var title in new[] { "WhatsApp", "Google AI Studio", "Ana Rutas" })
        {
            Assert.True(tabs.Any(t => t.Window == browser.Handle && HandsService.TabMatches(t.Title, title)), $"Missing {title}");
            if (HandsService.TabMatches(browser.Title, title)) initial = title;
        }
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        Assert.False(HandsService.InputArmed);
        try
        {
            using var k = new Kernel(dir.FullName);
            HandsService.InputArmed = true;
            async Task Request(string words, string tool, object args, string expected)
            {
                var run = new Run { Words = words };
                var tools = Tools.For(k, k.Assistant, "spoken request", "es", run, (_, s) => k.Show(s), s => k.Show(s)).ToDictionary(t => t.Name);
                run.Turn();
                var time = Stopwatch.StartNew();
                var inventory = await tools["windows_and_tabs"].Run(Json.Element(new { }), default);
                Assert.Contains(expected, inventory);
                var response = await tools[tool].Run(Json.Element(args), default);
                output.WriteLine($"{tool} {expected} inventory+focus={time.ElapsedMilliseconds}ms");
                Assert.True(run.Verified == 1 && run.Failed == 0, response);
                Assert.Null(k.Assistant.CurrentApproval());
                Assert.Equal(browser.Handle, Desk.Front()?.Handle);
                Assert.False(Desk.Of(browser.Handle).Minimized);
                Assert.True(HandsService.TabMatches(Desk.Of(browser.Handle).Title, expected));
            }
            await Request("Abre la de Google AI Studio", "tab_focus", new { target = "Google AI Studio", browser = "brave" }, "Rate Limit");
            Assert.True(await Desk.Minimize(browser.Handle));
            await Request("Abre WhatsApp", "app_open", new { app = "WhatsApp" }, "WhatsApp");
            Assert.True(await Desk.Minimize(browser.Handle));
            await Request("Abre Brave", "app_open", new { app = "Brave" }, "WhatsApp");
            await Request("Abre la de Ana Rutas", "tab_focus", new { target = "Ana Rutas", browser = "Brave" }, "Ana Rutas");
            Assert.True(await Desk.Minimize(browser.Handle));
            await Request("Muéstrame la ventana de WhatsApp", "window", new { app = "WhatsApp", @do = "front" }, "WhatsApp");
            await Request("Muestra Ana Rutas", "window", new { app = "Ana Rutas", @do = "restore" }, "Ana Rutas");
            var run = new Run { Words = "Abre la conversación que ya está seleccionada en WhatsApp" };
            var native = Tools.For(k, k.Assistant, "spoken request", "es", run, (_, s) => k.Show(s), s => k.Show(s)).ToDictionary(t => t.Name);
            var app = Json.Element(new { app = "WhatsApp" });
            run.Turn();
            var screen = await native["screen_look"].Run(app, default);
            Assert.True(HandsService.TabMatches(Desk.Of(browser.Handle).Title, "WhatsApp"));
            Assert.Equal(browser.Handle, Desk.Front()?.Handle);
            var rows = screen.Split('\n').Count(line => line.Contains("] row "));
            output.WriteLine($"Observed rows={rows}, last row offset={screen.LastIndexOf("] row ", StringComparison.Ordinal)}");
            Assert.True(rows > 0);
            var selection = screen.Split('\n').Where(line => line.Contains("] row [ACTIVE]")).ToArray();
            output.WriteLine($"Screen length={screen.Length}, active rows={selection.Length}");
            if (selection.Length == 1)
            {
                var number = int.Parse(selection[0].AsSpan(1, selection[0].IndexOf(']') - 1));
                var target = k.Hands.Numbered(number);
                Assert.True(target?.RowTitle != null && Navigation.Active(target));
                Assert.Equal(browser.Handle, target.Window);
                var press = Json.Element(new { app = "WhatsApp", number });
                await native["press"].Run(press, default);
                Assert.Equal(1, run.Verified);
                Assert.Null(k.Assistant.CurrentApproval());
                Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='input.act' AND phase='allowed'"));
                await native["press"].Run(press, default);
                Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='input.act' AND phase='allowed'"));
            }
            Assert.Equal(0L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='message.send'"));
            Assert.Equal(originalCount, (await HandsService.ListTabs()).Count(t => t.Window == browser.Handle));
        }
        finally
        {
            try
            {
                if (!HandsService.TabMatches(Desk.Of(browser.Handle).Title, initial))
                    Assert.True((await HandsService.SwitchTab(initial, browser.App, default)).Ok);
                if (browser.Minimized) await Desk.Minimize(browser.Handle);
                if (original != null && original.Handle != browser.Handle) await Desk.Focus(original.Handle);
            }
            finally { HandsService.InputArmed = false; Paths.Data = previous; dir.Delete(true); }
        }
    }
}
