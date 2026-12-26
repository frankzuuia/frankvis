using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;

namespace Itachi.Hands;

/// <summary>What is visible in one window, top to bottom. The number of a thing is its place in the list, counted from 1.</summary>
public sealed record Sight(nint Window, string Title, List<Target> Things, DateTime At, long Ms)
{
    /// <summary>Plain text in the window, such as a message or the name of a file in a chat. It can be pressed where it stands.</summary>
    public List<Target> Texts { get; init; } = [];
    /// <summary>Everything, in reading order, with a side column (a list of chats, a folder tree) kept apart from the main part. The numbers given to a model count through this.</summary>
    public List<Target> All { get; init; } = Things;
    public int Side { get; init; }
}

/// <summary>
/// Seeing, scrolling and choosing. What a window offers is read from Windows' accessibility tree, as a screen reader does;
/// recognised text fills in for windows that describe nothing. Nothing seen here is stored.
/// </summary>
public sealed partial class HandsService
{
    static readonly int[] Props = [UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_BoundingRectanglePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId, UIA_PropertyIds.UIA_IsOffscreenPropertyId, UIA_PropertyIds.UIA_IsPasswordPropertyId];
    static readonly HashSet<string> Web = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen"];
    Sight? _sight;
    // Pixels one wheel notch moves a page. It starts high on purpose: too short a scroll only costs time, too long a one skips things unseen.
    double _step = 160, _less; bool _overlap;

    public static bool Browser(nint h) => Web.Contains(Desk.Of(h).App.ToLowerInvariant());

    /// <summary>Reads what can be seen and pressed in a window right now.</summary>
    public async Task<Sight> Look(nint h, CancellationToken c = default, bool show = false, bool raise = false)
    {
        Guard(h); var down = raise && Win.IsIconic(h); if (down) { await Desk.Focus(h, c); await Task.Delay(300, c); } // a minimised window shows nothing, so it is brought up first, if the caller may
        if (show && pointer != null && Win.GetWindowRect(h, out var b)) pointer.Mark("look", new(Win.Title(h), "window", b.Left + 8, b.Top + 8, b.W - 16, b.H - 16, 1, "window"), "Looking");
        var w = System.Diagnostics.Stopwatch.StartNew(); var l = await Within(() => Things(h), Patience, c) ?? []; var deaf = w.ElapsedMilliseconds > Patience - 100;
        // A browser builds this tree only once somebody asks for it, so the first answer can be empty.
        // Apps built on a browser, such as WhatsApp, do the same.
        var web = Browser(h); for (int i = 0; i < (down ? 8 : web ? 4 : 3) && !deaf && w.ElapsedMilliseconds < 2 * Patience && (web ? l.Count(t => t.Kind is "link" or "row") < 3 : l.Count < 8 && Hosted(h)); i++) { await Task.Delay(350, c); l = await Within(() => Things(h), Patience, c) ?? l; }
        if (l.Count < 4) try { l.AddRange((await Lines(h)).Where(x => !l.Any(t => t.Name.Contains(x.Name, StringComparison.OrdinalIgnoreCase)))); } catch (InvalidOperationException) { }
        if (show) pointer?.Clear();
        var texts = show && !deaf ? await Within(() => Words(h, l), Patience, c) ?? [] : []; var (all, side) = Order(h, l, texts);
        return _sight = new(h, Win.Title(h), l, DateTime.UtcNow, w.ElapsedMilliseconds) { Texts = texts, All = all, Side = side };
    }

    const int Patience = 5000;
    /// <summary>An app that is asleep or busy can leave a question about its contents unanswered for a minute. After a few seconds it is given up, and the window's picture is read instead.</summary>
    public static async Task<List<T>?> Within<T>(Func<List<T>> ask, int ms, CancellationToken c) { try { return await Task.Run(ask, c).WaitAsync(TimeSpan.FromMilliseconds(ms), c); } catch (TimeoutException) { return null; } }

