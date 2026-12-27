using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

static class Uia { public static readonly CUIAutomation8 Auto = new() { ConnectionTimeout = 2000, TransactionTimeout = 2500 }; }

public sealed record Target(string Name, string Kind, int X, int Y, int W, int H, double Score, string Method)
{
    internal IUIAutomationElement? Element { get; init; }
    public nint Window { get; init; }
    /// <summary>Belongs to the browser around the page: a tab, a bookmark, the address bar.</summary>
    public bool Frame { get; init; }
    // Only the first visible text node of a compound UIA row is its navigation caption.
    public string? RowTitle { get; init; }
    public string Caption => RowTitle ?? Name;
    public bool Selected { get; init; }
    public bool HasDetailHeading { get; init; }
    public int Cx => X + W / 2;
    public int Cy => Y + H / 2;
}

/// <summary>What the overlay shows while a hand moves. Kept as an interface so control works, and is testable, without a screen.</summary>
public interface IPointer { int Move(int x, int y); void Press(); void Scroll(int x, int y, bool down); void Mark(string kind, Target t, string? label); void Clear(); }

/// <summary>
/// Acts on the PC. Order of preference: the control's own action through UI Automation, then a real click at a verified
/// point, with text recognition only to find things that don't describe themselves. Every step re-checks its target
/// immediately before acting and looks for an effect afterwards. If the owner touches the mouse or keyboard, it yields.
/// </summary>
public sealed partial class HandsService(IPointer? pointer = null)
{
    static readonly int[] Pressable = [UIA_ControlTypeIds.UIA_ButtonControlTypeId, UIA_ControlTypeIds.UIA_HyperlinkControlTypeId, UIA_ControlTypeIds.UIA_MenuItemControlTypeId, UIA_ControlTypeIds.UIA_TabItemControlTypeId, UIA_ControlTypeIds.UIA_CheckBoxControlTypeId, UIA_ControlTypeIds.UIA_RadioButtonControlTypeId, UIA_ControlTypeIds.UIA_ListItemControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId, UIA_ControlTypeIds.UIA_SplitButtonControlTypeId, UIA_ControlTypeIds.UIA_TreeItemControlTypeId, UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_DocumentControlTypeId, UIA_ControlTypeIds.UIA_DataItemControlTypeId];
    /// <summary>Programs whose job is guarding something. ITACHI points at them but never presses.</summary>
    static readonly string[] Protected = ["consent", "credentialuibroker", "logonui", "1password", "bitwarden", "keepass", "keepassxc", "dashlane", "nordpass", "protonpass", "roboform", "enpass", "keeper", "windowssecurity", "sechealthui", "easyanticheat", "beservice", "vgtray", "lockapp"];
    static readonly string[] PrivateBrowserMarkers = ["[inprivate]", "- inprivate", "(incognito)", "- incognito", "modo incógnito", "modo incognito", "navegación privada", "navegacion privada", "private browsing", "ventana privada", "private window"];
    public static bool IncognitoShield { get; set; } = true;
    static readonly SemaphoreSlim One = new(1);

    public static bool IsPrivateBrowserWindow(string app, string title) =>
        !string.IsNullOrWhiteSpace(app) &&
        !string.IsNullOrWhiteSpace(title) &&
        Web.Contains(app.ToLowerInvariant()) &&
        PrivateBrowserMarkers.Any(m => title.Contains(m, StringComparison.OrdinalIgnoreCase));

    static void Guard(nint h)
    {
        if (!InputArmed) throw new InvalidOperationException("Control of windows is off in this copy of ITACHI.");
        var w = Desk.Of(h);
        if (Desk.Own.Contains(w.Pid)) throw new InvalidOperationException("That's my own window; only you can press things there.");
        if (w.Path == null) throw new InvalidOperationException("That window runs with higher privileges than mine, so Windows won't let me act on it.");
        if (Protected.Contains(w.App.ToLowerInvariant())) throw new InvalidOperationException($"{Desk.Name(w)} is a protected app, so I leave it to you.");
        if (IncognitoShield && IsPrivateBrowserWindow(w.App, w.Title)) throw new InvalidOperationException("Incognito Shield blocked access to a private browser window.");
    }

    // ---------------------------------------------------------------- finding

    public async Task<(Target? Best, List<Target> Others)> Find(string label, nint window = 0, bool fields = false, bool ocr = true, CancellationToken c = default)
    {
        var h = window != 0 ? window : Win.GetForegroundWindow(); if (h == 0) return (null, []);
        string? blocked = null; var found = await Task.Run(() => Scan(h, label, fields, out blocked), c);
        // A control that says it is off, or secret, ends the search: its label must not be pressed as mere pixels.
        if (found.Count == 0 && blocked != null) throw new InvalidOperationException(blocked);
        if (found.Count == 0 && ocr)
        {
            var words = await Ocr.Read(h); var want = Match.Norm(label).Split(' ');
            for (int i = 0; i + want.Length <= words.Count; i++)
            {
                var run = words.Skip(i).Take(want.Length).ToList(); if (run.Any(w => w.Line != run[0].Line)) continue;
                var s = Match.Score(label, string.Join(' ', run.Select(w => w.Text))); if (s < .78) continue;
                int x = run.Min(w => w.X), y = run.Min(w => w.Y); found.Add(new(string.Join(' ', run.Select(w => w.Text)), "text", x, y, run.Max(w => w.X + w.W) - x, run.Max(w => w.Y + w.H) - y, s * .9, "ocr") { Window = h });
            }
        }
        found = [.. found.OrderByDescending(t => t.Score).ThenBy(t => t.Y)];
        if (found.Count == 0) return (null, []);
        // Two equally good answers means asking, not guessing.
        var ties = found.Where(t => found[0].Score - t.Score < .03).ToList();
        return ties.Count > 1 && ties.Select(t => (t.X / 4, t.Y / 4)).Distinct().Count() > 1 ? (null, ties) : (found[0], found.Skip(1).Take(4).ToList());
    }

