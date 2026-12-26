using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;

namespace Itachi.Tests;

public class AgentGoalTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "jarvis-goal-" + Guid.NewGuid().ToString("N"));
    readonly Scripted mind = new("local");
    readonly Kernel k;
    DesktopAgent Goals => k.Assistant.Goals;
    Task<Reply> Ask(string text, string? pendingId = null) => k.Assistant.Ask(text, "voice", false, default, pendingId);

    public AgentGoalTests()
    {
        k = new(dir, minds: _ => [mind]);
        k.Settings.Set("lang", "es", Origin.Owner);
    }

    public void Dispose() { k.Dispose(); Directory.Delete(dir, true); }

    [Fact]
    public void Browser_tab_matching_distinguishes_real_titles_from_spoofed_substrings()
    {
        Assert.True(HandsService.TabMatches("(3) WhatsApp - Brave", "WhatsApp"));
        Assert.True(HandsService.TabMatches("Recibidos - Gmail", "Gmail"));
        Assert.False(HandsService.TabMatches("FakeWhatsApp", "WhatsApp"));
    }

    [Fact]
    public async Task System_info_and_models_resolve_purely_via_native_tool_calling()
    {
        mind.Use("system_info", new { })
            .Say("Para voz tengo configurado gemini-4-live y para razonamiento en la nube gemini-3.1-flash-lite.");

        var r = await Ask("¿Qué modelos estamos usando actualmente y para qué?");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("deep", r.Intent);
        Assert.Contains("gemini-4-live", mind.Saw[^1]);
        Assert.Contains("gemini-3.1-flash-lite", r.Text);
    }

    [Fact]
    public void Daily_table_handles_localized_numbers_and_rejects_other_dates()
    {
        string[] cells = ["Proyecto", "Claves", "Límite", "Proyecto", "jarvis", "Período", "1 día", "Modelo Categoría RPM TPM RPD",
            "Gemini 3.1 Flash Lite", "Modelos de texto de salida", "2 / 15", "3.1K / 250K", "14 / 500",
            "Gemini Decision 2", "API de Decisions", "6 / 200", "8.31K / 50K", "18 / 10K",
            "Gemini 4 Live", "API en vivo", "3 / Ilimitado", "2.15K / 65K", "16 / Ilimitado"];
        var table = StudioLimits.Parse(cells);
        Assert.NotNull(table);
        Assert.Equal("jarvis", table.Project);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("486", table.Rows[0].Remaining);
        Assert.Equal("9,982", table.Rows[1].Remaining);
        Assert.Null(table.Rows[2].Limit);
        Assert.Contains("sin límite diario", StudioLimits.Report(table, "Gemini 4 Live").Text);
        Assert.False(StudioLimits.Report(table, "Gemini 9").Ok);
        cells[6] = "7 días"; Assert.Null(StudioLimits.Parse(cells));
        cells[6] = "1 día"; cells[7] = "RPM RPD TPM"; Assert.Null(StudioLimits.Parse(cells));
    }

    [Fact]
    public async Task Draft_is_composed_revised_and_read_purely_via_native_tool_calling()
    {
        mind.Use("draft_email", new
        {
            action = "save",
            recipient = "ana@example.com",
            subject = "Confirmación de entrega",
            body = "Hola, Ana.\nConfirmo la entrega del proyecto."
        }).Say("Guardé el borrador para Ana sobre la entrega.");

        var r = await Ask("Redáctame un correo para ana@example.com confirmando la entrega");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("ana@example.com", Goals.Drafts.Latest()?.Recipient);
        Assert.Equal("Confirmación de entrega", Goals.Drafts.Latest()?.Subject);

        mind.Use("draft_email", new { action = "read_latest" })
            .Use("draft_email", new
            {
                action = "save",
                recipient = "ana@example.com",
                subject = "Entrega",
                body = "Entrega confirmada."
            })
            .Say("Listo, dejé el borrador más breve.");

        r = await Ask("Hazlo más breve");
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Entrega confirmada.", Goals.Drafts.Latest()?.Body);

        mind.Use("draft_email", new { action = "save_gmail" })
            .Say("No pude subirlo a Gmail porque aún no está conectado.");
        var offline = await Ask("Guárdalo en Gmail");
        Assert.Contains("Gmail", offline.Text);
        Assert.Null(Goals.Drafts.Latest()?.Remote);
    }

    [Fact]
    public void Draft_headers_are_validated()
    {
        Assert.Throws<ArgumentException>(() => Gmail.EncodeDraft("a@example.com\nBcc: foo@example.com", "test", "x"));
        Assert.Throws<ArgumentException>(() => Gmail.EncodeDraft("", "x\r\nTo: evil", "test"));
        Assert.NotEmpty(Gmail.EncodeDraft("", "Miércoles", "Prueba"));
    }

    [Fact]
    public async Task Codex_job_discovers_git_repositories_dynamically_and_runs_directly_in_autonomous_or_asks_in_balanced()
    {
        var jobs = Goals.Jobs;
        jobs.Desktop = dir;
        var repoA = Path.Combine(dir, "PlataformaRutas");
        var repoB = Path.Combine(dir, "MotorTelemetria");
        Directory.CreateDirectory(Path.Combine(repoA, ".git"));
        Directory.CreateDirectory(Path.Combine(repoB, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "CarpetaSinGit"));

        Assert.Equal(["MotorTelemetria", "PlataformaRutas"], jobs.ListRepositories());
        Assert.Equal(Autonomy.Autonomous, k.Guardian.Mode);
        Assert.Throws<ArgumentException>(() => k.Guardian.SetGrant("codex.task", "*", "always", Origin.Owner));

        List<(string Root, string Prompt)> calls = [];
        jobs.Simulate = (root, prompt, _) =>
        {
            calls.Add((root, prompt));
            return Task.FromResult("Suite ejecutada sin errores.");
        };

        // 1. Default Autonomous mode: direct owner instruction runs immediately without confirmation nagging.
        mind.Use("codex_job", new { action = "list_repos" })
            .Use("codex_job", new { action = "start", project = "MotorTelemetria", task = "revisa el módulo CAN y corre las pruebas" })
            .Say("Inicié la tarea en MotorTelemetria.");

        var direct = await Ask("Encárgale a Codex en mi proyecto de telemetría que revise el módulo CAN y corra las pruebas");
        Assert.Null(direct.Approval);
        await jobs.Completion;
        Assert.Equal(repoB, Assert.Single(calls).Root);
        Assert.Contains("módulo CAN", calls[0].Prompt);

        // 2. Balanced mode: requests single-use confirmation before starting.
        k.Settings.Set("autonomy", "balanced", Origin.Owner);
        mind.Use("codex_job", new { action = "start", project = "PlataformaRutas", task = "corre pruebas de rutas" })
            .Say("Necesito tu confirmación para encargar esa tarea a Codex en PlataformaRutas.");

        var asked = await Ask("Encárgale a Codex en PlataformaRutas que corra pruebas de rutas");
        Assert.NotNull(asked.Approval);
        Assert.Single(calls);
        var pending = Assert.Single(k.Guardian.Pending());
        Assert.Equal("codex.task", pending.Capability);

        var approved = await Ask("Sí.", pending.Id);
        Assert.True(approved.Ok, approved.Text);
        await jobs.Completion;
        Assert.Equal(2, calls.Count);
        Assert.Equal(repoA, calls[1].Root);

        mind.Use("codex_job", new { action = "status" }).Say("Codex ya terminó: Suite ejecutada sin errores.");
        var status = await Ask("¿Cómo va lo que le pedimos a Codex?");
        Assert.Contains("Suite ejecutada sin errores", status.Text);

        var info = CodexJobs.StartInfo("codex.exe", repoB);
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardInput);
        Assert.Contains("workspace-write", info.ArgumentList);
    }

    [Fact]
    public async Task Codex_job_cancellation_stops_and_does_not_duplicate()
    {
        var jobs = Goals.Jobs;
        jobs.Desktop = dir;
        Directory.CreateDirectory(Path.Combine(dir, "ServicioVentas", ".git"));
        jobs.Simulate = async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return "nunca"; };

        mind.Use("codex_job", new { action = "start", project = "ServicioVentas", task = "ejecuta validación completa" })
            .Say("Inicié Codex en ServicioVentas.");
        var first = await Ask("Pídele a Codex en ServicioVentas que ejecute la validación completa");
        Assert.Null(first.Approval);
        Assert.True(first.Ok, first.Text);

        mind.Use("codex_job", new { action = "start", project = "ServicioVentas", task = "otra tarea simultánea" })
            .Say("Codex ya tiene una tarea activa.");
        var duplicate = await Ask("Mándale otra tarea a Codex ahorita");
        Assert.Null(duplicate.Approval);
        Assert.Contains("ya tiene", mind.Saw[^1]);

        mind.Use("codex_job", new { action = "cancel" }).Say("Detuve la tarea de Codex.");
        await Ask("Cancela lo que está haciendo Codex");
        await jobs.Completion.WaitAsync(TimeSpan.FromSeconds(3));

        var finalStatus = jobs.Status("es");
        Assert.False(finalStatus.Ok);
    }
}