    /// <summary>The thing with that number in the last look, if the same window is still showing it.</summary>
    public Target? Numbered(int n) => _sight is { } s && DateTime.UtcNow - s.At < TimeSpan.FromMinutes(3) && n >= 1 && n <= s.All.Count ? s.All[n - 1] is { Element: not null } t ? Still(t) ? t : Again(t) : Win.IsWindow(s.Window) ? s.All[n - 1] : null : null;

    /// <summary>The same thing at its new place, when a window has moved its contents since it was seen.</summary>
    static Target? Again(Target t)
    {
        if (t.Element == null) return null; var l = Things(t.Window); if (t.Kind == "text") l = Words(t.Window, l); return l.Where(x => x.Name == t.Name && x.Kind == t.Kind).OrderBy(x => Math.Abs(x.X - t.X) + Math.Abs(x.Y - t.Y)).FirstOrDefault();
    }

    /// <summary>An app whose contents are a web page inside an ordinary window.</summary>
    static bool Hosted(nint h)
    {
        if (Win.Class(h) is var k && (k.StartsWith("Chrome_") || k.StartsWith("WinUIDesktop") || k == "ApplicationFrameWindow")) return true; var found = false;
        EnumChildWindows(h, (x, _) => !(found = Win.Class(x).StartsWith("Chrome_")), 0); return found;
    }

