using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

public sealed partial class HandsService
{
    public sealed record BrowserTabInfo(long Window, string Browser, string Title, bool ActiveWindow, bool Minimized);

    // Browser chrome only. A site may contain its own "tabs" and must never receive this click.
    static bool NativeTab(IUIAutomation ui, IUIAutomationElement item, nint window)
    {
        var walker = ui.ControlViewWalker;
        for (var i = 0; i < 24; i++)
        {
            if (item.CurrentControlType == UIA_ControlTypeIds.UIA_DocumentControlTypeId) return false;
            if (item.CurrentNativeWindowHandle == window) return true;
            item = walker.GetParentElement(item);
            if (item == null) break;
        }
        return false;
    }

    public static bool TabMatches(string title, string target)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(target)) return false;
        if (Regex.IsMatch(title, @"(?<![\p{L}\d])" + Regex.Escape(target.Trim()) + @"(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return true;
        var normTitle = " " + Match.Norm(title) + " ";
        var normTarget = " " + Match.Norm(target) + " ";
        return normTarget.Length > 3 && normTitle.Contains(normTarget, StringComparison.Ordinal);
    }

    static List<string> AllNativeTabs(nint window, CancellationToken c)
    {
        var found = new List<string>();
        try
        {
            var ui = Uia.Auto;
            var root = ui.ElementFromHandle(window);
            var items = root.FindAll(TreeScope.TreeScope_Descendants,
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TabItemControlTypeId));
            for (var n = 0; n < items.Length; n++)
            {
                c.ThrowIfCancellationRequested();
                var item = items.GetElement(n);
                if (item.CurrentName is { Length: > 0 } title && NativeTab(ui, item, window))
                    found.Add(AccessibleName(title));
            }
        }
        catch (COMException) { }
        return found;
    }

    public static async Task<List<BrowserTabInfo>> ListTabs(CancellationToken c = default)
    {
        var front = Desk.Front()?.Handle ?? 0;
        var browsers = Desk.All()
            .Where(w => !Desk.Own.Contains(w.Pid) && Web.Contains(w.App.ToLowerInvariant()))
            .Where(w => !IsPrivateBrowserWindow(w.App, w.Title))
            .ToArray();
        var result = new List<BrowserTabInfo>();
        foreach (var w in browsers)
        {
            c.ThrowIfCancellationRequested();
            var active = w.Handle == front;
            // Chromium exposes its native tab strip even when another tab is selected and the window is minimized.
            var tabs = await Within(() => AllNativeTabs(w.Handle, c), 1800, c);
            if (tabs is { Count: > 0 })
            {
                foreach (var t in tabs.Distinct())
                    result.Add(new(w.Handle.ToInt64(), w.App, t, active, w.Minimized));
            }
            else if (!string.IsNullOrWhiteSpace(w.Title))
            {
                result.Add(new(w.Handle.ToInt64(), w.App, w.Title, active, w.Minimized));
            }
        }
        return result;
    }

    enum TabSelection { NotReady, Requested, Uncertain }

    static TabSelection SelectNativeTab(nint window, string target, CancellationToken c)
    {
        var requested = false;
        try
        {
            var ui = Uia.Auto;
            var root = ui.ElementFromHandle(window);
            var items = root.FindAll(TreeScope.TreeScope_Descendants,
                ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TabItemControlTypeId));
            for (var n = 0; n < items.Length; n++)
            {
                c.ThrowIfCancellationRequested();
                var item = items.GetElement(n);
                if (item.CurrentName is not { Length: > 0 } title || !TabMatches(title, target) || !NativeTab(ui, item, window)) continue;
                var choice = item.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) as IUIAutomationSelectionItemPattern;
                var invoke = choice == null ? item.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) as IUIAutomationInvokePattern : null;
                if (choice == null && invoke == null || Win.GetForegroundWindow() != window) break;
                c.ThrowIfCancellationRequested();
                requested = true;
                if (choice != null) choice.Select();
                else invoke!.Invoke();
                return TabSelection.Requested;
            }
        }
        catch (COMException) when (requested) { return TabSelection.Uncertain; }
        catch (COMException) { }
        return TabSelection.NotReady;
    }

    static async Task<bool> ShowTab(nint window, string target, CancellationToken c)
    {
        // The accessibility tree may rebuild during activation. Retry discovery only before dispatch.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(c);
        deadline.CancelAfter(3600);
        var token = deadline.Token;
        var selection = TabSelection.NotReady;
        var refocused = false;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Win.GetForegroundWindow() != window || Win.IsIconic(window))
                {
                    if (refocused || !await Desk.Focus(window, token)) return false;
                    refocused = true;
                }
                if (TabMatches(Win.Title(window), target))
                {
                    await Task.Delay(75, token);
                    if (Win.GetForegroundWindow() == window && !Win.IsIconic(window) && TabMatches(Win.Title(window), target))
                        return true;
                }
                else if (selection == TabSelection.NotReady)
                {
                    selection = await Task.Run(() => SelectNativeTab(window, target, token), token).WaitAsync(token);
                }
                await Task.Delay(100, token);
            }
        }
        catch (OperationCanceledException) when (!c.IsCancellationRequested) { return false; }
    }

    public static async Task<Outcome> SwitchTab(string target, string browser, CancellationToken c)
    {
        if (!InputArmed || string.IsNullOrWhiteSpace(target)) return new(false, "El control de ventanas no está disponible.");
        var candidates = Desk.All().Where(w => !Desk.Own.Contains(w.Pid) && Web.Contains(w.App.ToLowerInvariant()))
            .Where(w => browser.Length == 0 || browser.Equals(w.App, StringComparison.OrdinalIgnoreCase))
            .Where(w => !IsPrivateBrowserWindow(w.App, w.Title))
            .OrderByDescending(w => TabMatches(w.Title, target)).ThenBy(w => w.Minimized).ToArray();
        var matched = false;
        var focused = false;
        foreach (var w in candidates)
        {
            c.ThrowIfCancellationRequested();
            Guard(w.Handle);
            if (!TabMatches(w.Title, target))
            {
                var titles = await Within(() => AllNativeTabs(w.Handle, c), 2300, c);
                if (titles?.Any(t => TabMatches(t, target)) != true && (!w.Minimized || titles?.Count > 0)) continue;
            }
            matched = true;
            if (!await Desk.Focus(w.Handle, c)) continue;
            focused = true;
            if (await ShowTab(w.Handle, target, c))
                return new(true, $"{target} está al frente en {w.App}.", true);
            break;
        }
        if (matched) return new(false, focused
            ? $"Encontré la ventana, pero no pude confirmar la pestaña {target} al frente."
            : $"Encontré la ventana de {target}, pero Windows no la trajo al frente.");
        return new(false, $"No encontré una pestaña abierta de {target} en las ventanas accesibles.");
    }
}
