using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace Itachi.Hands;

public sealed partial class HandsService
{
    // Read text nodes from the active web document in DOM order, not the browser toolbar.
    // This keeps table cells together even when the last rows are below the fold.
    public async Task<List<string>> StudioTable(nint window, CancellationToken c)
    {
        Guard(window);
        if (Desk.Front()?.Handle != window || !Browser(window)) return [];
        return await Within(() =>
        {
            var rows = new List<string>();
            try
            {
                var ui = Uia.Auto;
                var root = ui.ElementFromHandle(window);
                IUIAutomationCondition Type(int kind) => ui.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, kind);
                var docs = root.FindAll(TreeScope.TreeScope_Descendants, Type(UIA_ControlTypeIds.UIA_DocumentControlTypeId));
                for (int i = 0; i < docs.Length; i++)
                {
                    var doc = docs.GetElement(i);
                    if (doc.CurrentIsOffscreen != 0 || !doc.CurrentName.Contains("Google AI Studio", StringComparison.OrdinalIgnoreCase)) continue;
                    var uri = (doc.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) as IUIAutomationValuePattern)?.CurrentValue;
                    if (Uri.TryCreate(uri, UriKind.Absolute, out var url) && (url.Host != "aistudio.google.com" || url.AbsolutePath != "/rate-limit")) continue;
                    var req = ui.CreateCacheRequest();
                    req.AddProperty(UIA_PropertyIds.UIA_NamePropertyId);
                    req.AddProperty(UIA_PropertyIds.UIA_IsPasswordPropertyId);
                    var cells = doc.FindAllBuildCache(TreeScope.TreeScope_Descendants, Type(UIA_ControlTypeIds.UIA_TextControlTypeId), req);
                    for (int j = 0; j < Math.Min(cells.Length, 650); j++)
                    {
                        c.ThrowIfCancellationRequested();
                        var el = cells.GetElement(j);
                        if (el.CachedIsPassword == 0 && el.CachedName is { Length: > 0 and < 240 } name) rows.Add(name.Trim());
                    }
                    break;
                }
            }
            catch (COMException) { rows.Clear(); }
            return rows;
        }, Patience, c) ?? [];
    }
}
