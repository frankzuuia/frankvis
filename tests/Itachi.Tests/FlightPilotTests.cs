using Itachi.Core;
using Itachi.Hands;
using Itachi.Service;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void FieldTyping_strips_prefilled_prefixes_and_reports_truncation_and_formatting()
    {
        // 1. Prefilled prefix ("https://") is stripped automatically so typing doesn't produce "https://https://...".
        var prefixPlan = FieldTyping.PlanInput("https://", "https://ruhavik.gps-trace.com", replace: false, isSearch: false);
        Assert.True(prefixPlan.StrippedPrefix);
        Assert.False(prefixPlan.SelectAllFirst);
        Assert.Equal("ruhavik.gps-trace.com", prefixPlan.ToType);

        // 2. Idempotent when field already holds the exact requested string.
        var samePlan = FieldTyping.PlanInput("Entrega confirmada", "Entrega confirmada", replace: false, isSearch: false);
        Assert.True(samePlan.AlreadyMatches);
        Assert.Equal("", samePlan.ToType);

        // 3. Search box selects previous query before typing new query.
        var searchPlan = FieldTyping.PlanInput("consulta vieja", "consulta nueva", replace: false, isSearch: true);
        Assert.True(searchPlan.SelectAllFirst);
        Assert.False(searchPlan.ClearWithBackspace);
        Assert.Equal("consulta nueva", searchPlan.ToType);

        // 4. Replace with empty text clears via Ctrl+A + Backspace.
        var clearPlan = FieldTyping.PlanInput("texto previo", "", replace: true, isSearch: false);
        Assert.True(clearPlan.SelectAllFirst);
        Assert.True(clearPlan.ClearWithBackspace);

        // 5. Readback verification: exact, prefix-joined, truncated, auto-formatted, and rejected.
        var exact = FieldTyping.EvaluateReadback("https://", "ruhavik.gps-trace.com", "https://ruhavik.gps-trace.com", replace: false);
        Assert.True(exact.Verified);
        Assert.True(exact.ExactMatch);

        var truncated = FieldTyping.EvaluateReadback("", "1234567890ABCDEF", "1234567890", replace: false);
        Assert.False(truncated.Verified);
        Assert.True(truncated.ModifiedOrTruncated);
        Assert.Contains("truncated at 10", truncated.Message);

        var formatted = FieldTyping.EvaluateReadback("", "3323387500", "(33) 2338-7500", replace: false);
        Assert.False(formatted.Verified);
        Assert.True(formatted.ModifiedOrTruncated);
        Assert.Contains("(33) 2338-7500", formatted.Message);

        var rejected = FieldTyping.EvaluateReadback("fijo", "nuevo", "fijo", replace: false);
        Assert.False(rejected.Verified);
        Assert.Contains("did not accept", rejected.Message);
    }

    [Fact]
    public void FlightGuard_40px_grid_catches_near_clicks_oscillations_retypes_and_look_streaks()
    {
        var guard = new FlightGuard();

        // 1. 40 px spatial grid: clicks at (402,281), (418,295), and (435,310) all fall inside grid cell (10,7).
        var c1 = guard.Check("mouse_action", Json.Element(new { action = "click", x = 402, y = 281 }));
        Assert.False(c1.Blocked);
        Assert.Null(c1.Warning);

        var c2 = guard.Check("mouse_action", Json.Element(new { action = "click", x = 418, y = 295 }));
        Assert.False(c2.Blocked);
        Assert.Contains("FlightGuard warning", c2.Warning);

        var c3 = guard.Check("mouse_action", Json.Element(new { action = "click", x = 435, y = 310 }));
        Assert.True(c3.Blocked);
        Assert.Contains("already did exactly this", c3.BlockMessage);

        // Consecutive scrolls are legitimate and never blocked.
        guard.Reset();
        for (int i = 0; i < 6; i++)
            Assert.False(guard.Check("scroll", Json.Element(new { direction = "down" })).Blocked);

        // Backspace and Delete normalize to the same erase signature.
        Assert.Equal(
            FlightGuard.LooseSignature("session_action", Json.Element(new { action = "keys", keys = "backspace" })),
            FlightGuard.LooseSignature("session_action", Json.Element(new { action = "keys", keys = "delete" })));

        // 2. Alternating A <-> B oscillation detection.
        guard.Reset();
        var a = Json.Element(new { target = "WhatsApp" });
        var b = Json.Element(new { target = "Excel" });
        Assert.False(guard.Check("tab_focus", a).Blocked); // A
        Assert.False(guard.Check("tab_focus", b).Blocked); // B
        Assert.False(guard.Check("tab_focus", a).Blocked); // A (osc=1)
        var oscWarn = guard.Check("tab_focus", b);         // B (osc=2 -> warning)
        Assert.False(oscWarn.Blocked);
        Assert.Contains("alternating", oscWarn.Warning);
        var oscStop = guard.Check("tab_focus", a);         // A (osc=3 -> blocked)
        Assert.True(oscStop.Blocked);
        Assert.Contains("alternating A <-> B", oscStop.BlockMessage);

        // 3. Blind retyping across intervening actions: warns at 3, blocks at 5.
        guard.Reset();
        for (int i = 1; i <= 4; i++)
        {
            var tCheck = guard.Check("type_text", Json.Element(new { text = "Confirmado2026" }));
            Assert.False(tCheck.Blocked);
            if (i >= 3) Assert.Contains("typed this same text", tCheck.Warning);
            _ = guard.Check("press", Json.Element(new { number = i }));
        }
        var fifthType = guard.Check("type_text", Json.Element(new { text = "Confirmado2026" }));
        Assert.True(fifthType.Blocked);
        Assert.Contains("5 times", fifthType.BlockMessage);

        // 4. Passive observation streak: warns at 3, blocks at 4.
        guard.Reset();
        Assert.False(guard.Check("screen_look", Json.Element(new { })).Blocked);
        Assert.False(guard.Check("windows_and_tabs", Json.Element(new { })).Blocked);
        var look3 = guard.Check("screen_look", Json.Element(new { }));
        Assert.False(look3.Blocked);
        Assert.Contains("3 times", look3.Warning);
        var look4 = guard.Check("app_help", Json.Element(new { }));
        Assert.True(look4.Blocked);
        Assert.Contains("four times", look4.BlockMessage);
    }

    [Fact]
    public async Task WorkBoard_tracks_subtasks_rejects_secrets_and_resets_guard_for_batch_rows()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-board-");
        try
        {
            var scripted = new Scripted("local");
            using var k = new Kernel(dir.FullName, minds: _ => [scripted]);
            k.Settings.Set("lang", "es", Origin.Owner);
            var run = new Run { Words = "Llena las tres filas y anota la velocidad de la unidad" };
            var tools = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).ToDictionary(t => t.Name);
            var wb = tools["work_board"];

            var planned = await wb.Run(Json.Element(new { action = "plan", tasks = new[] { "Revisar Unidad 14", "Llenar Fila 1", "Llenar Fila 2" } }), default);
            Assert.Contains("#1 [open] Revisar Unidad 14", planned);
            Assert.Contains("#3 [open] Llenar Fila 2", planned);

            // Secrets are strictly refused on the scratchpad.
            var secretNote = await wb.Run(Json.Element(new { action = "note", key = "token", note = "sk-proj-1234567890abcdefXYZ" }), default);
            Assert.StartsWith("NOT SAVED", secretNote);
            var passNote = await wb.Run(Json.Element(new { action = "note", note = "mi contraseña es SuperSecret99" }), default);
            Assert.StartsWith("NOT SAVED", passNote);

            // Verified operational facts are stored and updated by key.
            await wb.Run(Json.Element(new { action = "note", key = "Unidad 14", note = "82 km/h en Av. Vallarta" }), default);
            var boardState = await wb.Run(Json.Element(new { action = "read" }), default);
            Assert.Contains("Unidad 14: 82 km/h en Av. Vallarta", boardState);
            Assert.DoesNotContain("SuperSecret99", boardState);

            // Batch routine across multiple subtasks: typing the same 14-char string 6 times (2 per subtask)
            // succeeds without FlightGuard blocking because marking each subtask 'done' resets per-item counters.
            for (int taskNum = 1; taskNum <= 3; taskNum++)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var check = run.Guard.Check("type_text", Json.Element(new { text = "Confirmado2026", field = $"row_{taskNum}_{attempt}" }));
                    Assert.False(check.Blocked);
                }
                var doneSnap = await wb.Run(Json.Element(new { action = "done", task_number = taskNum }), default);
                Assert.Contains($"#{taskNum} [done]", doneSnap);
            }

            // Active WorkBoard travels into the next Assistant turn's prompt context so follow-ups keep all notes,
            // and clear_context wipes it cleanly.
            scripted.Say("La Unidad 14 va a 82 km/h.");
            var reply = await k.Assistant.Ask("¿A cuánto iba la unidad que anotaste?", "typed", false);
            Assert.True(reply.Ok);
            Assert.Contains("Unidad 14: 82 km/h en Av. Vallarta", scripted.Saw[^1]);

            await tools["session_action"].Run(Json.Element(new { action = "clear_context" }), default);
            Assert.False(k.Assistant.Goals.Board.HasActiveWork);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Cortex_compacts_older_screen_observations_keeping_two_newest_and_workboard_intact()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-compact-");
        try
        {
            var scripted = new Scripted("local");
            using var k = new Kernel(dir.FullName, minds: _ => [scripted]);

            int viewCounter = 0;
            var screenStub = new Tool("screen_look", "stub", new { type = "object", properties = new { step = new { type = "integer" } } }, (_, _) =>
            {
                var n = ++viewCounter;
                var tail = new string((char)('A' + n - 1), 700) + $"_TAIL_MARKER_{n}";
                return Task.FromResult($"Window view {n}\n{tail}");
            });
            var actStub = new Tool("press", "stub", new { type = "object", properties = new { n = new { type = "integer" } } }, (_, _) => Task.FromResult("pressed"));

            // Interleave screen_look and press across 4 views so FlightGuard look-streak resets naturally, testing pure observation compaction.
            for (int i = 1; i <= 4; i++)
            {
                scripted.Use("screen_look", new { step = i });
                if (i < 4) scripted.Use("press", new { n = i });
            }
            scripted.Say("Terminado.");

            var thought = await k.Cortex.Think(
                "system",
                [("user", "recorre 4 pantallas")],
                [screenStub, actStub],
                deep: false,
                privateOnly: false,
                step: null,
                c: default,
                maxSteps: 24);

            Assert.Equal("Terminado.", thought.Text);
            var finalContext = scripted.Saw[^1];

            // Views 1 and 2 must have their long tails compacted; Views 3 and 4 (the 2 newest) must remain whole.
            Assert.Contains("Older screen observation compacted", finalContext);
            Assert.DoesNotContain("_TAIL_MARKER_1", finalContext);
            Assert.DoesNotContain("_TAIL_MARKER_2", finalContext);
            Assert.Contains("_TAIL_MARKER_3", finalContext);
            Assert.Contains("_TAIL_MARKER_4", finalContext);
        }
        finally { dir.Delete(true); }
    }
}
