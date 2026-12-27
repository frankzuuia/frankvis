using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Hands;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void Desktop_wheel_directions_match_Windows()
    {
        Assert.Equal((0x020Au, 120), HandsService.WheelCommand("up"));
        Assert.Equal((0x020Au, -120), HandsService.WheelCommand("down"));
        Assert.Equal((0x020Eu, 120), HandsService.WheelCommand("right"));
        Assert.Equal((0x020Eu, -120), HandsService.WheelCommand("left"));
        Assert.Throws<ArgumentOutOfRangeException>(() => HandsService.WheelCommand("unknown"));
    }

    static Dictionary<string, Tool> DesktopTools(Kernel k, Run run) =>
        Tools.For(k, k.Assistant, "spoken request", "es", run, (_, s) => k.Show(s), s => k.Show(s)).ToDictionary(t => t.Name);

    [LiveFact("JARVIS_DESKTOP_MODEL_QA")]
    public Task Gemini_desktop_decisions_use_native_tools() => WithProvider(async k =>
    {
        var root = Environment.GetEnvironmentVariable("JARVIS_MODEL_QA")!;
        var provider = new CloudMind(k.Settings, new Secrets(Path.Combine(root, "secrets")), k.Usage);
        var tools = DesktopTools(k, new Run());
        var specs = new JsonArray();
        foreach (var t in tools.Values)
            specs.Add(JsonSerializer.SerializeToNode(new { type = "function", function = new {
                name = t.Name, description = t.What, parameters = t.Parameters
            } }, Json.Options));
        var failures = new List<string>();
        foreach (var (phrase, expected, field, value) in new[] {
            ("Apágate.", "session_action", "action", "quit_jarvis"),
            ("Jarvis apagate", "session_action", "action", "quit_jarvis"),
            ("No te apagues.", "none", "action", "quit_jarvis"),
            ("Dentro del Excel, ve a resumen.", "workbook_sheets", "sheet", "Resumen"),
            ("Abre la pestaña de Visitas dentro del Excel.", "workbook_sheets", "sheet", "Visitas"),
            ("Dale scroll hacia la derecha para ver.", "scroll", "direction", "right"),
            ("Dale scroll hasta arriba.", "scroll", "direction", "top"),
            ("¿Qué has aprendido en esto que hemos estado hablando?", "memory_search", "recent_notes", "true")
        })
        {
            if (Conversation.ExitBinding(phrase, "Apágate."))
            {
                Assert.Equal("quit_jarvis", value);
                output.WriteLine($"{phrase} => local exit binding");
                continue;
            }
            var request = new JsonArray {
                new JsonObject { ["role"] = "system", ["content"] = "You are Jarvis. Use native tools to act. " + Tools.NavigationPolicy },
                new JsonObject { ["role"] = "user", ["content"] = phrase }
            };
            var clock = Stopwatch.StartNew();
            if (expected == "workbook_sheets")
                request.Insert(1, new JsonObject { ["role"] = "system", ["content"] = "The owner's spreadsheet is already open in Excel. Use workbook_sheets as the first step to list or select its sheets." });
            var answer = await provider.Chat(request, specs, false, 0, null, default);
            var choice = answer.GetProperty("choices")[0];
            var finish = choice.Str("finish_reason");
            if (finish is not ("tool_calls" or "stop"))
            {
                failures.Add($"{phrase}: {finish}");
                continue;
            }
            var correct = expected == "none";
            if (choice.GetProperty("message").TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            {
                foreach (var call in calls.EnumerateArray())
                {
                    var function = call.GetProperty("function");
                    var tool = function.Str("name");
                    using var args = JsonDocument.Parse(function.Str("arguments")!);
                    var argument = args.RootElement.TryGetProperty(field, out var arg) ? arg.ToString() : "";
                    output.WriteLine($"{phrase} => {tool} {field}={argument} {clock.ElapsedMilliseconds}ms");
                    if (expected == "none") correct &= tool != "session_action";
                    else correct |= tool == expected && (string.Equals(argument, value, StringComparison.OrdinalIgnoreCase)
                        || tool == "workbook_sheets" && argument.Length == 0);
                }
            }
            if (!correct) failures.Add(phrase);
        }
        Assert.Empty(failures);
    });

    [Theory]
    [InlineData("Jarvis, apágate.", true)]
    [InlineData("Jarvis. Apágate.", true)]
    [InlineData("Jarvis apagate", true)]
    [InlineData("Apágate.", true)]
    [InlineData("No te apagues.", false)]
    [InlineData("No, apágate.", false)]
    [InlineData("¿Apágate?", false)]
    [InlineData("Apaga la computadora", false)]
    [InlineData("Ponte en pausa", false)]
    [InlineData("Cuando te diga apágate", false)]
    public void Desktop_exit_binding_is_exact(string words, bool expected)
    {
        Assert.Equal(expected, Conversation.ExitBinding(words, "Apágate."));
        Assert.False(Conversation.ExitBinding(words, ""));
        Assert.False(Conversation.ExitBinding(words, "Termina la sesión"));
    }

    [Fact]
    public void Desktop_late_transcript_cannot_cross_a_turn()
    {
        using var db = new Itachi.Core.Store.Db(":memory:");
        var turns = new LiveTurns();
        var now = DateTimeOffset.UtcNow;
        turns.Record(db, now, "Apágate.", "");
        turns.Record(db, now, "", "Entendido, señor. Entro en pausa.");
        Assert.Equal("Entendido, señor. Entro en pausa.", db.Scalar("SELECT text FROM turns WHERE who='itachi'"));
        turns.Advance();
        turns.Record(db, now, "", "Visitas");
        Assert.Equal("Entendido, señor. Entro en pausa.", db.Scalar("SELECT text FROM turns WHERE who='itachi'"));
    }

    [Fact]
    public async Task Desktop_durable_note_comes_only_from_the_owner_and_survives_restart()
    {
        const string words = "Tienes que hacer la instrucción y luego revisar la pantalla.";
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        try
        {
            using (var k = new Kernel(dir.FullName))
            {
                var run = new Run { Words = words };
                var note = DesktopTools(k, run)["owner_note"];
                run.Turn();
                await note.Run(Json.Element(new { topic = "sincronizar" }), default);
                Assert.Empty(k.Memory.Entities("owner-note"));
                run.Foreign = true;
                var topic = Json.Element(new { topic = "revisar la pantalla" });
                await note.Run(topic, default);
                Assert.Empty(k.Memory.Entities("owner-note"));
                run.Foreign = false;
                await note.Run(topic, default);
                await note.Run(topic, default);
                Assert.Equal(1L, k.Db.Scalar("SELECT count(*) FROM facts"));
                run.Words = "Entra a claves API.";
                await note.Run(Json.Element(new { topic = "claves" }), default);
                Assert.Equal(1L, k.Db.Scalar("SELECT count(*) FROM facts"));
            }
            using var reopened = new Kernel(dir.FullName);
            var saved = Assert.Single(reopened.Memory.Search("pantalla")).Fact;
            Assert.Equal(Origin.Owner, saved.Origin);
            Assert.Equal(words, saved.Value);
            var recall = await DesktopTools(reopened, new Run())["memory_search"].Run(Json.Element(new { recent_notes = true }), default);
            Assert.Contains("revisar la pantalla", recall);
        }
        finally { Paths.Data = previous; dir.Delete(true); }
    }

    [Fact]
    public async Task Desktop_quit_stops_only_the_isolated_service()
    {
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        var pipe = Environment.GetEnvironmentVariable("ITACHI_PIPE");
        var keys = Environment.GetEnvironmentVariable("ITACHI_NO_KEYS");
        try
        {
            Environment.SetEnvironmentVariable("ITACHI_PIPE", "exit-test-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("ITACHI_NO_KEYS", "1");
            using var host = new Host(new Kernel(dir.FullName));
            var k = host.Kernel;
            var running = host.Run();
            var run = new Run();
            var quit = DesktopTools(k, run)["session_action"];
            var args = Json.Element(new { action = "quit_jarvis" });
            await quit.Run(args, default);
            run.Words = "Apágate.";
            run.Foreign = true;
            await quit.Run(args, default);
            Assert.Equal(0L, k.Db.Scalar("SELECT count(*) FROM ledger WHERE capability='window.close'"));
            Assert.False(running.IsCompleted);
            run.Foreign = false;
            run.Turn();
            await quit.Run(args, default);
            await running.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(1L, k.Db.Scalar("SELECT count(*) FROM ledger WHERE capability='window.close' AND phase='verified'"));
            Assert.Equal(0L, k.Db.Scalar("SELECT count(*) FROM ledger WHERE capability='power.off'"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ITACHI_PIPE", pipe);
            Environment.SetEnvironmentVariable("ITACHI_NO_KEYS", keys);
            Paths.Data = previous; dir.Delete(true);
        }
    }

    [LiveFact("JARVIS_WORKBOOK_QA")]
    public async Task Desktop_sheets_and_horizontal_scroll_in_the_open_workbook()
    {
        var initial = Desk.Front();
        var w = Assert.Single(Desk.All(), x => HandsService.WorkbookWindow(x.Handle));
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        Assert.False(HandsService.InputArmed);
        try
        {
            using var k = new Kernel(dir.FullName);
            HandsService.InputArmed = true;
            Assert.True(await Desk.Focus(w.Handle));
            var before = HandsService.Sheets(w.Handle);
            var run = new Run { Words = "Revisa la ventana donde está el Excel." };
            var tools = DesktopTools(k, run);
            var inventory = await tools["workbook_sheets"].Run(Json.Element(new { }), default);
            Assert.Contains("Visitas", inventory);
            Assert.Contains("Resumen", inventory);
            try
            {
                run.Turn();
                run.Words = "No, dentro del Excel.";
                await tools["workbook_sheets"].Run(Json.Element(new { sheet = "Excel" }), default);
                Assert.Equal(before.Active, HandsService.Sheets(w.Handle).Active);
                foreach (var sheet in new[] { "Visitas", "Resumen", "Desglose diario" })
                {
                    run.Turn();
                    run.Words = $"Dentro del Excel, ve a {sheet}.";
                    var clock = Stopwatch.StartNew();
                    var result = await tools["workbook_sheets"].Run(Json.Element(new { sheet }), default);
                    Assert.True(HandsService.Sheets(w.Handle).Active == sheet, result);
                    output.WriteLine($"Sheet={sheet} {clock.ElapsedMilliseconds}ms");
                }
                var start = HandsService.Sheets(w.Handle);
                Assert.Equal(1, start.Column);
                try
                {
                    run.Turn();
                    run.Words = "Dale scroll hacia la derecha para ver.";
                    await tools["scroll"].Run(Json.Element(new { direction = "right", amount = "little", until = start.Active }), default);
                    var after = HandsService.Sheets(w.Handle);
                    Assert.Equal(start.Column + 1, after.Column);
                    Assert.Equal(start.Row, after.Row);
                }
                finally
                {
                    if (HandsService.Sheets(w.Handle).Column == start.Column + 1)
                        await tools["scroll"].Run(Json.Element(new { direction = "left", amount = "little" }), default);
                }
                Assert.Equal(start.Column, HandsService.Sheets(w.Handle).Column);
                Assert.Equal(5L, k.Db.Scalar("SELECT count(*) FROM ledger WHERE phase='verified'"));
                var methods = Json.Write(Practice.Methods(k, w));
                Assert.Contains("workbook_sheets", methods);
                Assert.Contains("scroll.right", methods);
                Assert.DoesNotContain("Visitas", methods);
                Assert.DoesNotContain(w.Title, methods);
                Assert.Null(k.Assistant.CurrentApproval());
            }
            finally { Assert.True(HandsService.SelectSheet(w.Handle, before.Active, default).Verified); }
        }
        finally
        {
            HandsService.InputArmed = false;
            if (w.Minimized) await Desk.Minimize(w.Handle);
            if (initial != null && initial.Handle != w.Handle) await Desk.Focus(initial.Handle);
            Paths.Data = previous; dir.Delete(true);
        }
    }

    [LiveFact("JARVIS_SCROLL_QA")]
    public async Task Desktop_scroll_real_browser_boundaries_and_record_every_result()
    {
        var original = Desk.Front();
        var w = Assert.Single(Desk.All(), x => x.App == "brave" && !HandsService.IsPrivateBrowserWindow(x.App, x.Title));
        var title = w.Title.Split(" - Brave")[0];
        var dir = Directory.CreateTempSubdirectory();
        var previous = Paths.Data;
        Assert.False(HandsService.InputArmed);
        try
        {
            using var k = new Kernel(dir.FullName);
            HandsService.InputArmed = true;
            Assert.True((await HandsService.SwitchTab("Rate Limit", w.App, default)).Ok);
            var run = new Run { Words = "Haz scroll hasta abajo." };
            var tools = DesktopTools(k, run);
            run.Words = "Dale scroll hasta arriba.";
            output.WriteLine(await tools["scroll"].Run(Json.Element(new { direction = "top" }), default));
            var start = await k.Hands.Look(w.Handle);
            var time = Stopwatch.StartNew();
            run.Turn();
            run.Words = "Haz scroll hasta abajo.";
            output.WriteLine(await tools["scroll"].Run(Json.Element(new { direction = "bottom" }), default));
            var end = await k.Hands.Look(w.Handle);
            run.Turn();
            run.Words = "Dale hasta arriba y revisa la pantalla de que ya fuiste hasta arriba.";
            var answer = await tools["scroll"].Run(Json.Element(new { direction = "top" }), default);
            var back = await k.Hands.Look(w.Handle);
            var top = start.Things.Where(t => !t.Frame && !end.Things.Any(x => x.Name == t.Name)).ToList();
            output.WriteLine($"Initial={start.Things.Count}, bottom={end.Things.Count}, top={back.Things.Count}, final={answer}");
            Assert.NotEmpty(top);
            Assert.True(top.Any(t => back.Things.Any(x => x.Name == t.Name && Math.Abs(x.Y - t.Y) < 4)), answer);
            Assert.Equal(3L, k.Db.Scalar("SELECT count(*) FROM ledger WHERE capability='view.scroll' AND phase<>'allowed'"));
            Assert.True((long)k.Db.Scalar("SELECT count(*) FROM ledger WHERE capability='view.scroll' AND phase='verified'")! >= 2);
            output.WriteLine($"Scroll roundtrip including inspections={time.ElapsedMilliseconds}ms, controls={start.Things.Count}/{end.Things.Count}/{back.Things.Count}");
        }
        finally
        {
            try
            {
                if (!HandsService.TabMatches(Desk.Of(w.Handle).Title, title))
                    Assert.True((await HandsService.SwitchTab(title, w.App, default)).Ok);
                if (w.Minimized) await Desk.Minimize(w.Handle);
                if (original != null && original.Handle != w.Handle) await Desk.Focus(original.Handle);
            }
            finally { HandsService.InputArmed = false; Paths.Data = previous; dir.Delete(true); }
        }
    }
}