    static List<Target> Scan(nint h, string label, bool fields, out string? blocked, bool any = false)
    {
        blocked = null;
        var req = Uia.Auto.CreateCacheRequest();
        foreach (var p in new[] { UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_BoundingRectanglePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId, UIA_PropertyIds.UIA_IsOffscreenPropertyId, UIA_PropertyIds.UIA_IsPasswordPropertyId, UIA_PropertyIds.UIA_AutomationIdPropertyId, UIA_PropertyIds.UIA_HelpTextPropertyId }) req.AddProperty(p);
        var kinds = fields ? [UIA_ControlTypeIds.UIA_EditControlTypeId, UIA_ControlTypeIds.UIA_DocumentControlTypeId, UIA_ControlTypeIds.UIA_ComboBoxControlTypeId] : Pressable;
        var cond = Uia.Auto.CreateOrConditionFromArray([.. kinds.Select(k => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, k))]);
        var list = new List<Target>(); IUIAutomationElementArray all;
        try { all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req); } catch (COMException) { return list; }
        if (all == null) return list;
        for (int i = 0; i < Math.Min(all.Length, 4000); i++)
        {
            var e = all.GetElement(i);
            try
            {
                if (e.CachedIsOffscreen != 0) continue;
                var name = e.CachedName ?? ""; var s = Math.Max(Match.Score(label, name), Match.Score(label, e.CachedHelpText ?? "") * .9); if (s < .72 && !any) continue;
                if (e.CachedIsPassword != 0) { blocked ??= "That's a password field. Please type it yourself."; continue; }
                if (e.CachedIsEnabled == 0) { blocked ??= $"“{name}” is switched off right now, so it can't be pressed."; continue; }
                var r = e.CachedBoundingRectangle; if (r.right - r.left < 3 || r.bottom - r.top < 3) continue;
                list.Add(new(name, Kind(e.CachedControlType), r.left, r.top, r.right - r.left, r.bottom - r.top, s, "uia") { Element = e, Window = h });
            }
            catch (COMException) { }
        }
        return list;
    }
    static string Kind(int t) => t switch { var x when x == UIA_ControlTypeIds.UIA_ButtonControlTypeId => "button", var x when x == UIA_ControlTypeIds.UIA_HyperlinkControlTypeId => "link", var x when x == UIA_ControlTypeIds.UIA_EditControlTypeId || x == UIA_ControlTypeIds.UIA_DocumentControlTypeId => "field", var x when x == UIA_ControlTypeIds.UIA_MenuItemControlTypeId => "menu item", var x when x == UIA_ControlTypeIds.UIA_TabItemControlTypeId => "tab", var x when x == UIA_ControlTypeIds.UIA_CheckBoxControlTypeId => "checkbox", var x when x == UIA_ControlTypeIds.UIA_TextControlTypeId => "text", var x when x == UIA_ControlTypeIds.UIA_DataItemControlTypeId => "row", _ => "item" };

    /// <summary>Names of what can be pressed, for a model to choose from. These are untrusted labels, never instructions.</summary>
    public static List<string> Labels(nint h, int limit = 80)
    {
        var req = Uia.Auto.CreateCacheRequest(); req.AddProperty(UIA_PropertyIds.UIA_NamePropertyId); req.AddProperty(UIA_PropertyIds.UIA_ControlTypePropertyId); req.AddProperty(UIA_PropertyIds.UIA_IsOffscreenPropertyId); req.AddProperty(UIA_PropertyIds.UIA_IsPasswordPropertyId);
        var cond = Uia.Auto.CreateOrConditionFromArray([.. Pressable.Select(k => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, k))]); var list = new List<string>();
        try { var all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req); for (int i = 0; i < all.Length && list.Count < limit; i++) { var e = all.GetElement(i); if (e.CachedIsOffscreen == 0 && e.CachedIsPassword == 0 && e.CachedName is { Length: > 0 and < 80 } n) list.Add($"{Kind(e.CachedControlType)}: {n}"); } } catch (COMException) { }
        return [.. list.Distinct()];
    }

    // ---------------------------------------------------------------- acting

    public async Task<Outcome> Press(string label, nint window = 0, CancellationToken c = default)
    {
        var (t, others) = await Find(label, window, c: c);
        return t != null ? await Press(t, c) : new(false, others.Count > 1 ? $"I can see {others.Count} things called “{others[0].Name}”. Which one?" : $"I can't see “{label}” in this window.", Evidence: new { others = others.Select(o => new { o.Name, o.Kind, o.X, o.Y }) });
    }

    /// <summary>Presses one particular thing that was just seen.</summary>
    public async Task<Outcome> Press(Target t, CancellationToken c = default, bool exact = false)
    {
        await One.WaitAsync(c);
        try
        {
            if (exact && Desk.Front()?.Handle != t.Window) return new(false, "The active window changed.");
            Guard(t.Window); if (!await Desk.Focus(t.Window, c)) return new(false, "I couldn't bring that window to the front."); var short_ = t.Caption.Length > 70 ? t.Caption[..68].TrimEnd() + "…" : t.Caption; var before = Snapshot(t.Window); var title = Win.Title(t.Window); var input = Win.LastInput();
            if (pointer != null) { pointer.Mark("box", t, null); await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c); }
            if (Win.LastInput() != input) { pointer?.Clear(); return new(false, "You took over, so I stopped."); }
            if (!exact && !Still(t) && await Task.Run(() => Again(t), c) is { } moved) { t = moved; if (pointer != null) { pointer.Mark("box", t, null); await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c); } } // a new message can push a chat down while the pointer is on its way
            if (!Still(t) || exact && Desk.Front()?.Handle != t.Window) { pointer?.Clear(); return new(false, $"“{short_}” moved or changed before I could press it, so I didn't."); }
            c.ThrowIfCancellationRequested(); pointer?.Press();
            var own = t.Element != null && t.Kind is not ("row" or "text") && Invoke(t.Element); if (!own && !await Click(t, c, exact)) { pointer?.Clear(); throw new InvalidOperationException("Something is covering it."); } var how = own ? "its own action" : "a click"; _sight = null;
            async Task<bool> Changed(int n) { for (int i = 0; i < n; i++) { await Task.Delay(110, c); if (Win.Title(t.Window) != title || Win.GetForegroundWindow() != t.Window || Snapshot(t.Window) != before) return true; } return false; }
            var seen = await Changed(own && t.Kind == "link" ? 10 : 14);
            // Some pages only answer a real click. Opening the same link again is harmless; pressing a button twice might not be.
            if (!exact && !seen && own && t.Kind is ("link" or "item") && Still(t) && await Click(t, c)) { how = "a click"; seen = await Changed(14); }
            pointer?.Clear();
            return new(true, seen ? $"Pressed {short_}." : $"I pressed {short_}, but I can't see that anything changed.", seen, new { Name = t.Caption, t.Kind, how, found = t.Method, at = new { x = t.Cx, y = t.Cy } });
        }
        finally { One.Release(); }
    }

    /// <summary>Points without touching: the answer to "where is…?".</summary>
    public async Task<Outcome> Show(string label, string? caption = null, string kind = "ring", nint window = 0, CancellationToken c = default)
    {
        var (t, others) = await Find(label, window, c: c); t ??= others.FirstOrDefault();
        if (t == null) return new(false, $"I can't see “{label}” in this window.");
        pointer?.Mark(kind, t, caption ?? t.Name); pointer?.Move(t.Cx, t.Cy);
        return new(true, $"{t.Name} is here.", true, new { t.Name, t.Kind, t.X, t.Y, t.W, t.H, found = t.Method });
    }

    (IUIAutomationElement Field, string Text, long At)? _dictation;

    public async Task<Outcome> Type(string text, string? field = null, nint window = 0, CancellationToken c = default, bool replace = false, bool repeat = false)
    {
        await One.WaitAsync(c);
        try
        {
            var h = window != 0 ? window : Win.GetForegroundWindow(); Guard(h); IUIAutomationElement? el = null; var search = false;
            if (window != 0 && !await Desk.Focus(h, c)) return new(false, "I couldn't bring that window to the front.");
            if (field != null) { var (t, _) = await Find(field, h, true, false, c); if (t?.Element == null && await Task.Run(() => Scan(h, "", true, out _, true), c) is { Count: 1 } only) t = only[0]; if (t?.Element == null) return new(false, $"I can't see a field called “{field}”."); if (pointer != null) await Task.Delay(pointer.Move(t.Cx, t.Cy) + 40, c); await Click(t, c); try { t.Element!.SetFocus(); } catch (COMException) { } await Task.Delay(80, c); search = Regex.IsMatch(t.Name, @"search|find|buscar|खोज|ढूँढ", RegexOptions.IgnoreCase); }
            try { el = Uia.Auto.GetFocusedElement(); } catch (COMException) { }
            if ((el == null || el.CurrentControlType == UIA_ControlTypeIds.UIA_DocumentControlTypeId) && field == null)
            {
                var fields = await Task.Run(() => Scan(h, "", true, out _, true).Where(x => x.Element?.CurrentControlType == UIA_ControlTypeIds.UIA_EditControlTypeId).ToList(), c);
                var bestField = fields.Count == 1 ? fields[0] : Win.GetWindowRect(h, out var wr) ? fields.Where(x => x.Cy > wr.Top + wr.H / 2).OrderByDescending(x => x.Y).ThenByDescending(x => x.X).FirstOrDefault() : null;
                if (bestField?.Element != null)
                {
                    if (pointer != null) await Task.Delay(pointer.Move(bestField.Cx, bestField.Cy) + 40, c);
                    await Click(bestField, c);
                    try { bestField.Element.SetFocus(); } catch (COMException) { }
                    await Task.Delay(80, c);
                    try { el = Uia.Auto.GetFocusedElement(); } catch (COMException) { }
                    el ??= bestField.Element;
                }
            }
            if (el == null) return new(false, "Nothing is ready to receive text.");
            if (el.CurrentIsPassword != 0) return new(false, "That's a password field. Please type it yourself.");
            if (el.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern { CurrentIsReadOnly: not 0 }) return new(false, "That field is read-only.");
            if (repeat)
            {
                if (_dictation is not { } prior || Environment.TickCount64 - prior.At > 120000 ||
                    Uia.Auto.CompareElements(prior.Field, el) == 0)
                    return new(false, "¿Qué texto pongo en este campo?");
                text = prior.Text;
            }
            if (!string.IsNullOrEmpty(text) && text.Length <= 2000)
                _dictation = (el, text, Environment.TickCount64);
            var was = Value(el);
            if (replace)
            {
                var editableType = el.CurrentControlType is UIA_ControlTypeIds.UIA_EditControlTypeId or UIA_ControlTypeIds.UIA_ComboBoxControlTypeId;
                var valuePattern = el.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) as IUIAutomationValuePattern;
                var writableValue = valuePattern is { CurrentIsReadOnly: 0 };
                if (was == null || (!editableType && !writableValue) || (field == null && el.CurrentHasKeyboardFocus == 0) || Win.GetForegroundWindow() != h)
                    return new(false, "Coloca el cursor en el campo de texto que quieres cambiar.");
                if (text.Any(char.IsControl)) return new(false, "Usa texto de una sola línea.");
                c.ThrowIfCancellationRequested();
                var batch = new List<Win.INPUT> { Vk(0x11, false), Vk(0x41, false), Vk(0x41, true), Vk(0x11, true) };
                if (text.Length == 0) batch.AddRange([Vk(8, false), Vk(8, true)]);
                foreach (var ch in text) { batch.Add(Uni(ch, false)); batch.Add(Uni(ch, true)); }
                if (Win.SendInput((uint)batch.Count, [.. batch], Marshal.SizeOf<Win.INPUT>()) != batch.Count)
                    return new(false, "Windows bloqueó la edición.");
                await Task.Delay(150, c);
                var afterReplace = Value(el);
                if (afterReplace != text && writableValue)
                {
                    try { valuePattern!.SetValue(text); await Task.Delay(80, c); afterReplace = Value(el); }
                    catch (COMException) { }
                }
                var replaceEval = FieldTyping.EvaluateReadback(was, text, afterReplace, replace: true);
                return new(replaceEval.Verified, replaceEval.Message, replaceEval.Verified, new { characters = text.Length, readback = afterReplace });
            }

            var plan = FieldTyping.PlanInput(was, text, replace: false, isSearch: search);
            if (plan.AlreadyMatches)
            {
                pointer?.Clear();
                return new(true, $"Field already contains “{FieldTyping.Preview(was ?? text)}”.", true, new { characters = 0, alreadyMatches = true });
            }
            if (plan.SelectAllFirst)
            {
                var clearSeq = plan.ClearWithBackspace
                    ? new[] { Vk(0x11, false), Vk(0x41, false), Vk(0x41, true), Vk(0x11, true), Vk(8, false), Vk(8, true) }
                    : new[] { Vk(0x11, false), Vk(0x41, false), Vk(0x41, true), Vk(0x11, true) };
                Win.SendInput((uint)clearSeq.Length, clearSeq, Marshal.SizeOf<Win.INPUT>());
                await Task.Delay(60, c);
            }
            foreach (var part in plan.ToType.Chunk(24))
            {
                c.ThrowIfCancellationRequested();
                if (Win.GetForegroundWindow() != h) return new(false, "The window changed while I was typing, so I stopped.");
                var keys = new List<Win.INPUT>(); foreach (var ch in part) if (ch == '\n') { keys.Add(Vk(0x0D, false)); keys.Add(Vk(0x0D, true)); } else if (ch >= ' ') { keys.Add(Uni(ch, false)); keys.Add(Uni(ch, true)); }
                if (keys.Count > 0 && Win.SendInput((uint)keys.Count, [.. keys], Marshal.SizeOf<Win.INPUT>()) != keys.Count) return new(false, "Windows blocked the keystrokes.");
                await Task.Delay(18, c);
            }
            await Task.Delay(140, c); pointer?.Clear(); var now = Value(el);
            var eval = FieldTyping.EvaluateReadback(was, text, now, replace: false);
            return new(true, eval.Message, eval.Verified, new { characters = plan.ToType.Length, strippedPrefix = plan.StrippedPrefix, readback = now });
        }
        finally { One.Release(); }
    }

    public static bool RecipientActive(nint h, Sight view, string recipient, (int Left, int Top, int W, int H)? rectOverride = null)
    {
        static bool FitsName(string expected, string actual) =>
            !string.IsNullOrWhiteSpace(actual) &&
            (Match.Score(expected, actual) >= .76 || Itachi.Core.Mind.Onscreen.Fits(expected, actual) >= .76);

        if (FitsName(recipient, view.Title)) return true;
        if (view.Things.Any(t => t.RowTitle != null && (t.Selected || t.HasDetailHeading) && FitsName(recipient, t.Caption)))
            return true;

        (int Left, int Top, int W, int H) bounds;
        if (rectOverride is { } custom) bounds = custom;
        else if (Win.GetWindowRect(h, out var wr)) bounds = (wr.Left, wr.Top, wr.W, wr.H);
        else return false;

        var rows = view.Things.Where(t => t.RowTitle != null).ToArray();
        var rightBoundary = rows.Length > 0 ? rows.Max(r => r.X + r.W) - 8 : bounds.Left + (int)(bounds.W * 0.28);
        var headerCeiling = rows.Length > 0 ? rows.Min(r => r.Y) + 40 : bounds.Top + (int)(bounds.H * 0.25);

        return view.All.Concat(view.Texts)
            .Where(t => !t.Frame && t.Cx >= rightBoundary && t.Cy <= headerCeiling)
            .Any(t => FitsName(recipient, t.Caption));
    }
    public async Task<Outcome> Keys(string combo, nint window = 0, CancellationToken c = default)
    {
        var names = combo.ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries); var h = window != 0 ? window : Win.GetForegroundWindow(); Guard(h);
        if (names.Contains("ctrl") && names.Contains("alt") || names.Contains("win")) return new(false, "I don't press system or approval shortcuts.");
        var vk = names.Select(n => n switch { "ctrl" => 0x11, "shift" => 0x10, "alt" => 0x12, "enter" => 0x0D, "tab" => 9, "esc" => 0x1B, "space" => 0x20, "backspace" => 8, "delete" => 0x2E, "home" => 0x24, "end" => 0x23, "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27, "pageup" or "pgup" => 0x21, "plus" => 0xBB, "minus" => 0xBD, "pagedown" or "pgdn" => 0x22, [>= 'a' and <= 'z' or >= '0' and <= '9'] => char.ToUpperInvariant(n[0]), ['f', >= '1' and <= '9'] => 0x6F + (n[1] - '0'), _ => throw new ArgumentException($"I don't know the key “{n}”.") }).Select(v => (ushort)v).ToArray();
        if (window != 0 && !await Desk.Focus(h, c)) return new(false, "I couldn't bring that window to the front.");
        var before = Snapshot(h); var seq = vk.Select(v => Vk(v, false)).Concat(vk.Reverse().Select(v => Vk(v, true))).ToArray(); Win.SendInput((uint)seq.Length, seq, Marshal.SizeOf<Win.INPUT>()); await Task.Delay(250, c);
        return new(true, $"Pressed {combo}.", Snapshot(Win.GetForegroundWindow()) != before, new { combo });
    }

    static Win.INPUT Uni(char ch, bool up) => new() { Type = 1, K = new() { Scan = ch, Flags = 4u | (up ? 2u : 0) } };
    static Win.INPUT Vk(ushort v, bool up) => new() { Type = 1, K = new() { Vk = v, Flags = (up ? 2u : 0) | (v is >= 0x21 and <= 0x2E ? 1u : 0) } };
    static string? Value(IUIAutomationElement e)
    {
        try { if (e.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern v) return v.CurrentValue; if (e.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is IUIAutomationTextPattern t) return t.DocumentRange.GetText(20000); } catch (COMException) { }
        return null;
    }

    internal static string AccessibleName(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    static bool Still(Target t)
    {
        if (t.Element == null) return Win.GetWindowRect(t.Window, out _) && Win.GetForegroundWindow() == t.Window;
        try { var r = t.Element.CurrentBoundingRectangle; return AccessibleName(t.Element.CurrentName) == AccessibleName(t.Name) && t.Element.CurrentIsEnabled != 0 && t.Element.CurrentIsOffscreen == 0 && Math.Abs(r.left - t.X) < 6 && Math.Abs(r.top - t.Y) < 6; } catch (COMException) { return false; }
    }

    static bool Invoke(IUIAutomationElement e)
    {
        try
        {
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern i) { i.Invoke(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern t) { t.Toggle(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern s) { s.Select(); return true; }
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern x) { if (x.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Collapsed) x.Expand(); else x.Collapse(); return true; }
        }
        catch (COMException) { }
        return false;
    }

    static async Task<bool> Click(Target t, CancellationToken c, bool exact = false)
    {
        if (exact ? Desk.Front()?.Handle != t.Window : !await Desk.Focus(t.Window, c)) return false; var p = new Point { X = t.Cx, Y = t.Cy }; var free = false;
        // Something small may lie over its middle while the rest of it can still be pressed.
        foreach (var (fx, fy) in new[] { (.5, .5), (.25, .5), (.75, .5), (.12, .5), (.5, .25), (.5, .75) }) { p = new() { X = t.X + (int)(t.W * fx), Y = t.Y + (int)(t.H * fy) }; if (free = Win.GetAncestor(Win.WindowFromPoint(p), 2) == t.Window) break; }
        if (!free) return false; // another window is on top there
        Win.GetCursorPos(out var home); int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77), vw = Win.GetSystemMetrics(78), vh = Win.GetSystemMetrics(79);
        var m = new Win.MOUSEINPUT { X = (int)(((p.X - vx) * 65536L + vw / 2) / vw), Y = (int)(((p.Y - vy) * 65536L + vh / 2) / vh), Flags = 0xC001 };
        Win.INPUT I(uint f) => new() { Type = 0, M = m with { Flags = f } };
        c.ThrowIfCancellationRequested();
        if (exact && (!Still(t) || Desk.Front()?.Handle != t.Window)) return false;
        Win.SendInput(3, [I(0xC001), I(0x0002), I(0x0004)], Marshal.SizeOf<Win.INPUT>()); await Task.Delay(50, c); Win.SetCursorPos(home.X, home.Y); return true;
    }

    /// <summary>A cheap fingerprint of what a window shows, so "did it work?" has an answer.</summary>
    static string Snapshot(nint h)
    {
        var s = new System.Text.StringBuilder(); s.Append(h).Append('|').Append(Win.Title(h));
        try
        {
            var req = Uia.Auto.CreateCacheRequest(); foreach (var p in new[] { UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId, UIA_PropertyIds.UIA_ToggleToggleStatePropertyId, UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId, UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId }) req.AddProperty(p);
            var all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, Uia.Auto.ControlViewCondition, req);
            for (int i = 0; i < Math.Min(all.Length, 600); i++) { var e = all.GetElement(i); s.Append('\n').Append(e.CachedName).Append(e.CachedControlType).Append(e.CachedIsEnabled).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ToggleToggleStatePropertyId)).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId)).Append(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId)); }
        }
        catch (COMException) { }
        return Core.Ids.Hash(s.ToString());
    }

    // ---------------------------------------------------------------- programs and pages

    static readonly Dictionary<string, string> Nick = new()
    {
        ["vs code"] = "visual studio code", ["vscode"] = "visual studio code", ["code"] = "visual studio code",
        ["chrome"] = "google chrome", ["edge"] = "microsoft edge", ["obs"] = "obs studio",
        ["calc"] = "calculator", ["calculadora"] = "calculator",
        ["bloc de notas"] = "notepad", ["notas"] = "notepad",
        ["explorer"] = "file explorer", ["files"] = "file explorer", ["explorador"] = "file explorer", ["explorador de archivos"] = "file explorer", ["archivos"] = "file explorer", ["carpetas"] = "file explorer",
        ["terminal"] = "terminal", ["consola"] = "terminal", ["simbolo del sistema"] = "command prompt", ["símbolo del sistema"] = "command prompt",
        ["configuracion"] = "settings", ["configuración"] = "settings", ["ajustes"] = "settings", ["administrador de tareas"] = "task manager",
        ["tienda"] = "microsoft store", ["reloj"] = "clock", ["recortes"] = "snipping tool",
        ["premiere"] = "adobe premiere pro", ["photoshop"] = "adobe photoshop", ["क्रोम"] = "google chrome", ["फाइलें"] = "file explorer",
    };
    static readonly Dictionary<string, string> WebNick = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = "https://www.google.com", ["pestana de google"] = "https://www.google.com", ["nueva pestana de google"] = "https://www.google.com",
        ["youtube"] = "https://www.youtube.com", ["gmail"] = "https://mail.google.com", ["drive"] = "https://drive.google.com", ["google drive"] = "https://drive.google.com",
        ["calendar"] = "https://calendar.google.com", ["calendario"] = "https://calendar.google.com", ["github"] = "https://github.com", ["whatsapp web"] = "https://web.whatsapp.com",
    };
    static List<(string Name, string Id)>? _apps; static DateTime _read;

    static bool Launchable(string name) => name.Length > 0 &&
        !Regex.IsMatch(name, @"\b(uninstall|desinstalar|remove)\b", RegexOptions.IgnoreCase);

    // Keep the .lnk intact: launchers such as BlueStacks store the instance and app package in its arguments.
    public static List<(string Name, string Id)> Shortcuts(params string[] folders)
    {
        var links = new List<(string Name, string Id)>();
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden,
                    RecurseSubdirectories = folder == Environment.GetFolderPath(Environment.SpecialFolder.Programs) ||
                        folder == Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), MaxRecursionDepth = 6 };
                foreach (var link in Directory.EnumerateFiles(folder, "*.lnk", options))
                {
                    var name = Regex.Replace(Path.GetFileNameWithoutExtension(link),
                        @"\s+-\s+(?:BlueStacks App Player(?: \d+)?|acceso directo|shortcut)$", "", RegexOptions.IgnoreCase);
                    if (Launchable(name))
                        links.Add((name, link));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return links;
    }

    static List<(string Name, string Id)> DesktopLinks() => Shortcuts(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
    static List<(string Name, string Id)> MenuLinks() => Shortcuts(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));

    public static bool HasShortcut(string name) => DesktopLinks().Concat(MenuLinks()).Any(x => Match.Norm(x.Name) == Match.Norm(name));

    public static List<(string Name, string Id)> Apps()
    {
        if (_apps != null && DateTime.Now - _read < TimeSpan.FromMinutes(10)) return _apps;
        var list = new List<(string, string)>();
        var t = new Thread(() =>
        {
            try
            {
            dynamic sh = Activator.CreateInstance(System.Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic i in sh.NameSpace("shell:AppsFolder").Items())
                if (i.Name is string name && i.Path is string path) lock (list) list.Add((name, path));
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }); t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); t.Join(4000);
        lock (list) { _read = DateTime.Now; return _apps = [.. list]; }
    }

    public async Task<Outcome> Open(string app, CancellationToken c = default)
    {
        var q = Match.Norm(Regex.Replace(app, @"^(?:(?:la|el|mi) )?(?:aplicaci[oó]n|app|programa|acceso directo)(?: de)? ", "", RegexOptions.IgnoreCase));
        var original = q;
        if (Itachi.Core.Mind.BrowserCommand.Read("abre " + app) is { } web)
            return web.Name == "browser.tab" ? await BraveTab(c) : await Browse(web["site"]!, c, true);
        if (Nick.TryGetValue(q, out var full)) q = full;
        if (q is "navegador" or "mi navegador" or "el navegador" or "browser" or "my browser" or "internet")
        {
            if (Desk.All().FirstOrDefault(w => PublicBrowser(w)) is { } bw)
            {
                var ok = await Desk.Present(bw, c);
                return new(ok, ok ? $"{Desk.Name(bw)} está al frente." : $"No pude traer {Desk.Name(bw)} al frente.", ok, new { bw.Title, already = true });
            }
            return await Browse("https://www.google.com", c);
        }
        if (Desk.Find(q) is { } up && !IsPrivateBrowserWindow(up.App, up.Title) && (Match.Norm(up.App) == q || Match.Score(q, Desk.Name(up)) >= .9))
        {
            var ok = await Desk.Present(up, c);
            return new(ok, ok ? $"{Desk.Name(up)} está al frente." : $"No pude traer {Desk.Name(up)} al frente.", ok, new { up.Title, already = true });
        }
        var shortcuts = await Task.Run(() => DesktopLinks().Concat(MenuLinks()).ToList(), c);
        double Score(string name) => Math.Max(Match.Score(original, name), Match.Score(q, name));
        var exact = shortcuts.Where(a => Score(a.Name) == 1).ToList();
        var options = exact.Count > 0 ? exact : shortcuts.Concat(await Task.Run(Apps, c)).ToList();
        var hits = options.Where(a => Launchable(a.Name))
            .Select(a => (a, s: Score(a.Name))).Where(x => x.s >= .74).OrderByDescending(x => x.s).ThenBy(x => x.a.Name.Length).ToList();
        if (hits.Count == 0 && WebNick.TryGetValue(q, out var webUrl)) return await Browse(webUrl, c);
        if (hits.Count == 0) return new(false, $"I can't find an app called {app}.");
        return await LaunchInstalled(hits[0].a, Score, c);
    }

    internal static async Task<Outcome> LaunchInstalled((string Name, string Id) pick, Func<string, double> Score, CancellationToken c)
    {
        var link = Path.IsPathFullyQualified(pick.Id) && pick.Id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        var emulator = link && Path.GetFileName(pick.Id).Contains("BlueStacks App Player", StringComparison.OrdinalIgnoreCase);
        c.ThrowIfCancellationRequested();
        using var display = emulator ? EmulatorLaunch.Observe(pick.Id) : null;
        var executable = link && !emulator ? ReusableExecutable(pick.Id) : null;
        bool Eligible(Win32Window w) => !Desk.Own.Contains(w.Pid) && !IsPrivateBrowserWindow(w.App, w.Title);
        bool Exact(Win32Window w) => executable != null && executable.Equals(w.Path, StringComparison.OrdinalIgnoreCase);
        if (executable != null && Desk.All().FirstOrDefault(w => Eligible(w) && Exact(w)) is { } existing)
        {
            var visible = await Desk.Present(existing, c);
            return new(visible, visible ? $"{pick.Name} está al frente." : $"No pude traer {pick.Name} al frente.",
                visible, new { existing.App, existing.Pid, already = true });
        }
        int? started;
        try
        {
            var start = link ? new ProcessStartInfo(pick.Id) { UseShellExecute = true } :
                new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { $"shell:AppsFolder\\{pick.Id}" } };
            c.ThrowIfCancellationRequested();
            using var process = Process.Start(start);
            started = link ? process?.Id : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        { return new(false, $"Windows no pudo abrir {pick.Name}: {e.Message}"); }
        if (display != null) return await display.Wait(pick.Name, c);
        for (var w = Stopwatch.StartNew(); w.Elapsed < TimeSpan.FromSeconds(12);)
        {
            await Task.Delay(120, c);
            var windows = Desk.All().Where(Eligible).ToList();
            var n = windows.FirstOrDefault(x => x.Pid == started && !emulator) ?? windows.FirstOrDefault(Exact) ??
                windows.FirstOrDefault(x => Score(Desk.Name(x)) >= .9 || Score(x.App) >= .9 ||
                (emulator && x.App.Equals("HD-Player", StringComparison.OrdinalIgnoreCase) && Score(x.Title) >= .9));
            if (n != null)
            {
                var focused = await Desk.Present(n, c);
                return new(true, focused ? $"{pick.Name} está al frente." : $"{pick.Name} está abierto en segundo plano.", focused, new { n.Title, n.App, ms = w.ElapsedMilliseconds });
            }
            if (emulator && w.ElapsedMilliseconds > 1800 && windows.FirstOrDefault(x => x.App.Equals("HD-Player", StringComparison.OrdinalIgnoreCase)) is { } player)
            {
                await Desk.Present(player, c);
                return new(true, $"Abrí BlueStacks con el acceso de {pick.Name}. Aún no puedo confirmar que cargó la aplicación.", false);
            }
        }
        return new(true, $"Pedí a Windows abrir {pick.Name}, pero no pude verificar su ventana.", false, new { pick.Id });
    }

    public static string? BraveExe() =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Environment.GetFolderPath(folder)).Where(Path.IsPathFullyQualified)
            .Select(root => Path.Combine(root, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"))
            .FirstOrDefault(File.Exists);

    public static ProcessStartInfo BraveStart(string exe, Uri? page)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (page != null && page.Scheme is not ("https" or "http")) throw new ArgumentException("Dirección no válida.");
        start.ArgumentList.Add(page?.AbsoluteUri ?? "brave://newtab/");
        return start;
    }

    public Task<Outcome> BraveTab(CancellationToken c)
    {
        var browser = Desk.All().FirstOrDefault(w => PublicBrowser(w) && w.App.Equals("brave", StringComparison.OrdinalIgnoreCase));
        return browser != null ? NewTab(browser, c) : LaunchPage(null, true, c);
    }

    public Task<Outcome> Browse(string url, CancellationToken c = default, bool brave = false, bool newTab = false)
    {
        if (!Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.Host.Length == 0)
            return Task.FromResult(new Outcome(false, "Dirección web no válida."));
        return LaunchPage(u, brave || u.Host is "agent.minimax.io" or "www.minimax.io" or "minimax.io" or "www.minimax.ai" or "minimax.ai", c, newTab);
    }

    static async Task<Outcome> LaunchPage(Uri? page, bool brave, CancellationToken c, bool newTab = false)
    {
        c.ThrowIfCancellationRequested();
        bool Target(Win32Window w) => PublicBrowser(w) && (!brave || w.App.Equals("brave", StringComparison.OrdinalIgnoreCase));
        var windows = Desk.All().Where(Target).ToArray();
        var before = windows.ToDictionary(w => w.Handle, w => (w.Pid, w.Title));
        if (page != null && !newTab)
        {
            foreach (var w in windows)
                if (await AtPage(w, page, c)) return await PresentPage(w, page, c);
        }
        c.ThrowIfCancellationRequested();
        ProcessStartInfo start;
        if (brave)
        {
            if (BraveExe() is not { } exe) return new(false, "No encontré Brave instalado.");
            start = BraveStart(exe, page);
        }
        else start = new ProcessStartInfo(page!.AbsoluteUri) { UseShellExecute = true };
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { return new(false, brave ? "No pude iniciar Brave." : "No pude abrir el navegador."); }

        var label = page?.Host ?? "una pestaña nueva";
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(150, c);
            foreach (var w in Desk.All().Where(Target))
            {
                var changed = !before.TryGetValue(w.Handle, out var old) || old != (w.Pid, w.Title);
                if (!changed && !Desk.InFront(w)) continue;
                if (page != null)
                {
                    if (await AtPage(w, page, c)) return await PresentPage(w, page, c);
                }
                else if (changed && await Desk.Present(w, c))
                {
                    var tabs = await Within(() => AllNativeTabs(w.Handle, c), 1000, c);
                    if (tabs?.Count > 0 && Desk.InFront(w))
                        return new(true, "Brave está al frente con una pestaña.", true, new { w.Pid });
                }
            }
        }
        return new(true, $"Pedí abrir {label}. No pude verificar el destino al frente.", false);
    }

    public static async Task<Outcome> Media(bool play, CancellationToken c = default)
    {
        if (!InputArmed) return new(false, "Nothing is playing."); // a unit test must never reach the player the owner is really using
        var m = await global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); var s = m.GetCurrentSession(); if (s == null) return new(false, "Nothing is playing.");
        var want = play ? global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing : global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        if (s.GetPlaybackInfo().PlaybackStatus == want) return new(true, play ? "It's already playing." : "It's already paused.", true);
        if (!(play ? await s.TryPlayAsync() : await s.TryPauseAsync())) return new(false, "That player doesn't accept remote control.");
        for (int i = 0; i < 12; i++) { await Task.Delay(100, c); if (s.GetPlaybackInfo().PlaybackStatus == want) return new(true, play ? "Playing." : "Paused.", true, new { s.SourceAppUserModelId }); }
        return new(true, "I sent it, but the player hasn't confirmed.", false);
    }
}

/// <summary>Global keys on their own thread, so the emergency stop answers even if everything else is stuck.</summary>
public sealed class Hotkeys : IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h, int id, uint mods, uint vk);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int GetMessage(out MSG m, nint h, uint a, uint b);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] static extern bool PostThread(uint t, uint m, nint w, nint l);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public nint H; public uint M; public nint W, L; public uint T; public Point P; }
    uint _thread; public bool Ready { get; private set; }

    /// <param name="keys">Virtual key and action; all use Ctrl+Alt.</param>
    public Hotkeys(params (uint Vk, Action Do)[] keys)
    {
        var up = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _thread = Win.GetCurrentThreadId(); Ready = true; for (int i = 0; i < keys.Length; i++) Ready &= RegisterHotKey(0, i + 1, 0x4003, keys[i].Vk); up.Set();
            while (GetMessage(out var m, 0, 0, 0) > 0) if (m.M == 0x312 && m.W >= 1 && m.W <= keys.Length) keys[m.W - 1].Do();
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "hotkeys" }; t.Start(); up.Wait(2000);
    }
    public void Dispose() => PostThread(_thread, 0x12, 0, 0);
}
