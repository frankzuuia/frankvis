using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Service;
using static Itachi.Service.SkillLibrary;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void SkillSetup_checks_source_and_identifiers()
    {
        Assert.True(SkillRuntime.PackageName("npm", "@oai/artifact-tool"));
        Assert.True(SkillRuntime.PackageName("winget", "Microsoft.PowerToys"));
        Assert.False(SkillRuntime.PackageName("winget", "installer"));
        foreach (var name in new[] { "--user", "x && exit", "name@latest", "foo/../../app", @"c:\temp\setup.exe", "file:x", "../folder", "git+https://example.org", "@a/b/c", "a..b" })
            Assert.False(SkillRuntime.PackageName("npm", name), name);
        Assert.True(SkillRuntime.Grounded("Add @oai/artifact-tool using Node", new("npm", "@oai/artifact-tool", "@oai/artifact-tool")));
        Assert.False(SkillRuntime.Grounded("Add @oai/artifact-tool using Node", new("npm", "artifact-tool", "@oai/artifact-tool")));
        Assert.False(SkillRuntime.Grounded("Add tools using Node", new("npm", "tools", "Unrelated tools")));
        Assert.False(SkillRuntime.Grounded("Add tools using Node", new("npm", "tools", "Add tools", "1.2.3")));
        Assert.False(SkillRuntime.Grounded("Run tools", new("shell", "tools", "Run tools")));
    }

    [Fact]
    public void SkillSetup_validates_new_workbook_payload()
    {
        Assert.True(WorkbookRuntime.Valid(new("XFD1048576", Number: 4)));
        Assert.False(WorkbookRuntime.Valid(new("XFE1", Number: 4)));
        Assert.False(WorkbookRuntime.Valid(new("A1048577", Number: 4)));
        Assert.False(WorkbookRuntime.Valid(new("A1", Number: 4, Text: "4")));
        Assert.False(WorkbookRuntime.Valid(new("A1", Formula: "=WEBSERVICE(B1)")));
        Assert.True(WorkbookRuntime.Valid(new("A5", Formula: "=SUM(A1:A4)")));
        Assert.False(WorkbookRuntime.Valid(new("A2:A5", Text: "x")));
    }

    [LiveFact("JARVIS_PACKAGES_QA")]
    public async Task SkillSetup_real_package_managers_in_temporary_directory()
    {
        var previous = Paths.Data;
        var temp = Directory.CreateTempSubdirectory("jarvis-pkgs-");
        try
        {
            using var k = new Kernel(temp.FullName);
            foreach (var dep in new[] { new Requirement("npm", "decimal.js", "", "10.6.0"), new Requirement("pypi", "six", "", "1.17.0") })
            {
                var result = await SkillRuntime.CheckOne(k, dep, temp.FullName, true, default);
                output.WriteLine(dep.Name + " " + result.Detail);
                Assert.True(result.Ready, result.Detail);
                Assert.Contains(dep.Version!, result.Detail);
                var checkedAgain = await SkillRuntime.CheckOne(k, dep, temp.FullName, false, default);
                Assert.Equal(result, checkedAgain);
            }
            var missing = await SkillRuntime.CheckOne(k, new("connection", "ChatGPT add-in", ""), temp.FullName, false, default);
            Assert.False(missing.Ready);
            Assert.Empty(k.Assistant.Goals.Skills.Installed());
        }
        finally { Paths.Data = previous; temp.Delete(true); }
    }

    [LiveFact("JARVIS_SKILL_SETUP_QA")]
    public Task SkillSetup_real_batch_owner_decision_and_receipts() => WithProvider(async k =>
    {
        var run = new Run { Words = "Busca una skill para Excel." };
        var library = k.Assistant.Goals.Skills;
        var tools = DesktopTools(k, run);
        var tool = tools["skill_library"];
        var found = await tool.Run(Json.Element(new { action = "search", query = "Excel" }), default);
        Assert.Contains("DISPLAYED", found);
        Assert.Null(library.Pending(run.InstructionId));
        Assert.Empty(library.Installed());
        Assert.False(library.HasWorkbookEngine());
        run.Turn();
        run.Words = "Instala las dos con todas las herramientas que necesiten.";
        var displayed = Assert.IsType<Display>(library.Pending(run.InstructionId));
        foreach (var plan in displayed.Plans)
            output.WriteLine(plan.Guide.Name + " " + Json.Write(plan.Needs));
        Assert.Equal(2, displayed.Plans.Length);
        var live = displayed.Plans.Single(p => p.Guide.Name == "excel-live-control");
        var file = displayed.Plans.Single(p => p.Guide.Name == "Spreadsheets");
        Assert.Contains(file.Needs, d => d.Kind == "npm" && d.Name == WorkbookRuntime.Package);
        Assert.Contains(live.Needs, d => d.Kind is "connection" or "mcp");
        Assert.Null(await k.Cortex.SelectInstallation("¿O sea ya las tienes instaladas?", displayed, default));
        var single = await k.Cortex.SelectInstallation("Instala únicamente la segunda.", displayed, default);
        Assert.Equal(displayed.Plans[1], Assert.Single(single!.Plans));
        var both = await k.Cortex.SelectInstallation(run.Words, displayed, default);
        Assert.Equal(2, both!.Plans.Length);
        Assert.True(both.IncludeTools);
        // Test bulk provisioning against two actual guides without checking or changing Office.
        var publicResults = Json.Read<JsonElement>(await library.Search("pdf", default));
        var external = publicResults.GetProperty("catalog").EnumerateArray().Single(entry =>
            entry.Str("name") == "pdf" && entry.Str("source") == "openai/skills");
        var pdf = Assert.IsType<Guide>(await library.Preview(external.Str("id")!, default));
        var pdfPlan = await k.Cortex.PlanSkill(pdf, default);
        output.WriteLine(pdf.Name + " " + Json.Write(pdfPlan.Needs));
        run.Turn();
        run.Words = "Muéstrame las guías de archivos y PDF.";
        library.Show([file, pdfPlan], run.InstructionId);
        run.Turn();
        run.Words = "Instala ambas guías con sus dependencias.";
        var result = await tool.Run(Json.Element(new { action = "install" }), default);
        output.WriteLine(result);
        Assert.True(library.Installed().Count == 2, result);
        Assert.Null(library.Pending(Guid.NewGuid()));
        var status = Assert.IsType<Receipt>(library.Status(file.Guide));
        Assert.True(status.WorkbookReady, status.Summary);
        Assert.Equal(status.Checks.All(x => x.Ready), status.Complete);
        Assert.Contains("creación local de XLSX comprobada", status.Summary);
        foreach (var check in status.Checks.Where(x => !x.Ready)) Assert.Contains("Pendiente · " + check.Name, status.Summary);
        Assert.Null(library.Status(live.Guide));
        Assert.NotNull(library.Status(pdf));
        Assert.True(library.Status(pdf)!.IncludeTools);
        Assert.True(library.HasWorkbookEngine());
        Assert.Contains("No instalada", await tool.Run(Json.Element(new { action = "install" }), default));
        Assert.Single(k.Guardian.History(), x => x.Phase == "allowed" && x.Capability == "skill.install");
        run.Turn();
        run.Foreign = false;
        run.Words = "Crea un libro con los valores y calcula su total.";
        var write = await tools["skill_workbook"].Run(Json.Element(new { sheet = "Prueba", cells = new object[] {
            new { address = "A1", text = "Total" }, new { address = "B1", number = 11 },
            new { address = "B2", number = 26 }, new { address = "B3", formula = "=SUM(B1:B2)" }
        } }), default);
        output.WriteLine(write);
        Assert.Contains("37", write);
        Assert.Single(Directory.GetFiles(library.Output, "*.xlsx"));
        var restarted = new SkillLibrary(Paths.Data);
        Assert.True(restarted.HasWorkbookEngine());
        var verify = await tool.Run(Json.Element(new { action = "verify", id = file.Guide.Key[..16] }), default);
        Assert.Contains("creación local de XLSX comprobada", verify);
        Assert.Contains("Motor local comprobado", verify);
        Assert.Equal(2, restarted.Installed().Count);
        Assert.DoesNotContain(k.Guardian.History(), x => x.Capability == "message.send");
    });
}