    static List<Target> Words(nint h, List<Target> things, bool includeChildren = false)
    {
        var list = new List<Target>(); if (!Win.GetWindowRect(h, out var win)) return list; IUIAutomationElementArray? all = null; var req = Uia.Auto.CreateCacheRequest(); foreach (var p in Props) req.AddProperty(p);
        try { all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, Uia.Auto.CreateAndCondition(Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_IsOffscreenPropertyId, false), Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TextControlTypeId)), req); } catch (COMException) { }
        for (int i = 0; i < Math.Min(all?.Length ?? 0, 1500) && list.Count < 260; i++)
            try
            {
                var e = all!.GetElement(i); var r = e.CachedBoundingRectangle; var name = AccessibleName(e.CachedName); int x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2;
                if (name.Length < 2 || e.CachedIsPassword != 0 || r.right - r.left < 4 || r.bottom - r.top < 4 || x <= win.Left || x >= win.Right || y <= win.Top || y >= win.Bottom) continue;
                if (!includeChildren && things.Any(t => x >= t.X && x <= t.X + t.W && y >= t.Y && y <= t.Y + t.H && t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) || list.Any(t => t.Name == name && Math.Abs(t.Cy - y) < 8 && Math.Abs(t.Cx - x) < 60)) continue;
                list.Add(new(name, "text", r.left, r.top, r.right - r.left, r.bottom - r.top, 1, "uia") { Element = e, Window = h });
            }
            catch (COMException) { }
        return list;
    }
    // Read the raw accessibility text once, without parsing dates, message text or contact names.
    static List<Target> DescribeRows(nint h, List<Target> things)
    {
        var text = Words(h, things, true);
        var rows = things.Where(t => t.Kind == "row").ToArray();
        var result = new List<Target>();
        foreach (var row in things)
        {
            if (row.Kind != "row") { result.Add(row); continue; }
            var cells = rows.Where(t => t.X >= row.X && t.X + t.W <= row.X + row.W &&
                t.Y >= row.Y && t.Y + t.H <= row.Y + row.H && row.Name.StartsWith(t.Name, StringComparison.Ordinal)).ToArray();
            var first = cells.Where(t => t.Cy < row.Cy && t.H < row.H && t.W < row.W)
                .OrderBy(t => t.Y).ThenBy(t => t.X).FirstOrDefault();
            if (first?.Element == null || LeadingText(first) is not { } caption) { result.Add(row); continue; }
            var top = rows.Where(t => t.X == row.X && t.W == row.W).Min(t => t.Y);
            var heading = text.Any(t => t.Name == caption && t.X >= row.X + row.W && t.Cy < top);
            result.Add(row with { RowTitle = caption, Selected = cells.Any(IsSelected), HasDetailHeading = heading });
        }
        return result;
    }

    static string? LeadingText(Target cell)
    {
        try
        {
            var walker = Uia.Auto.RawViewWalker;
            var element = cell.Element;
            while (element != null)
            {
                if (element.CurrentIsPassword != 0 || element.CurrentIsOffscreen != 0) break;
                if (element.CurrentControlType == UIA_ControlTypeIds.UIA_TextControlTypeId)
                {
                    var title = element.CurrentName?.Trim();
                    return !string.IsNullOrEmpty(title) && cell.Name.StartsWith(title, StringComparison.Ordinal) ? title : null;
                }
                element = walker.GetFirstChildElement(element);
            }
        }
        catch (COMException) { }
        return null;
    }

    public static bool IsSelected(Target target)
    {
        try { return target.Element?.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId)
            is IUIAutomationSelectionItemPattern { CurrentIsSelected: not 0 }; }
        catch (COMException) { return false; }
    }

    static (List<Target> All, int Side) Order(nint h, List<Target> things, List<Target> texts)
    {
        if (Browser(h) || !Win.GetWindowRect(h, out var w)) return ([.. things.Where(t => !t.Frame), .. texts, .. things.Where(t => t.Frame)], 0);
        bool Left(Target t) => t.X + t.W < w.Left + w.W * .45 && t.Cx < w.Left + w.W * .34; var all = things.Concat(texts).OrderBy(t => t.Cy / 14).ThenBy(t => t.X).ToList(); var side = all.Where(Left).ToList(); return ([.. all.Where(t => !Left(t)), .. side], side.Count);
    }

    static List<Target> Things(nint h)
    {
        var list = new List<Target>(); if (!Win.GetWindowRect(h, out var win)) return list; IUIAutomationElementArray? all = null;         var req = Uia.Auto.CreateCacheRequest(); foreach (var p in Props) req.AddProperty(p);
        var cond = Uia.Auto.CreateAndCondition(Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_IsOffscreenPropertyId, false), Uia.Auto.CreateOrConditionFromArray([.. Pressable.Select(k => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, k))]));
        try { all = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req); } catch (COMException) { }
        if (all == null) return list; var raw = new List<Target>(); Box? page = null; var web = Browser(h);
        for (int i = 0; i < Math.Min(all.Length, 4000); i++)
        {
            var e = all.GetElement(i);
            try
            {
                var r = e.CachedBoundingRectangle; var type = e.CachedControlType; if (type == UIA_ControlTypeIds.UIA_DocumentControlTypeId) { if (page == null || (r.right - r.left) * (long)(r.bottom - r.top) > page.Value.W * (long)page.Value.H) page = new() { Left = r.left, Top = r.top, Right = r.right, Bottom = r.bottom }; continue; }
                if (e.CachedIsPassword != 0 || e.CachedIsEnabled == 0) continue; var name = AccessibleName(e.CachedName); if (name.Length == 0) continue;
                int x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2; if (r.right - r.left < 4 || r.bottom - r.top < 4 || x <= win.Left || x >= win.Right || y <= win.Top || y >= win.Bottom) continue;
                raw.Add(new(name, Kind(type), r.left, r.top, r.right - r.left, r.bottom - r.top, 1, "uia") { Element = e, Window = h });
            }
            catch (COMException) { }
        }
        if (raw.Any(t => t.Kind == "row")) raw = DescribeRows(h, raw);
        bool Inside(Target t) => page is { } d && t.Cy >= d.Top && t.Cy <= d.Bottom && t.Cx >= d.Left && t.Cx <= d.Right;
        // The page comes before the browser's own buttons, tabs and bookmarks.
        foreach (var t in raw.Select(t => web && !Inside(t) ? t with { Frame = true } : t).OrderBy(t => t.Frame).ThenBy(t => t.Y / 24).ThenBy(t => t.X))
        {
            // Something scrolled out of the page can still report a place behind the toolbar.
            if (web && page is { } d && t.Y + t.H > d.Top && t.Cy < d.Top && t.Kind == "link" && t.Element != null && t.Y < d.Top - 60 && t.H > 60) continue;
            // A picture and its title are often two links to one place.
            var twin = list.FindIndex(o => o.Kind == t.Kind && Twins(o, t)); if (twin >= 0) { if (t.Name.Length > list[twin].Name.Length) list[twin] = t; continue; }
            if (list.Count(o => o.Name == t.Name) < 4) list.Add(t);
        }
        return list;
    }
    static bool Twins(Target a, Target b)
    {
        var (s, l) = a.Name.Length <= b.Name.Length ? (a.Name, b.Name) : (b.Name, a.Name); if (!l.StartsWith(s.Length > 40 ? s[..40] : s, StringComparison.OrdinalIgnoreCase)) return false;
        int dy = Math.Max(a.Y, b.Y) - Math.Min(a.Y + a.H, b.Y + b.H), dx = Math.Max(a.X, b.X) - Math.Min(a.X + a.W, b.X + b.W); // gaps between the two; below zero they overlap
        return Math.Abs(a.X - b.X) < 70 && dy < 40 && (a.H > 60 || b.H > 60 || dy < 0) || dy < 0 && dx < 60 && (a.H > 60 || b.H > 60);
    }

    static async Task<List<Target>> Lines(nint h) => [.. (await Ocr.Read(h)).GroupBy(x => x.Line).Select(g => { int x = g.Min(a => a.X), y = g.Min(a => a.Y); return new Target(string.Join(' ', g.Select(a => a.Text)), "text", x, y, g.Max(a => a.X + a.W) - x, g.Max(a => a.Y + a.H) - y, .9, "ocr") { Window = h }; }).Where(t => t.Name.Length > 1)];

    /// <summary>All text a window shows, read from its own picture, so nothing lying over it gets in the way.</summary>
    public async Task<List<string>> Text(nint h) { Guard(h); return [.. (await Lines(h)).Select(t => t.Name)]; }

    /// <summary>Finds what the owner described. Two equally good answers come back as a question, never as a guess.</summary>
    public static (Target? Best, List<Target> Others) Choose(string said, IEnumerable<Target> things, double least = .68)
    {
        var l = things.Select(t => t with { Score = Math.Max(Match.Score(said, t.Name), Onscreen.Fits(said, t.Name)) }).Where(t => t.Score >= least).OrderByDescending(t => t.Score).ThenBy(t => t.Y).ToList(); if (l.Count == 0) return (null, []);
        if (l.Any(t => !t.Frame)) l.RemoveAll(t => t.Frame); // a tab often carries the same title as something on its page
        if (l.Any(t => t.Kind is not ("row" or "text") && l[0].Score - t.Score < .03)) l.RemoveAll(t => t.Kind is "row" or "text"); // a row repeats the name of the button inside it
        var ties = l.Where(t => l[0].Score - t.Score < .03).ToList(); return ties.Count > 1 ? (null, ties) : (l[0], [.. l.Skip(1).Take(4)]);
    }

    /// <summary>Looks for something, scrolling down part of a screen at a time, so that nothing is passed unseen, until it appears or the page ends.</summary>
    public async Task<(Target? Best, List<Target> Others, int Screens)> Hunt(string said, nint h, int screens, CancellationToken c = default)
    {
        for (int i = 0, most = (screens * 4 + 2) / 3; ; i++)
        {
            var s = await Look(h, c); var (t, o) = Choose(said, s.Things); if (t != null || o.Count > 0 || i >= most) return (t, o, i);
            if (i == 0 || !Browser(h))
            {
                // A control that says it is off, or secret, ends the search: its label must not be pressed as mere pixels.
                string? blocked = null; if ((await Task.Run(() => Scan(h, said, false, out blocked), c)).Count == 0 && blocked != null) throw new InvalidOperationException(blocked);
                (t, o) = Choose(said, await Task.Run(() => Words(h, s.Things), c), .74); if (t != null || o.Count > 0) return (t, o, i);
                try { (t, o) = Choose(said, await Lines(h), .78); if (t != null || o.Count > 0) return (t, o, i); } catch (InvalidOperationException) { }
            }
            if (await Scroll(true, .6, h, c) is not { Ok: true, Verified: true }) return (null, [], i);
            for (int b = 0; b < 3 && !_overlap; b++) if (await Scroll(false, .3, h, c) is not { Ok: true, Verified: true }) break; // went too far: nothing seen before is still in view
        }
    }

    /// <summary>Scrolls by part of a screen and checks that things really moved. The owner's mouse stays where it is.</summary>
    public Task<Outcome> Scroll(bool down, double pages, nint window, CancellationToken c = default) =>
        ScrollAxis(down ? "down" : "up", pages, window, c);

    sealed record Travel(int Pixels, int Visible, int Matched, int Steps, long Window, bool Stable);

    static (int Pixels, int Matched, long Fingerprint) Displacement(List<Target> marks, bool horizontal, bool forward)
    {
        var distances = new List<int>();
        int matched = 0;
        long fingerprint = 17;
        foreach (var mark in marks)
        {
            try
            {
                var r = mark.Element!.CurrentBoundingRectangle;
                var x = horizontal ? r.left : r.top;
                var size = horizontal ? r.right - r.left : r.bottom - r.top;
                if (size <= 0 || Math.Abs(size - (horizontal ? mark.W : mark.H)) > 2) continue;
                matched++;
                fingerprint = unchecked(fingerprint * 31 + x);
                var travel = ((horizontal ? mark.X : mark.Y) - x) * (forward ? 1 : -1);
                if (Math.Abs(travel) > 2) distances.Add(travel);
            }
            catch (COMException) { }
        }
        distances.Sort();
        return (distances.Count == 0 ? 0 : distances[distances.Count / 2], matched, fingerprint);
    }

    public static (uint Message, int Delta) WheelCommand(string direction) => direction switch
    {
        "up" => (0x020Au, 120),
        "down" => (0x020Au, -120),
        "left" => (0x020Eu, -120),
        "right" => (0x020Eu, 120),
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    public async Task<Outcome> ScrollAxis(string direction, double pages, nint window, CancellationToken c = default)
    {
        Guard(window);
        c.ThrowIfCancellationRequested();
        if (direction is not ("up" or "down" or "left" or "right") || pages <= 0 || !double.IsFinite(pages))
            return new(false, "Invalid scroll direction or amount.");
        if (WorkbookWindow(window)) return ScrollSheet(window, direction, pages < .5, c);
        if (!Win.GetWindowRect(window, out var r) || Win.GetForegroundWindow() != window)
            return new(false, "The window is no longer in front.");
        var horizontal = direction is "left" or "right";
        var forward = direction is "down" or "right";
        var title = Win.Title(window);
        var sight = await Look(window, c);
        var marks = sight.Things.Where(t => t.Element != null && !t.Frame && t.Cy > r.Top + r.H / 8).ToList();
        int x = r.Left + r.W / 2, y = r.Top + r.H / 2;
        var distance = horizontal ? r.W : r.H;
        var notches = Math.Clamp((int)Math.Round(pages * distance / (horizontal ? 120 : _step)), 1, 60);
        var (message, delta) = WheelCommand(direction);
        var pos = (nint)((y & 0xFFFF) << 16 | x & 0xFFFF);
        bool Current() => Win.GetForegroundWindow() == window && !Win.IsIconic(window) && Win.Title(window) == title;
        try
        {
            if (pointer != null)
            {
                await Task.Delay(pointer.Move(x, y), c);
                if (!horizontal) pointer.Scroll(x, y, forward);
            }
            var at = Win.WindowFromPoint(new Point { X = x, Y = y });
            if (at == 0 || Win.GetAncestor(at, 2) != window) at = Inner(window);
            for (int i = 0; i < notches; i++)
            {
                c.ThrowIfCancellationRequested();
                if (!Current()) return new(false, "The active window or title changed during scroll.");
                if (Win.GetAncestor(at, 2) != window)
                {
                    at = Win.WindowFromPoint(new Point { X = x, Y = y });
                    if (Win.GetAncestor(at, 2) != window) return new(false, "The viewport changed during scroll.");
                }
                if (!Win.PostMessage(at, message, delta << 16, pos))
                    return new(false, "Windows blocked the scroll.");
                if (i % 4 == 3) await Task.Delay(16, c);
            }
            long last = 0;
            int moved = 0, same = 0, matched = 0;
            for (var i = 0; i < 22 && same < 4; i++)
            {
                await Task.Delay(90, c);
                // Never send another input here. A momentary overlay can obscure the foreground
                // while Windows refreshes the view. Wait for the same target before measuring it.
                for (var pause = 0; pause < 6 && !Current(); pause++) await Task.Delay(75, c);
                if (!Current()) return new(false, "Focus changed before verification.", Evidence: new
                {
                    sameWindow = Win.GetForegroundWindow() == window,
                    sameTitle = Win.Title(window) == title
                });
                (moved, matched, var now) = Displacement(marks, horizontal, forward);
                same = now == last ? same + 1 : 0;
                last = now;
            }
            var evidence = new Travel(moved, marks.Count, matched, notches, window.ToInt64(), same >= 4);
            _overlap = matched > 0;
            if (moved > 2 && same >= 4)
            {
                if (!horizontal && pages <= 1)
                {
                    var one = Math.Clamp((double)moved / notches, 20, 400);
                    if (one > _step * .95 || Math.Abs(one - _less) < one * .1) (_step, _less) = (one, 0);
                    else _less = one;
                }
                return new(true, $"Scrolled {direction} by {moved} px.", true, evidence);
            }
            if (moved < -2) return new(false, "The view moved in the opposite direction.", Evidence: evidence);
            if (matched > 0 && same >= 4 && matched == marks.Count)
                return new(false, $"No further {direction} movement was observed.", Evidence: evidence);
            return new(true, "Scroll sent. Check the current view before continuing.", false, evidence);
        }
        finally { pointer?.Clear(); _sight = null; }
    }
    /// <summary>The largest child window, where a browser shows its page, for when something else lies on top.</summary>
    static nint Inner(nint h) { nint best = h; long size = 0; EnumChildWindows(h, (k, _) => { if (Win.IsWindowVisible(k) && Win.GetWindowRect(k, out var b) && b.W * (long)b.H > size) { size = b.W * (long)b.H; best = k; } return true; }, 0); return best; }
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint h, Win.EnumProc p, nint l);

    /// <summary>All the way up or down, a screen at a time, because a page may load more as it goes.</summary>
    public async Task<Outcome> ScrollEnd(bool down, nint window, CancellationToken c = default)
    {
        if (WorkbookWindow(window)) return ScrollSheet(window, down ? "bottom" : "top", false, c);
        var reached = down ? "bottom" : "top";
        var title = Win.Title(window);
        var advanced = false;
        int stationary = 0;
        for (int i = 0; i < 12; i++)
        {
            if (Win.Title(window) != title || Win.GetForegroundWindow() != window)
                return new(false, "The window changed before the boundary could be verified.");
            var result = await Scroll(down, stationary == 0 ? 2 : .3, window, c);
            if (result.Evidence is not Travel travel) return result;
            if (travel.Pixels == 0 && travel.Stable && travel.Matched > 0 && travel.Matched == travel.Visible)
            {
                if (++stationary < 2) continue;
                return advanced
                    ? new(true, $"Reached {reached}. No additional movement in two checks.", true, travel)
                    : new(true, $"No movement in two checks toward the {reached}. Verify the visible content.", false, travel);
            }
            if (!result.Ok) return result;
            stationary = 0;
            advanced |= result.Verified;
            if (!result.Verified && travel.Matched == 0) return result;
        }
        return new(true, $"The {reached} was not confirmed. Inspect the current view.", false);
    }
}
