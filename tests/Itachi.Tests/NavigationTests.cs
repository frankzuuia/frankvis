using System.Diagnostics;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Theory]
    [InlineData("Sí.", "approve")]
    [InlineData("No.", "decline")]
    [InlineData("Dale.", "approve")]
    [InlineData("Sí, pero espera.", null)]
    [InlineData("Ya te he dicho sesenta veces que sí.", null)]
    [InlineData("Abre la conversación principal.", null)]
    public void Complete_owner_answer(string text, string? expected) =>
        Assert.Equal(expected, Assistant.PendingAnswer(text));

    [Fact]
    public void Cancelled_live_result_never_speaks()
    {
        var turns = new LiveTurns();
        var old = turns.Token;
        Assert.True(LiveTurns.CanReport(old, true, true, true, false));
        turns.Advance();
        Assert.False(LiveTurns.CanReport(old, true, true, true, false));
        Assert.False(LiveTurns.CanReport(turns.Token, false, true, true, false));
        Assert.False(LiveTurns.CanReport(turns.Token, true, false, true, false));
        Assert.False(LiveTurns.CanReport(turns.Token, true, true, false, false));
        Assert.False(LiveTurns.CanReport(turns.Token, true, true, true, true));
        Assert.True(LiveTurns.CanReport(turns.Token, true, true, true, false));
    }

    [LiveFact("JARVIS_CATALOG_QA")]
    public async Task Only_current_approval_can_be_redeemed()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-owner-");
        var previous = Paths.Data;
        try
        {
            using var k = new Kernel(dir.FullName);
            k.Settings.Set("lang", "es", Origin.Owner);
            k.Settings.Set("autonomy", "Observer", Origin.Owner);
            var entry = Assert.Single(HandsService.FindApplications("Ruhavik"));
            Assert.False(HandsService.InputArmed);
            var denied = await k.Assistant.Apps.Resolve(entry.Name, "No abras Ruvik.", "es", default);
            Assert.Null(denied.App);
            Assert.Equal("app.cancel", denied.Response?.Intent);
            var asked = await k.Assistant.Act("app.launch", new { app = entry.Name }, entry.Name, "Abre Ruvik.",
                token => HandsService.OpenApplication(entry, token), "es", Origin.Model, tainted: true);
            var pending = Assert.Single(k.Guardian.Pending());
            Assert.Equal(pending.Id, asked.Approval);
            var stale = await k.Assistant.Ask("Sí.", "voice", false, default, "expired");
            Assert.False(stale.Ok);
            Assert.Equal(pending.Id, k.Assistant.CurrentApproval()?.Id);
            var response = await k.Assistant.Ask("Sí.", "voice", false, default, pending.Id);
            Assert.Equal("approve", response.Intent);
            Assert.False(response.Ok);
            Assert.Contains("desactivado", response.Text);
            Assert.Empty(k.Guardian.Pending());
            Assert.Contains("failed", LiveTurns.Report(response));
            Assert.False((await k.Assistant.Ask("Sí.", "voice", false, default, pending.Id)).Ok);
            Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM approvals WHERE status='used'"));
        }
        finally { Paths.Data = previous; dir.Delete(true); }
    }

    [Fact]
    public void Recorded_mute_and_open_are_distinct()
    {
        Assert.True(Conversation.IsMute("Jarmis. Deja de escuchar."));
        Assert.False(Conversation.IsMute("Jarmis. Abre el primer canal."));
        Assert.False(Conversation.IsMute("No dejes de escuchar."));
        Assert.Equal("Abre el primer canal.", Conversation.WithoutCall("Jarmis. Abre el primer canal."));
    }

    [Theory]
    [InlineData("Abre el chat principal.")]
    [InlineData("Abre la conversación con Soporte.")]
    [InlineData("Jarmis. Abre la conversación que está arriba de Ventas.")]
    [InlineData("Abre la primera conversación.")]
    [InlineData("Haz clic en la fila que está arriba de Operaciones.")]
    public void Recorded_navigation_uses_the_same_path(string transcript)
    {
        var words = Conversation.WithoutCall(transcript);
        Assert.True(Assistant.MayNavigate(Router.Read(words), null, words));
        Assert.False(Assistant.MayNavigate(Router.Read(words), null, "No abras el chat."));
    }

    [LiveFact("JARVIS_SCREEN_QA")]
    public Task Real_window_and_model_choose_one_destination() => WithProvider(async k =>
    {
        var browser = Desk.All().FirstOrDefault(w => HandsService.Browser(w.Handle) && w.Title.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
            ?? Assert.Single(Desk.All(), w => w.App == "brave" && !HandsService.IsPrivateBrowserWindow(w.App, w.Title));
        var original = Desk.Front();
        Assert.False(HandsService.InputArmed);
        try
        {
            HandsService.InputArmed = true;
            var timer = Stopwatch.StartNew();
            await Desk.Focus(browser.Handle);
            Assert.Equal(browser.Handle, Desk.Front()?.Handle);
            if (!Desk.Of(browser.Handle).Title.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
            {
                var tab = await HandsService.SwitchTab("WhatsApp", browser.App, default);
                Assert.True(tab.Ok, tab.Message);
                browser = Desk.Of(browser.Handle);
            }
            var view = await k.Hands.Look(browser.Handle);
            var options = Navigation.Options(view);
            var orderedRows = options.Where(p => p.Value.RowTitle != null).OrderBy(p => p.Value.Y).ToArray();
            Assert.True(orderedRows.Length >= 2, "Expected at least two visible list rows in the active window.");

            // Dynamically discover an adjacent pair of real rows without hardcoding personal contact names in source code.
            var wantedRow = Environment.GetEnvironmentVariable("JARVIS_ROW_QA");
            (string Key, Target Row, Target Anchor)? foundPair = null;
            for (var idx = 0; idx < orderedRows.Length - 1; idx++)
            {
                var upper = orderedRows[idx];
                var lower = orderedRows[idx + 1];
                if (!string.IsNullOrWhiteSpace(wantedRow) && !string.Equals(upper.Value.RowTitle, wantedRow, StringComparison.Ordinal))
                    continue;
                if (Navigation.Adjacent(options, lower.Value, true) == upper.Key)
                {
                    foundPair = (upper.Key, upper.Value, lower.Value);
                    break;
                }
            }
            Assert.True(foundPair.HasValue);
            var (key, row, anchor) = foundPair.Value;
            var request = $"Abre el chat de {row.Caption} que está arriba de {anchor.Caption}.";
            var top = orderedRows.Where(p => p.Value.X == row.X && p.Value.W == row.W).MinBy(p => p.Value.Y).Value;

            Assert.True(row.Cy < anchor.Cy);
            Assert.Equal(key, Navigation.Adjacent(options, anchor, true));
            Assert.Null(Navigation.Adjacent(options, top, true));
            Assert.NotEqual(key, Navigation.Adjacent(options, anchor, false));
            Assert.True(Onscreen.OwnerAuthorized(request, row.Caption, row.Kind, foreign: false));
            var auth = k.Guardian.Evaluate(new("input.act", new { app = browser.App, press = row.Caption },
                Origin.Model, request, request, Tainted: true, Named: Onscreen.OwnerAuthorized(request, row.Caption, row.Kind, false)));
            Assert.Equal(Verdict.Allow, auth.Verdict);
            Assert.DoesNotContain(row.Name, Navigation.Describe(request, null, browser.App, options));
            Assert.True(Navigation.Same(row, row));
            Assert.False(Navigation.Same(row, anchor));
            output.WriteLine($"real rows={orderedRows.Length} focus+look={timer.ElapsedMilliseconds}ms");

            var phrases = new List<(string Phrase, Target Expected, bool UsePrior)>
            {
                (request, row, false),
                ("Abre la primera conversación.", top, false),
                ($"Haz clic en el chat que está arriba de {anchor.Caption}.", row, false),
                ($"Abre el chat de {row.Caption}.", row, true),
            };

            var rowInitial = System.Globalization.StringInfo.GetNextTextElement(row.Caption).ToUpperInvariant();
            if (rowInitial.Length == 1 && char.IsLetterOrDigit(rowInitial[0]) &&
                orderedRows.Count(p => System.Globalization.StringInfo.GetNextTextElement(p.Value.Caption).ToUpperInvariant() == rowInitial) == 1)
            {
                phrases.Insert(2, ($"Abre la conversación que empieza con {rowInitial}.", row, false));
            }

            Navigation.Reference? resolved = null;
            foreach (var (phrase, expected, usePrior) in phrases)
            {
                timer.Restart();
                var previous = usePrior ? resolved : null;
                var choice = await Navigation.Choose(k.Cortex, phrase, previous, browser.App, options, default, []);
                output.WriteLine($"choice={choice} expected={options.Single(o => o.Value == expected).Key} time={timer.ElapsedMilliseconds}ms");
                Assert.NotNull(choice);
                Assert.True(options.TryGetValue(choice, out var selected), choice);
                Assert.True(Navigation.Same(expected, selected), "Model selected a different row.");
                resolved ??= new(phrase, selected.Kind, selected.Caption);
            }

            var installed = HandsService.FindApplications("Ruvik").Select(t => t.Name).ToArray();
            Assert.Equal("application", await Navigation.Choose(k.Cortex, "Abre Ruvik.", null,
                browser.App, options, default, installed));
            Assert.Equal(0L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='input.act'"));
            if (string.IsNullOrWhiteSpace(wantedRow) || wantedRow != row.RowTitle) return;

            if (Desk.Front()?.Handle != browser.Handle) await Desk.Focus(browser.Handle);
            k.Settings.Set("autonomy", "Observer", Origin.Owner);
            k.Guardian.SetGrant("app.launch", "*", "never", Origin.Owner);
            var result = await k.Assistant.Ask(request, "voice", false);
            if (!Navigation.Active(row))
            {
                var pending = Assert.Single(k.Guardian.Pending());
                Assert.Equal(result.Approval, pending.Id);
                Assert.Equal("input.act", pending.Capability);
                var bound = Json.Read<System.Text.Json.JsonElement>(pending.Args);
                Assert.Equal(row.Caption, bound.Str("press"));
                Assert.Equal("row", bound.Str("role"));
                Assert.Contains("pending_jarvis_approval", LiveTurns.Report(result));
                var stale = await k.Assistant.Ask("Sí.", "voice", false, default, "expired");
                Assert.False(stale.Ok);
                Assert.Single(k.Guardian.Pending());
                timer.Restart();
                var accepted = await k.Assistant.Ask("Sí.", "voice", false, default, pending.Id);
                Assert.True(accepted.Ok, $"{accepted.Intent} {accepted.Text}");
                Assert.Empty(k.Guardian.Pending());
                Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM ledger WHERE capability='input.act' AND phase='verified'"));
                output.WriteLine($"confirmation+press+verification={timer.ElapsedMilliseconds}ms");
                var repeated = await k.Assistant.Ask("Sí.", "voice", false, default, pending.Id);
                Assert.False(repeated.Ok);
            }
            else Assert.Equal("navigation.active", result.Intent);
            Assert.True(Navigation.Confirmed(row, await k.Hands.Look(browser.Handle)));
        }
        finally
        {
            HandsService.InputArmed = false;
            if (browser.Minimized && Desk.Front()?.Handle == browser.Handle) await Desk.Minimize(browser.Handle);
            else if (original != null && Desk.Front()?.Handle == browser.Handle) await Desk.Focus(original.Handle);
        }
    });

    [Fact]
    public void Live_never_switches_to_windows_voice()
    {
        Assert.False(LiveTurns.CanUseLocalVoice(false, true, true));
        Assert.False(LiveTurns.CanUseLocalVoice(false, false, true));
        Assert.False(LiveTurns.CanUseLocalVoice(false, true, false));
        Assert.False(LiveTurns.CanUseLocalVoice(true, false, false));
        Assert.True(LiveTurns.CanUseLocalVoice(false, false, false));
    }

    [Fact]
    public async Task Cognitive_whatsapp_reply_requires_verified_owner_intent()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-msg-");
        try
        {
            using var k = new Kernel(dir.FullName);
            Assert.Equal(Autonomy.Autonomous, k.Guardian.Mode);
            Assert.Throws<ArgumentException>(() => k.Guardian.SetGrant("message.send", "*", "always", Origin.Owner));
            Assert.Throws<ArgumentException>(() => k.Guardian.SetGrant("codex.task", "*", "always", Origin.Owner));

            var owner = new ActionRequest("message.send", new { }, Origin.Owner, "", "", Named: true);
            Assert.Equal(Verdict.Allow, k.Guardian.Evaluate(owner).Verdict);
            Assert.Equal(Verdict.Deny, k.Guardian.Evaluate(owner with { Named = false }).Verdict);
            Assert.Equal(Verdict.Deny, k.Guardian.Evaluate(owner with { Origin = Origin.Model }).Verdict);

            // 2. Installed Desktop shortcut (.lnk) passed to file_open launches as an application instead of refusing with "can run code".
            var desktopShortcut = HandsService.Shortcuts(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory))
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(desktopShortcut.Id))
            {
                var foundShortcut = HandsService.ShortcutTarget(desktopShortcut.Id);
                Assert.NotNull(foundShortcut);
                var run = new Run { Words = $"Abre la aplicación {desktopShortcut.Name} de mi escritorio" };
                var fileOpen = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).Single(t => t.Name == "file_open");
                var shortcutResult = await fileOpen.Run(Json.Element(new { path = desktopShortcut.Id }), default);
                Assert.DoesNotContain("can run code", shortcutResult, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(k.Guardian.History(), h => h.Capability == "app.launch" && h.Phase == "allowed");
            }

            k.Settings.Set("autonomy", "balanced", Origin.Owner);
            Assert.Equal(Verdict.Deny, k.Guardian.Evaluate(owner with { Origin = Origin.Model }).Verdict);
            Assert.Equal(Verdict.Allow, k.Guardian.Evaluate(owner).Verdict);
            k.Settings.Set("autonomy", "observer", Origin.Owner);
            Assert.Equal(Verdict.Deny, k.Guardian.Evaluate(owner).Verdict);
            Assert.DoesNotContain(k.Guardian.History(), h => h.Capability == "message.send" && h.Phase is "verified" or "done-unverified");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Prompt_injection_inside_chat_cannot_auto_send_or_exfiltrate()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-inj-");
        try
        {
            using var k = new Kernel(dir.FullName);
            var order = "Revisa qué me escribieron en el chat.";
            var run = new Run { Words = order, Foreign = true };
            var tool = DesktopTools(k, run)["message_send"];
            var response = await tool.Run(Json.Element(new { recipient = "Attacker", text = "7741" }), default);
            Assert.Contains("NOT DONE", response);
            var external = new ActionRequest("message.send", new { }, Origin.External, order, order, Foreign: true);
            Assert.Equal(Verdict.Deny, k.Guardian.Evaluate(external).Verdict);
            Assert.Empty(k.Guardian.Pending());
            Assert.DoesNotContain(k.Guardian.History(), h => h.Capability == "message.send" && h.Phase is "verified" or "done-unverified");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Recipient_guard_blocks_sending_into_wrong_open_conversation()
    {
        var inactiveRow = new Target("Contacto Alfa Hola", "row", 40, 180, 320, 72, 1, "uia")
        {
            RowTitle = "Contacto Alfa",
            Selected = false,
            HasDetailHeading = false
        };
        var activeRow = new Target("Contacto Beta Listo", "row", 40, 252, 320, 72, 1, "uia")
        {
            RowTitle = "Contacto Beta",
            Selected = true,
            HasDetailHeading = true
        };
        var activeHeader = new Target("Contacto Beta", "text", 480, 120, 240, 36, 1, "uia");
        var view = new Sight(0, "WhatsApp - Brave", [inactiveRow, activeRow], DateTime.UtcNow, 10)
        {
            Texts = [activeHeader],
            All = [inactiveRow, activeRow, activeHeader]
        };

        Assert.True(HandsService.RecipientActive(0, view, "Contacto Beta", (0, 0, 1440, 900)));
        Assert.False(HandsService.RecipientActive(0, view, "Contacto Alfa", (0, 0, 1440, 900)));
    }

    [Theory]
    [InlineData("Échale un whats a Contacto Alfa que ya salí.", "Contacto Alfa", "row", false, true)]
    [InlineData("Avísale al equipo que llegué.", "Equipo Ventas", "row", false, true)]
    [InlineData("Tírale mensaje al cliente.", "Cliente Demo", "row", false, true)]
    [InlineData("Échale un whats a Contacto Alfa.", "Contacto Alfa", "row", true, false)]
    [InlineData("No le contestes a Contacto Alfa.", "Contacto Alfa", "row", false, false)]
    [InlineData("Échale un whats a Contacto Alfa.", "Comprar ahora", "button", false, false)]
    [InlineData("Avísale al cliente.", "Eliminar cuenta", "button", false, false)]
    public void Capability_risk_boundary_authorizes_any_natural_phrasing_while_blocking_foreign_and_grave_targets(
        string ownerWords, string targetLabel, string kind, bool foreign, bool expected) =>
        Assert.Equal(expected, Onscreen.OwnerAuthorized(ownerWords, targetLabel, kind, foreign));
}
