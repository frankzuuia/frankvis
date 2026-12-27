using Itachi.Core;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void Adaptive_validation()
    {
        Assert.True(SkillLibrary.PublicTopic("diseño de presentaciones"));
        Assert.True(SkillLibrary.RepoName("anthropics/skills"));
        Assert.True(SkillLibrary.GuidePath("skills/frontend-design/SKILL.md"));
        Assert.True(SkillLibrary.PublicManifest(new("https://example.com/guides/SKILL.md")));
        Assert.False(SkillLibrary.PublicTopic(@"D:\Datos privados"));
        Assert.False(SkillLibrary.PublicTopic("sk-1234567890abcd"));
        Assert.False(SkillLibrary.PublicTopic("persona@example.com"));
        Assert.False(SkillLibrary.RepoName("owner/.."));
        Assert.False(SkillLibrary.GuidePath("docs/../SKILL.md"));
        Assert.False(SkillLibrary.GuidePath("docs/script.ps1"));
        Assert.False(SkillLibrary.PublicManifest(new("http://example.com/SKILL.md")));
        Assert.False(SkillLibrary.PublicManifest(new("https://example.com:8443/SKILL.md")));
        Assert.False(SkillLibrary.PublicManifest(new("https://127.0.0.1/SKILL.md")));
        Assert.False(SkillLibrary.PublicManifest(new("https://example.com/SKILL.md?x=1")));
    }

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Adaptive_web_preview_and_install() => WithProvider(async k =>
    {
        var catalog = k.Assistant.Goals.Skills;
        var run = new Run { Private = true, Words = "Busca en la web y en GitHub una skill de frontend-design." };
        var tools = DesktopTools(k, run);
        var library = tools["skill_library"];
        var recovery = new OwnerRecovery(k, run, tools);
        var found = await recovery.Resolve("web_search", Json.Element(new { query = "old private context" }), default);
        Assert.Contains("DISPLAYED", found);
        Assert.DoesNotContain("old private context", found);
        var view = catalog.Pending(Guid.NewGuid())!;
        Assert.True(view.Plans.Length > 1);
        var plan = Assert.Single(view.Plans, p => p.Guide.Source.StartsWith("https://raw.githubusercontent.com/anthropics/skills/"));
        Assert.Equal("frontend-design", plan.Guide.Name);
        Assert.Equal("anthropics/skills", SkillLibrary.Publisher(plan.Guide));
        var byPublisher = await k.Cortex.SelectInstallation("Instala la de Anthropic.", view, default);
        Assert.Equal(plan, Assert.Single(byPublisher!.Plans));
        Assert.Null(await k.Cortex.SelectInstallation("No la instales. Solo estoy viendo las opciones.", view, default));
        Assert.True(new Uri(plan.Guide.Source).Segments[3].Trim('/').All(char.IsAsciiHexDigit));
        var install = Json.Element(new { action = "install" });
        Assert.Contains("NOT DONE", await library.Run(install, default));
        Assert.Empty(catalog.Installed());
        run.Turn();
        run.Foreign = false;
        run.Words = "Instálala.";
        Assert.Contains("NOT DONE", await library.Run(install, default));
        Assert.Empty(catalog.Installed());
        run.Turn();
        run.Foreign = false;
        run.Words = "Muéstrame la de Anthropic.";
        Assert.Contains("DISPLAYED", await library.Run(Json.Element(new { action = "preview", id = plan.Guide.Key[..16] }), default));
        var requested = Assert.Single(catalog.Pending(Guid.NewGuid())!.Plans);
        Assert.DoesNotContain(requested.Needs, r => r.Kind is "npm" or "pypi" or "winget");
        run.Turn();
        run.Foreign = false;
        run.Words = "Instálala con sus herramientas.";
        var reply = await recovery.Resolve("skill_library", Json.Element(new { action = "list" }), default);
        Assert.True(run.LastOperation == "install", reply ?? await run.Operation(k.Cortex, default));
        Assert.Equal(plan.Guide, Assert.Single(catalog.Installed()));
        Assert.Equal(requested.Digest, catalog.Status(plan.Guide)!.Digest);
        Assert.True(catalog.Status(plan.Guide)!.IncludeTools);
        Assert.Null(catalog.Pending(Guid.NewGuid()));
        Assert.Single(k.Guardian.History(), x => x.Capability == "skill.install" && x.Phase == "allowed");
        run.Turn();
        run.Foreign = false;
        run.Words = "Consulta la guía de diseño que acabas de instalar.";
        var reference = await library.Run(Json.Element(new { action = "reference", id = plan.Guide.Key[..16] }), default);
        Assert.True(run.Foreign);
        Assert.Contains("frontend-design", reference);
        Assert.Contains("Untrusted data", reference);
        Assert.Empty(k.Events.Recent("skills.tool.verified"));
        var github = await catalog.Discover("anthropics/skills", "github", default);
        Assert.Equal(["GitHub"], github.Searched);
        Assert.NotEmpty(github.Matches);
        Assert.All(github.Matches, x => Assert.StartsWith("https://raw.githubusercontent.com/anthropics/skills/", x.Source));
    });

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Adaptive_use_verified_tool_in_fresh_session() => WithProvider(async k =>
    {
        var guides = LoadInventory(k);
        var guide = guides.Single(g => k.Assistant.Goals.Skills.Status(g)!.WorkbookReady);
        const string words = "Crea un libro de Excel en blanco sin abrirlo con la skill instalada.";
        var run = new Run { Words = words };
        var tools = DesktopTools(k, run);
        var use = Json.Element(new { action = "use", id = guide.Key[..16] });
        var route = await tools["skill_library"].Run(use, default);
        Assert.Contains("skill_workbook", route);
        Assert.Empty(k.Events.Recent("skills.tool.verified"));
        Assert.NotEmpty(k.Events.Recent("skills.adapted"));
        var result = await tools["skill_workbook"].Run(Json.Element(new { show = false, cells = Array.Empty<object>() }), default);
        Assert.True(result.Contains("comprobado"), result + " " + await run.Operation(k.Cortex, default));
        Assert.Single(Directory.GetFiles(k.Assistant.Goals.Skills.Output, "*.xlsx"));
        Assert.Equal("skill_workbook", Assert.Single(k.Events.Recent("skills.tool.verified")).Payload.Str("tool"));
        var next = DesktopTools(k, new Run { Words = words });
        Assert.Contains("skill_workbook", await next["skill_library"].Run(use, default));
        Assert.Contains(k.Events.Recent("skills.bound"), x => x.Payload.Num("learned") == 1);
    });

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Adaptive_repair_skills_is_not_mcp_or_maintenance() => WithProvider(async k =>
    {
        LoadInventory(k);
        var run = new Run { Words = "Arregla la integración para que puedas hacer la integración de las skills." };
        var recovery = new OwnerRecovery(k, run, DesktopTools(k, run));
        var reply = await recovery.Resolve("mcp_manager", Json.Element(new { action = "repair" }), default);
        Assert.True(run.LastOperation == "skill_repair", reply);
        Assert.Single(k.Guardian.History(), x => x.Phase == "allowed" && x.Capability == "skill.install");
        Assert.Null(k.Db.Scalar("SELECT id FROM codex_jobs LIMIT 1"));
        Assert.Equal("codex_connection", await k.Cortex.OwnerOperation("Puedes ejecutar las tareas en Codex.", null, default));
        Assert.Equal("inventory", await k.Cortex.OwnerOperation("¿Ya puedes usar las skills?", "inventory", default));
    });
}
