using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

public sealed partial class HandsService
{
    static bool PublicBrowser(Win32Window w) => !Desk.Own.Contains(w.Pid) &&
        Web.Contains(w.App.ToLowerInvariant()) && !IsPrivateBrowserWindow(w.App, w.Title);

    internal static bool SameDestination(Uri expected, Uri actual) =>
        actual.IsAbsoluteUri && expected.IsAbsoluteUri && expected.UserInfo.Length == 0 && actual.UserInfo.Length == 0 &&
        actual.Scheme == expected.Scheme && actual.IdnHost.Equals(expected.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        actual.Port == expected.Port && actual.PathAndQuery == expected.PathAndQuery && actual.Fragment == expected.Fragment;

    // Only the top-level browser document counts. An iframe, edit box or matching page title is not URL evidence.
    static List<Uri> ActiveAddresses(Win32Window w, CancellationToken c)
    {
        var found = new List<Uri>();
        try
        {
            if (!PublicBrowser(w) || Win.Pid(w.Handle) != w.Pid) return found;
            var ui = Uia.Auto;
            var root = ui.ElementFromHandle(w.Handle);
            var docs = root.FindAll(TreeScope.TreeScope_Descendants,
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_DocumentControlTypeId));
            for (int i = 0; i < docs.Length; i++)
            {
                c.ThrowIfCancellationRequested();
                var doc = docs.GetElement(i);
                if (!w.Minimized && doc.CurrentIsOffscreen != 0) continue;
                var parent = ui.ControlViewWalker.GetParentElement(doc);
                if (parent == null || !NativeTab(ui, parent, w.Handle)) continue;
                var address = (doc.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) as IUIAutomationValuePattern)?.CurrentValue;
                if (Uri.TryCreate(address, UriKind.Absolute, out var current)) found.Add(current);
            }
        }
        catch (COMException) { }
        return found;
    }

    internal static async Task<bool> AtPage(Win32Window w, Uri expected, CancellationToken c) =>
        (await Within(() => ActiveAddresses(w, c), 900, c))?.Any(u => SameDestination(expected, u)) == true;

    internal static async Task<Outcome> PresentPage(Win32Window w, Uri page, CancellationToken c)
    {
        var ok = await Desk.Present(w, c) && await AtPage(Desk.Of(w.Handle), page, c) && Desk.InFront(w);
        return new(true, ok ? $"{page.Host} está al frente en {w.App}." : $"No pude confirmar {page.Host} al frente.",
            ok, new { w.App, w.Pid });
    }

    // Use the browser's actual tab-strip control, never a similarly labelled web button.
    static bool InvokeNewTab(Win32Window browser, CancellationToken c)
    {
        var dispatched = false;
        try
        {
            var ui = Uia.Auto;
            var buttons = ui.ElementFromHandle(browser.Handle).FindAll(TreeScope.TreeScope_Descendants,
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_ButtonControlTypeId));
            for (var i = 0; i < buttons.Length; i++)
            {
                c.ThrowIfCancellationRequested();
                var button = buttons.GetElement(i);
                if (button.CurrentClassName?.EndsWith("NewTabButton", StringComparison.Ordinal) != true ||
                    button.CurrentIsEnabled == 0 || button.CurrentIsOffscreen != 0 || !NativeTab(ui, button, browser.Handle) ||
                    button.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is not IUIAutomationInvokePattern action) continue;
                c.ThrowIfCancellationRequested();
                if (!Desk.InFront(browser) || !InputArmed) return false;
                dispatched = true;
                action.Invoke();
                return true;
            }
        }
        catch (COMException) { }
        return dispatched;
    }

    public async Task<Outcome> NewTab(Win32Window browser, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        if (!InputArmed || !PublicBrowser(browser) || !await Desk.Present(browser, c))
            return new(false, "No pude enfocar el navegador.");
        var count = (await Within(() => AllNativeTabs(browser.Handle, c), 1200, c))?.Count;
        if (!Desk.InFront(browser)) return new(false, "El navegador perdió el foco.");
        Guard(browser.Handle);
        if (!InvokeNewTab(browser, c))
        {
            c.ThrowIfCancellationRequested();
            if (!Desk.InFront(browser) || !InputArmed) return new(false, "El navegador perdió el foco.");
            var sent = await Keys("ctrl+t", browser.Handle, c);
            if (!sent.Ok) return sent;
        }
        for (var i = 0; i < 8 && count > 0 && Desk.InFront(browser); i++)
        {
            var now = await Within(() => AllNativeTabs(browser.Handle, c), 700, c);
            if (now?.Count > count && Desk.InFront(browser))
                return new(true, $"Pestaña nueva al frente en {browser.App}.", true);
            await Task.Delay(125, c);
        }
        return new(true, "Solicité una pestaña nueva. No pude verificarla al frente.", false);
    }
}
