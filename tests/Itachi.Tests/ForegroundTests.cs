using System.Diagnostics;
using Interop.UIAutomationClient;
using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Hands;
using Itachi.Service;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void Foreground_destination_requires_the_exact_page()
    {
        var page = new Uri("https://example.org/Informe?p=2#ventas");
        Assert.True(HandsService.SameDestination(page, new Uri("https://EXAMPLE.ORG/Informe?p=2#ventas")));
        foreach (var other in new[] { "https://example.org/Informe?p=3#ventas", "https://example.org/Informe?p=2#otra",
            "http://example.org/Informe?p=2#ventas", "https://example.org/informe?p=2#ventas",
            "https://example.org.evil.test/Informe?p=2#ventas", "https://example.org:444/Informe?p=2#ventas",
            "https://user@example.org/Informe?p=2#ventas" })
            Assert.False(HandsService.SameDestination(page, new Uri(other)));
        Assert.Null(BrowserCommand.Read("abre Brave con example.org")?["new_tab"]);
        Assert.NotNull(BrowserCommand.Read("abre Brave una nueva pestaña de example.org")?["new_tab"]);
        Assert.NotNull(BrowserCommand.Read("abre Brave example.org en una pestaña nueva")?["new_tab"]);
    }

    [Fact]
    public void Foreground_title_rejects_substrings_and_unrelated_windows()
    {
        Assert.True(HandsService.DocumentTitle("Resumen final.pdf - Visor", "Resumen final.pdf"));
        Assert.True(HandsService.DocumentTitle("Resumen final - Word", "Resumen final.docx"));
        Assert.False(HandsService.DocumentTitle("Resumen final (2).pdf - Visor", "Resumen final.pdf"));
        Assert.False(HandsService.DocumentTitle("Otro Resumen final.pdf - Visor", "Resumen final.pdf"));
        Assert.False(HandsService.DocumentTitle("Resumen final.pdf.exe - Visor", "Resumen final.pdf"));
        Assert.False(HandsService.DocumentTitle("Calculadora", "Resumen final.pdf"));
    }

    [Fact]
    public async Task Foreground_cancel_before_dispatch()
    {
        var c = new CancellationToken(true);
        var hands = new HandsService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hands.OpenFile(Environment.ProcessPath!, c));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hands.Browse("https://example.org/", c));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Desk.Restore(0, c));
        Assert.False(await Desk.Present(Desk.Of(0)));
        Assert.False(await Desk.Restore(0));
    }

    [LiveFact("JARVIS_FOREGROUND_QA")]
    public async Task Foreground_real_shortcut_reuses_executable_with_an_unrelated_label()
    {
        var prior = Desk.Front();
        var dir = Directory.CreateTempSubdirectory("JarvisLink-");
        var exe = Path.Combine(Environment.SystemDirectory, "winver.exe");
        var path = Path.Combine(dir.FullName, dir.Name + ".lnk");
        var existing = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        Assert.Empty(existing);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = ((dynamic)shell).CreateShortcut(path);
        Win32Window? launched = null;
        try
        {
            link.TargetPath = exe;
            link.Arguments = dir.Name;
            link.Save();
            Assert.Null(HandsService.ReusableExecutable(path));
            link.Arguments = "";
            link.Save();
            Assert.Equal(exe, HandsService.ReusableExecutable(path), true);
            Task<Itachi.Core.Guardian.Outcome> Open() => HandsService.LaunchInstalled((dir.Name, path),
                name => Itachi.Hands.Match.Score(dir.Name, name), default);
            var first = await Open();
            Assert.True(first.Verified, first.Message);
            var target = Assert.IsType<Win32Window>(Desk.Front());
            Assert.Equal(exe, target.Path, true);
            launched = target;
            if (prior != null) await Desk.Focus(prior.Handle);
            var second = await Open();
            Assert.True(second.Verified, second.Message);
            Assert.True(Desk.InFront(target));
            Assert.Single(Desk.All(), w => string.Equals(exe, w.Path, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject((object)link);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            if (launched != null && Desk.Of(launched.Handle).Pid == launched.Pid)
                await Desk.Close(launched.Handle);
            if (prior != null) await Desk.Focus(prior.Handle);
            dir.Delete(true);
        }
    }

    [LiveFact("JARVIS_FOREGROUND_QA")]
    public async Task Foreground_restore_real_folder_without_duplicate()
    {
        var prior = Desk.Front();
        var dir = Directory.CreateTempSubdirectory("JarvisFocus-");
        var previous = Desk.All().Select(w => w.Handle).ToHashSet();
        var hands = new HandsService();
        try
        {
            var run = new Run { Words = "Abre la carpeta de prueba" };
            var opened = await run.FollowOpening(hands.OpenFile(dir.FullName));
            Assert.True(opened.Verified, opened.Message);
            var window = Assert.IsType<Win32Window>(Desk.Front());
            Assert.Equal(window.Handle, run.Window);
            var missing = new Run { Words = "Abre la carpeta inexistente" };
            Assert.False((await missing.FollowOpening(hands.OpenFile(Path.Combine(dir.FullName, "missing")))).Ok);
            Assert.Equal(0, missing.Window);
            Assert.Equal("explorer", window.App, true);
            Assert.Contains(dir.Name, window.Title);
            Assert.True(await Desk.Minimize(window.Handle));
            Assert.False(Desk.InFront(window));
            var reopened = await hands.OpenFile(dir.FullName);
            Assert.True(reopened.Verified, reopened.Message);
            Assert.True(Desk.InFront(window));
            Assert.Single(Desk.All(), x => x.App == "explorer" && x.Title.Contains(dir.Name));
        }
        finally
        {
            foreach (var w in Desk.All().Where(w => !previous.Contains(w.Handle) && w.App == "explorer" && w.Title == dir.Name))
                await Desk.Close(w.Handle);
            if (prior != null) await Desk.Focus(prior.Handle);
            dir.Delete();
        }
    }

    [LiveFact("JARVIS_FOREGROUND_QA")]
    public async Task Foreground_real_browser_switch_restore_and_new_tab()
    {
        var prior = Desk.Front();
        var dir = Directory.CreateTempSubdirectory("JarvisBrave-");
        var armed = HandsService.InputArmed;
        var start = new ProcessStartInfo(HandsService.BraveExe()!) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var option in new[] { "--user-data-dir=" + Path.Combine(dir.FullName, "isolated"),
            "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--no-first-run", "--new-window" })
            start.ArgumentList.Add(option);
        var pages = new[] { Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") };
        foreach (var title in pages)
        {
            var file = Path.Combine(dir.FullName, title + ".html");
            await File.WriteAllTextAsync(file, $"<!doctype html><title>{title}</title><p>{title}</p>");
            start.ArgumentList.Add(new Uri(file).AbsoluteUri);
        }
        using var process = Process.Start(start)!;
        var previous = Paths.Data;
        try
        {
            using var k = new Kernel(Path.Combine(dir.FullName, "jarvis"));
            HandsService.InputArmed = true;
            Win32Window? found = null;
            for (var i = 0; i < 80 && found == null; i++)
            {
                await Task.Delay(150);
                found = Desk.All().FirstOrDefault(w => w.Pid == process.Id && pages.Any(t => w.Title.Contains(t)));
            }
            var browser = Assert.IsType<Win32Window>(found);
            Assert.True(await Desk.Present(browser));
            var target = pages.Single(t => !browser.Title.Contains(t));
            Assert.True(await Desk.Minimize(browser.Handle));
            var selected = await HandsService.SwitchTab(target, browser.App, default);
            Assert.True(selected.Verified, selected.Message);
            Assert.True(Desk.InFront(browser));
            var expected = new Uri(Path.Combine(dir.FullName, target + ".html"));
            Assert.True(await HandsService.AtPage(Desk.Of(browser.Handle), expected, default));
            Assert.False(await HandsService.AtPage(Desk.Of(browser.Handle), new Uri(Path.Combine(dir.FullName, "other.html")), default));
            var other = pages.Single(t => t != target);
            var run = new Run { Words = $"Abre {other}" };
            var tools = DesktopTools(k, run);
            Assert.True(await Desk.Minimize(browser.Handle));
            var response = await tools["app_open"].Run(Json.Element(new { app = other }), default);
            Assert.True(run.Verified == 1 && run.Failed == 0, response);
            Assert.Equal(browser.Handle, run.Window);
            Assert.True(Desk.InFront(browser));
            Assert.Contains(other, Desk.Of(browser.Handle).Title);
            var next = new Run { Words = $"Muéstrame la ventana de {target}" };
            response = await DesktopTools(k, next)["window"].Run(Json.Element(new { app = target, @do = "front" }), default);
            Assert.True(next.Verified == 1 && next.Failed == 0, response);
            Assert.Equal(browser.Handle, next.Window);
            Assert.Contains(target, Desk.Of(browser.Handle).Title);
            Assert.Equal(2, (await HandsService.ListTabs()).Count(tab => tab.Window == browser.Handle));
            Assert.True(await Desk.Minimize(browser.Handle));
            var page = await HandsService.PresentPage(Desk.Of(browser.Handle), expected, default);
            Assert.True(page.Verified, page.Message);
            var added = await new HandsService().NewTab(browser, default);
            Assert.True(added.Verified, added.Message);
            Assert.True(Desk.InFront(browser));
        }
        finally
        {
            Paths.Data = previous;
            HandsService.InputArmed = armed;
            if (!process.HasExited)
            {
                foreach (var w in Desk.All().Where(w => w.Pid == process.Id && w.App == "brave"))
                {
                    if (await Desk.Close(w.Handle) || process.HasExited) continue;
                    // Close only our isolated, newly created test profile and its own exit dialog.
                    var ui = new CUIAutomation8();
                    var root = ui.ElementFromHandle(w.Handle);
                    var popup = root.FindFirst(TreeScope.TreeScope_Descendants,
                        ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_WindowControlTypeId));
                    var button = popup?.FindFirst(TreeScope.TreeScope_Descendants,
                        ui.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, "Cerrar todo"));
                    if (button?.CurrentProcessId == process.Id && button.CurrentClassName == "MdTextButton" &&
                        button.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern close) close.Invoke();
                }
                await Task.Run(() => process.WaitForExit(5000));
                Assert.True(process.HasExited, "No se cerró el perfil de prueba.");
            }
            if (prior != null) await Desk.Focus(prior.Handle);
            if (process.HasExited)
            {
                await Task.Delay(500);
                try { dir.Delete(true); } catch (IOException) { }
            }
        }
    }
}
