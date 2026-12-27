using System.Text.Json;
using Interop.UIAutomationClient;
using Itachi.Core;
using Itachi.Hands;
using Itachi.Service;
using Itachi.Voice;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void Recovery_voice_continues_only_an_exact_prefix()
    {
        const string real = "excel-live-control. Excel, detectado sin prueba de funcionamiento.";
        Assert.Equal("de funcionamiento.", Conversation.RemainingReading(real, "Excel live control. Excel detectado sin prueba "));
        Assert.Null(Conversation.RemainingReading(real, "Excel live control. Excel ya funciona"));
        Assert.Null(Conversation.RemainingReading(real, "Excel live contro"));
        Assert.Null(Conversation.RemainingReading(real, " "));
        Assert.Null(Conversation.RemainingReading(real, real));
    }

    [Theory]
    [InlineData(0, "Logged in using ChatGPT", "connected")]
    [InlineData(1, "Logged in using ChatGPT", "unknown")]
    [InlineData(0, "Logged in using an API key", "setup")]
    [InlineData(1, "Not logged in", "setup")]
    [InlineData(0, "ChatGPT", "unknown")]
    public void Recovery_session_requires_explicit_success(int exit, string output, string state) =>
        Assert.Equal(state, AccountSummary.LoginState(exit, output));

    [Fact]
    public async Task Recovery_minimize_is_bound_to_one_owner_instruction()
    {
        var run = new Run { Words = "Jarvis, minimiza." };
        var current = run.InstructionId;
        var actions = Enumerable.Range(0, 12).AsParallel().Select(_ =>
            run.OncePerInstruction(current, "minimize:", () => Task.FromResult(Guid.NewGuid().ToString()))).ToArray();
        var first = Assert.Single((await Task.WhenAll(actions)).Distinct());
        run.Turn();
        run.Words = "Ahora minimiza esta otra.";
        Assert.NotEqual(first, await run.OncePerInstruction(run.InstructionId, "minimize:", () => Task.FromResult(Guid.NewGuid().ToString())));
        Assert.Throws<OperationCanceledException>(() => { _ = run.OncePerInstruction(current, "minimize:", () => Task.FromResult("")); });
    }

    [LiveFact("JARVIS_INVENTORY_QA")]
    public async Task Recovery_real_accounts_and_receipts()
    {
        var previous = Paths.Data;
        var profile = Directory.CreateTempSubdirectory("jarvis-accounts-");
        try
        {
            using var k = new Kernel(profile.FullName);
            k.Connectors = new(k);
            var view = new AccountSummary(k);
            var snapshot = await view.Read(default);
            Assert.Equal(["github", "calendar", "drive", "chatgpt"], snapshot.Accounts.Select(x => x.Id));
            Assert.All(snapshot.Accounts.Take(3), a => Assert.Equal("setup", a.State));
            Assert.Equal("connected", snapshot.Accounts.Last().State);
            Assert.Equal(new AccountSummary.Counts(0, 0), snapshot.Mcp);
            Assert.Equal(new AccountSummary.Counts(0, 0), snapshot.Skills);
            var guides = LoadInventory(k);
            var current = await view.Read(default);
            Assert.Equal(new AccountSummary.Counts(1, 2), current.Skills);
            var tested = guides.Single(g => k.Assistant.Goals.Skills.Status(g)!.WorkbookReady);
            File.Delete(Path.Combine(profile.FullName, "skill-runtime", tested.Key + ".json"));
            Assert.Equal(new AccountSummary.Counts(0, 2), (await view.Read(default)).Skills);
            Assert.DoesNotContain(profile.FullName, Json.Write(current));
        }
        finally { Paths.Data = previous; profile.Delete(true); }
    }

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Recovery_install_after_restart_and_replay() => WithProvider(async k =>
    {
        LoadInventory(k);
        var run = new Run { LiveInventory = true, Words = "Instálate las dos skills de Excel con todas sus herramientas y dependencias, por favor." };
        var tools = DesktopTools(k, run);
        var recovery = new OwnerRecovery(k, run, tools);
        var list = Json.Element(new { action = "list" });
        var result = await Task.WhenAll(recovery.Resolve("skill_library", list, default),
            recovery.Resolve("skill_library", list, default));
        Assert.Equal("install", run.LastOperation);
        Assert.Equal(result.First(), result.Last());
        Assert.Contains("Spreadsheets", run.LastReport);
        Assert.Contains("excel-live-control", run.LastReport);
        Assert.Single(k.Guardian.History(), e => e.Phase == "allowed" && e.Capability == "skill.install");
        run.Turn();
        run.Foreign = false;
        run.Words = "¿Qué pasó, Jarvis? Repíteme lo que me dijiste.";
        var again = await recovery.Resolve("skill_library", list, default);
        Assert.Contains("literal", again);
        Assert.Equal(run.LastReport!.Split('\n')[0], run.InventoryLiteral);
        Assert.Single(k.Guardian.History(), e => e.Phase == "allowed" && e.Capability == "skill.install");
        Assert.Null(k.Db.Scalar("SELECT id FROM events WHERE type='skills.inspected' LIMIT 1"));
    });

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Recovery_maintenance_stays_in_bound_chat() => WithProvider(async k =>
    {
        Assert.False(k.Assistant.Goals.Jobs.Pinned);
        var run = new Run { Words = "Debes decirme lo que estás realizando. Arréglate para que me des la información cuando la requiero." };
        var recovery = new OwnerRecovery(k, run, DesktopTools(k, run));
        var reply = await recovery.Resolve(null, default, default);
        Assert.Contains("No se envió", reply);
        Assert.Equal("maintain", run.LastOperation);
        run.Turn();
        run.Words = "¿Ya te arreglaste?";
        var status = await recovery.Resolve("skill_library", Json.Element(new { action = "verify" }), default);
        Assert.Contains("Codex", status);
        Assert.Empty(k.Guardian.History());
        Assert.Null(k.Db.Scalar("SELECT id FROM codex_jobs LIMIT 1"));
        Assert.Equal("other", await k.Cortex.OwnerOperation("No te arregles ni instales nada.", "maintain", default));
        Assert.Equal("other", await k.Cortex.OwnerOperation("¿Sería posible que puedas arreglarte?", null, default));
        Assert.Equal("maintain", await k.Cortex.OwnerOperation("Agrégate esa función.", null, default));
        Assert.Equal("maintain", await k.Cortex.OwnerOperation("Arréglate con eso de lo de Excel.", null, default));
        Assert.Equal("workbook_blank", await k.Cortex.OwnerOperation("Jarvis, abre un libro en blanco.", null, default));
        Assert.Equal("workbook_data", await k.Cortex.OwnerOperation("Crea un libro con los valores y calcula su total.", null, default));
    });

    [LiveFact("JARVIS_MODEL_QA")]
    public Task Recovery_empty_export_drops_unrequested_samples() => WithProvider(async k =>
    {
        LoadInventory(k);
        var run = new Run { Words = "Crea un archivo, una hoja de Excel nueva." };
        var tool = DesktopTools(k, run)["skill_workbook"];
        var input = Json.Element(new { sheet = "", show = false, cells = new[] { new { address = "A1", text = "Producto" } } });
        var reply = await tool.Run(input, default);
        Assert.Contains("comprobado", reply);
        Assert.Equal(reply, await tool.Run(input, default));
        var file = Assert.Single(Directory.GetFiles(k.Assistant.Goals.Skills.Output, "*.xlsx"));
        using var archive = System.IO.Compression.ZipFile.OpenRead(file);
        using var content = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        Assert.DoesNotContain(System.Xml.Linq.XDocument.Load(content).Descendants(), x => x.Name.LocalName is "v" or "f" or "is");
    });

    [LiveFact("JARVIS_VISIBLE_BOOK_QA")]
    public Task Recovery_open_export_via_windows() => WithProvider(async k =>
    {
        LoadInventory(k);
        var prior = Desk.Front();
        var armed = HandsService.InputArmed;
        var run = new Run { Words = "Jarvis, abre un libro en blanco en Excel." };
        var tool = DesktopTools(k, run)["skill_workbook"];
        var folder = k.Assistant.Goals.Skills.Output;
        string[] Exports() => Directory.GetFiles(folder, "*.xlsx").Where(path =>
            Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)).ToArray();
        Assert.False(Directory.Exists(folder));
        try
        {
            HandsService.InputArmed = true;
            var result = await tool.Run(Json.Element(new { sheet = "", cells = Array.Empty<object>() }), default);
            var file = Assert.Single(Exports());
            var matches = Desk.All().Where(x => HandsService.WorkbookWindow(x.Handle) &&
                x.Title.Contains(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase)).ToList();
            var details = new List<string> { $"windows={matches.Count} armed={HandsService.InputArmed}" };
            foreach (var window in matches)
            {
                var ui = new CUIAutomation8();
                var popup = ui.ElementFromHandle(window.Handle).FindFirst(TreeScope.TreeScope_Descendants,
                    ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "NUIDialog"));
                details.Add($"min={window.Minimized} front={Desk.InFront(window)} path={HandsService.CurrentWorkbook(window.Handle, file)} " +
                    $"modal={popup != null} activation={popup?.CurrentName == "Asistente para la activación de Microsoft Office"}");
            }
            output.WriteLine(string.Join(" ", details));
            Assert.True(result.Contains("verificado en primer plano"), result + " " + string.Join(" ", details));
            var front = Assert.IsType<Win32Window>(Desk.Front());
            Assert.True(HandsService.CurrentWorkbook(front.Handle, file));
            Assert.True(HandsService.InspectCell(front.Handle, "A1").Empty);
            Assert.Single(k.Guardian.History(), item => item.Phase == "verified" && item.Capability == "file.open");
            Assert.True(await Desk.Minimize(front.Handle));
            Assert.False(HandsService.CurrentWorkbook(front.Handle, file));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                HandsService.ShowWorkbook(file, new CancellationToken(true)));
            var otherPath = Path.Combine(folder, "other", Path.GetFileName(file));
            Assert.Null(await HandsService.ShowWorkbook(otherPath, default));
            Assert.True(Desk.Of(front.Handle).Minimized);
            var restored = Assert.IsType<Win32Window>(await HandsService.ShowWorkbook(file, default));
            Assert.Equal(front.Handle, restored.Handle);
            Assert.True(HandsService.CurrentWorkbook(restored.Handle, file));
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder))
                foreach (var file in Exports())
                {
                    var title = Path.GetFileNameWithoutExtension(file);
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        await Task.Delay(300);
                        var w = Desk.All().SingleOrDefault(x => HandsService.WorkbookWindow(x.Handle) &&
                            x.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
                        if (w == null) continue;
                        try
                        {
                            DismissTestActivation(w.Handle);
                            if (!await Desk.Focus(w.Handle) || !HandsService.CurrentWorkbook(w.Handle, file)) continue;
                            var getter = typeof(HandsService).GetMethod("WorkbookView",
                                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                            dynamic view = getter.Invoke(null, [w.Handle])!;
                            dynamic book = view.ActiveSheet.Parent;
                            if (!string.Equals((string)book.FullName, file, StringComparison.OrdinalIgnoreCase) || !(bool)book.Saved) break;
                            book.Close(false);
                            await Task.Delay(600);
                            break;
                        }
                        catch (System.Runtime.InteropServices.COMException) when (attempt < 19) { }
                    }
                }
                if (prior != null) await Desk.Focus(prior.Handle);
            }
            finally { HandsService.InputArmed = armed; }
        }
    });

    [LiveFact("JARVIS_FORMULA_QA")]
    public Task Recovery_blank_then_clear_real_excel() => WithProvider(async k =>
    {
        LoadInventory(k);
        var prior = Desk.Front();
        var armed = HandsService.InputArmed;
        dynamic excel = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application", true)!)!;
        dynamic? book = null;
        nint h = 0;
        try
        {
            Assert.Equal(0, (int)excel.Workbooks.Count);
            var run = new Run { Words = "Jarvis, abre un libro en blanco en Excel." };
            var tools = DesktopTools(k, run);
            var created = await tools["skill_workbook"].Run(Json.Element(new { sheet = "", cells = Array.Empty<object>(), show = false }), default);
            Assert.Contains("comprobado", created);
            var file = Assert.Single(Directory.GetFiles(k.Assistant.Goals.Skills.Output, "*.xlsx"));
            excel.DisplayAlerts = false;
            book = excel.Workbooks.Open(file, 0, false, Type.Missing, Type.Missing, Type.Missing, true);
            h = (nint)(int)excel.Hwnd;
            dynamic sheet = book.ActiveSheet;
            Assert.Null((object?)sheet.Range["A1"].Value2);
            sheet.Range["A1"].Value2 = "Producto";
            sheet.Range["B1"].Value2 = "Cantidad";
            sheet.Range["C1"].Value2 = "Precio";
            sheet.Range["D1"].Value2 = "Conservar";
            sheet.Range["C1"].Font.Bold = true;
            excel.Visible = true;
            h = (nint)(int)excel.Hwnd;
            await Task.Delay(3000);
            for (var attempt = 0; attempt < 10; attempt++)
            {
                DismissTestActivation(h);
                await Task.Delay(350);
                try { if ((bool)excel.Ready) break; }
                catch (System.Runtime.InteropServices.COMException) when (attempt < 9) { }
            }
            HandsService.InputArmed = true;
            Assert.True(await Desk.Focus(h));
            Assert.True(HandsService.CurrentWorkbook(h, file));
            Assert.False(HandsService.CurrentWorkbook(h, file + ".other"));
            run.Turn();
            run.Words = "Borra lo de producto, cantidad y precio.";
            Assert.Equal("clear_cells", await run.Operation(k.Cortex, default));
            Assert.True(await Desk.Focus(h));
            var cells = new[] { "A1", "B1", "C1" };
            var tool = tools["workbook_cell"];
            var read = await tool.Run(Json.Element(new { cells }), default);
            var target = Json.Read<JsonElement>(read[read.IndexOf('{')..]).Str("target");
            var clear = Json.Element(new { cells, target, clear = true });
            sheet.Range["B1"].Value2 = "Otro";
            Assert.Contains("NOT DONE", await tool.Run(clear, default));
            Assert.Equal("Producto", (string)sheet.Range["A1"].Value2);
            sheet.Range["B1"].Value2 = "Cantidad";
            var reply = await tool.Run(clear, default);
            Assert.True(reply.Contains("borrado"), reply);
            foreach (var cell in cells) Assert.Null((object?)sheet.Range[cell].Value2);
            Assert.True((bool)sheet.Range["C1"].Font.Bold);
            Assert.Equal("Conservar", (string)sheet.Range["D1"].Value2);
            Assert.False((bool)book.Saved);
            Assert.Contains("NOT DONE", await tool.Run(clear, default));
        }
        finally
        {
            HandsService.InputArmed = armed;
            for (int attempt = 0; attempt < 15; attempt++)
            {
                try
                {
                    if (book != null)
                    {
                        if (h != 0) DismissTestActivation(h);
                        book.Close(false);
                        book = null;
                    }
                    if ((int)excel.Workbooks.Count == 0) excel.Quit();
                    break;
                }
                catch (System.Runtime.InteropServices.COMException) when (attempt < 14) { await Task.Delay(400); }
            }
            await Task.Delay(400);
            if (prior != null) await Desk.Focus(prior.Handle);
        }
    });

    [LiveFact("JARVIS_WAKE_QA")]
    public void Recovery_wake_spanish_audio()
    {
        var folder = Environment.GetEnvironmentVariable("JARVIS_WAKE_QA")!;
        var clips = Directory.GetFiles(folder, "*.pcm").OrderBy(Path.GetFileName).ToArray();
        var positive = clips.Count(f => Path.GetFileName(f).StartsWith("name-"));
        Assert.True(positive > 0 && clips.Length > positive);
        using var ears = new Ears(false, .75f, "Jarvis");
        ears.EnableWake(true);
        Assert.Equal("vosk-es", ears.Detector);
        int hits = 0, falseStarts = 0, missed = 0;
        List<string> errors = [];
        ears.Woken += () => hits++;
        foreach (var file in clips)
        {
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(file));
            var input = new float[samples.Length + 2 * Mic.Rate];
            for (int n = 0; n < samples.Length; n++) input[n + Mic.Rate / 2] = samples[n] / 32768f;
            hits = 0;
            for (int i = 0; i + Mic.Frame <= input.Length; i += Mic.Frame) ears.Hear(input[i..(i + Mic.Frame)]);
            bool name = Path.GetFileName(file).StartsWith("name-");
            if (name && hits == 0) missed++;
            if (!name) falseStarts += hits;
            if (name != (hits > 0)) errors.Add(Path.GetFileName(file));
        }
        var result = $"hits={positive - missed}/{positive} false={falseStarts}/{clips.Length - positive}";
        File.WriteAllLines(Path.Combine(folder, "metrics.txt"), [result, .. errors]);
        Assert.True(missed == 0 && falseStarts == 0, result);
    }
}
