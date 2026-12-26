using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Interop.UIAutomationClient;
using Itachi.Core.Guardian;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Itachi.Hands;

/// <summary>
/// Multimodal window snapshot with reversible coordinate mapping (image pixels or 0..1000 thousandths -> physical desktop pixels).
/// Secret/password rectangles are masked out in BGRA memory before JPEG encoding so sensitive pixels never leave the PC.
/// </summary>
public sealed record VisualFrame(
    nint Window,
    Box DesktopBounds,
    int ImageWidth,
    int ImageHeight,
    double ScaleX,
    double ScaleY,
    byte[] Jpeg,
    DateTime CapturedAt,
    int MaskedRegions = 0)
{
    public Point ToDesktop(double x, double y, bool thousandths = false)
    {
        static int Map(double value, int imageSize, double scale, int origin, int span, bool normalized)
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            var safeSize = Math.Max(1, imageSize);
            var maxCoord = safeSize - 1.0;
            var imgCoord = normalized ? value * safeSize / 1000.0 : value;
            var clamped = Math.Clamp(imgCoord, 0.0, maxCoord);
            var offset = (int)Math.Round(clamped * scale);
            return origin + Math.Clamp(offset, 0, Math.Max(0, span - 1));
        }

        return new Point
        {
            X = Map(x, ImageWidth, ScaleX, DesktopBounds.Left, DesktopBounds.W, thousandths),
            Y = Map(y, ImageHeight, ScaleY, DesktopBounds.Top, DesktopBounds.H, thousandths)
        };
    }

    public (int X, int Y) ToImage(int desktopX, int desktopY)
    {
        var ix = ScaleX <= 0 ? 0 : (int)Math.Round((desktopX - DesktopBounds.Left) / ScaleX);
        var iy = ScaleY <= 0 ? 0 : (int)Math.Round((desktopY - DesktopBounds.Top) / ScaleY);
        return (Math.Clamp(ix, 0, Math.Max(0, ImageWidth - 1)), Math.Clamp(iy, 0, Math.Max(0, ImageHeight - 1)));
    }
}

public readonly record struct SettlePolicy(
    int MinMs,
    int QuietMs,
    int CeilingMs,
    long TinyPixels,
    long SpinnerMaxArea,
    int SpinnerMinWaitMs,
    int SpinnerStreak)
{
    public static SettlePolicy Default => new(
        MinMs: 100,
        QuietMs: 85,
        CeilingMs: 1500,
        TinyPixels: 600,
        SpinnerMaxArea: 25_000,
        SpinnerMinWaitMs: 550,
        SpinnerStreak: 8);

    public static SettlePolicy None => new(0, 0, 0, 0, 0, 0, 0);
}

public readonly record struct FrameDelta(long ChangedPixels, Box DirtyBounds)
{
    public long DirtyArea => ChangedPixels == 0 ? 0 : Math.Max(0L, DirtyBounds.W) * Math.Max(0L, DirtyBounds.H);
}

public readonly record struct SettledResult(long WaitedMs, int MeaningfulChanges, bool HitCeiling, bool SpinnerCut, bool Stopped)
{
    public static SettledResult None => new(0, 0, false, false, false);
}

public static class ScreenVision
{
    public const int DefaultLongEdge = 1456;
    // Solid dark slate BGRA mask (matches privacy masking so password glyphs and length stay hidden).
    public const byte MaskBlue = 48;
    public const byte MaskGreen = 40;
    public const byte MaskRed = 36;
    public const byte MaskAlpha = 255;

    /// <summary>Proportional downscale so the longer side is at most <paramref name="longEdge"/>. Never upscales.</summary>
    public static (int Width, int Height) Fit(int width, int height, int longEdge = DefaultLongEdge)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (longEdge <= 0) throw new ArgumentOutOfRangeException(nameof(longEdge));
        var longest = Math.Max(width, height);
        if (longest <= longEdge) return (width, height);
        var scale = (double)longEdge / longest;
        return (
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Paints solid dark slate over every desktop rectangle in <paramref name="masks"/> overlapping <paramref name="frameBounds"/>.</summary>
    public static int MaskRects(byte[] bgra, int frameWidth, int frameHeight, Box frameBounds, IReadOnlyList<Box> masks)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (frameWidth <= 0 || frameHeight <= 0 || bgra.Length < frameWidth * frameHeight * 4 || masks.Count == 0)
            return 0;

        var desktopW = frameBounds.W;
        var desktopH = frameBounds.H;
        static int ScaleCoord(int px, int frameSpan, int desktopSpan, bool ceiling)
        {
            if (desktopSpan <= 0 || frameSpan == desktopSpan) return px;
            var v = (double)px * frameSpan / desktopSpan;
            return (int)(ceiling ? Math.Ceiling(v) : Math.Floor(v));
        }

        int applied = 0;
        var stride = frameWidth * 4;
        foreach (var mask in masks)
        {
            var x0 = Math.Clamp(ScaleCoord(mask.Left - frameBounds.Left, frameWidth, desktopW, false), 0, frameWidth);
            var y0 = Math.Clamp(ScaleCoord(mask.Top - frameBounds.Top, frameHeight, desktopH, false), 0, frameHeight);
            var x1 = Math.Clamp(ScaleCoord(mask.Right - frameBounds.Left, frameWidth, desktopW, true), 0, frameWidth);
            var y1 = Math.Clamp(ScaleCoord(mask.Bottom - frameBounds.Top, frameHeight, desktopH, true), 0, frameHeight);
            if (x1 <= x0 || y1 <= y0) continue;

            applied++;
            for (var y = y0; y < y1; y++)
            {
                var rowOffset = y * stride;
                for (var x = x0; x < x1; x++)
                {
                    var p = rowOffset + x * 4;
                    bgra[p] = MaskBlue;
                    bgra[p + 1] = MaskGreen;
                    bgra[p + 2] = MaskRed;
                    bgra[p + 3] = MaskAlpha;
                }
            }
        }
        return applied;
    }

    public static async Task<byte[]> EncodeJpegAsync(byte[] bgra, int srcWidth, int srcHeight, int dstWidth, int dstHeight, double quality = 0.82)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (srcWidth <= 0 || srcHeight <= 0 || dstWidth <= 0 || dstHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth));
        if (bgra.Length < srcWidth * srcHeight * 4)
            throw new ArgumentException("BGRA buffer is smaller than source dimensions.", nameof(bgra));

        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), BitmapPixelFormat.Bgra8, srcWidth, srcHeight, BitmapAlphaMode.Ignore);
        using var stream = new InMemoryRandomAccessStream();
        var props = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue((float)Math.Clamp(quality, 0.2, 0.98), PropertyType.Single) }
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, props);
        encoder.SetSoftwareBitmap(bmp);
        if (dstWidth != srcWidth || dstHeight != srcHeight)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)dstWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)dstHeight;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Linear;
        }
        await encoder.FlushAsync();

        var bytes = new byte[stream.Size];
        await stream.GetInputStreamAt(0).ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>Computes exact changed pixel count and bounding dirty box between two BGRA32 frames of identical dimensions.</summary>
    public static FrameDelta DiffFrames(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int width, int height)
    {
        var count = width * height;
        if (width <= 0 || height <= 0 || previous.Length < count * 4 || current.Length < count * 4)
            return default;

        var prevPixels = MemoryMarshal.Cast<byte, uint>(previous[..(count * 4)]);
        var currPixels = MemoryMarshal.Cast<byte, uint>(current[..(count * 4)]);

        long changed = 0;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            var row = y * width;
            for (int x = 0; x < width; x++)
            {
                // Ignore alpha byte differences; compare RGB channels (bits 0..23).
                if (((prevPixels[row + x] ^ currPixels[row + x]) & 0x00FFFFFFu) == 0) continue;
                changed++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        return changed == 0
            ? default
            : new FrameDelta(changed, new Box { Left = minX, Top = minY, Right = maxX + 1, Bottom = maxY + 1 });
    }

    /// <summary>
    /// Adaptive screen-settle loop: waits at least <see cref="SettlePolicy.MinMs"/>, finishes once no change larger than
    /// <see cref="SettlePolicy.TinyPixels"/> occurs for <see cref="SettlePolicy.QuietMs"/>, cuts repeating spinners early,
    /// and never exceeds <see cref="SettlePolicy.CeilingMs"/>.
    /// </summary>
    public static async Task<SettledResult> RunSettleAsync(
        SettlePolicy policy,
        Func<long> elapsedMs,
        Func<int, CancellationToken, Task> delay,
        Func<FrameDelta?> nextDelta,
        CancellationToken cancel = default)
    {
        if (policy.CeilingMs <= 0) return SettledResult.None;

        long lastChangeMs = elapsedMs();
        int changes = 0;
        Box? lastDirty = null;
        int sameDirtyStreak = 0;

        while (true)
        {
            if (cancel.IsCancellationRequested)
                return new SettledResult(elapsedMs(), changes, false, false, true);

            var now = elapsedMs();
            if (now >= policy.CeilingMs)
                return new SettledResult(now, changes, true, false, false);

            if (now >= policy.MinMs && now - lastChangeMs >= policy.QuietMs)
                return new SettledResult(now, changes, false, false, false);

            var untilQuiet = Math.Max(0L, lastChangeMs + policy.QuietMs - now);
            var untilMin = Math.Max(0L, policy.MinMs - now);
            var waitMs = (int)Math.Clamp(Math.Min(Math.Max(untilQuiet, untilMin), policy.CeilingMs - now), 1L, 30L);

            try { await delay(waitMs, cancel); }
            catch (OperationCanceledException) { return new SettledResult(elapsedMs(), changes, false, false, true); }

            if (nextDelta() is not { } delta) continue;
            if (delta.ChangedPixels <= policy.TinyPixels) continue;

            var area = delta.DirtyArea;
            if (area > 0 && area < policy.SpinnerMaxArea && lastDirty is { } prev && SameDirtyRegion(prev, delta.DirtyBounds))
            {
                sameDirtyStreak++;
                if (sameDirtyStreak >= policy.SpinnerStreak && elapsedMs() >= policy.SpinnerMinWaitMs)
                    return new SettledResult(elapsedMs(), changes, false, true, false);
            }
            else
            {
                lastDirty = area > 0 ? delta.DirtyBounds : null;
                sameDirtyStreak = 1;
            }

            changes++;
            lastChangeMs = elapsedMs();
        }
    }

    static bool SameDirtyRegion(Box a, Box b) =>
        Math.Abs(a.Left - b.Left) <= 4 &&
        Math.Abs(a.Top - b.Top) <= 4 &&
        Math.Abs(a.Right - b.Right) <= 4 &&
        Math.Abs(a.Bottom - b.Bottom) <= 4;
}

public sealed partial class HandsService
{
    VisualFrame? _visual;
    public VisualFrame? LastVisualFrame => _visual;

    public async Task<VisualFrame?> CaptureVisual(nint window = 0, int longEdge = ScreenVision.DefaultLongEdge, CancellationToken c = default)
    {
        var h = window != 0 ? window : Win.GetForegroundWindow();
        if (h == 0) return null;
        Guard(h);
        if (Win.IsIconic(h))
        {
            await Desk.Focus(h, c);
            await Task.Delay(220, c);
        }
        if (!Win.GetWindowRect(h, out var rawBounds) || rawBounds.W < 16 || rawBounds.H < 16)
            return null;

        int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77), vw = Win.GetSystemMetrics(78), vh = Win.GetSystemMetrics(79);
        var bounds = vw > 0 && vh > 0
            ? new Box
            {
                Left = Math.Clamp(rawBounds.Left, vx, vx + vw),
                Top = Math.Clamp(rawBounds.Top, vy, vy + vh),
                Right = Math.Clamp(rawBounds.Right, vx, vx + vw),
                Bottom = Math.Clamp(rawBounds.Bottom, vy, vy + vh)
            }
            : rawBounds;
        if (bounds.W < 16 || bounds.H < 16) return null;

        var usedOwn = false;
        byte[] bgra;
        if (bounds.Left == rawBounds.Left && bounds.Top == rawBounds.Top &&
            bounds.W == rawBounds.W && bounds.H == rawBounds.H &&
            await Task.Run(() => Ocr.Own(h, bounds.W, bounds.H), c) is { } ownPixels)
        {
            bgra = ownPixels;
            usedOwn = true;
        }
        else
        {
            bgra = await Task.Run(() => Ocr.Grab(bounds.Left, bounds.Top, bounds.W, bounds.H), c);
        }

        var masks = await Task.Run(() => CollectPrivacyMasks(h, bounds, includeOverlappingWindows: !usedOwn), c);
        var maskedCount = ScreenVision.MaskRects(bgra, bounds.W, bounds.H, bounds, masks);
        var (imgW, imgH) = ScreenVision.Fit(bounds.W, bounds.H, longEdge);
        var jpeg = await ScreenVision.EncodeJpegAsync(bgra, bounds.W, bounds.H, imgW, imgH);

        return _visual = new VisualFrame(
            h,
            bounds,
            imgW,
            imgH,
            (double)bounds.W / imgW,
            (double)bounds.H / imgH,
            jpeg,
            DateTime.UtcNow,
            maskedCount);
    }

    static List<Box> CollectPrivacyMasks(nint h, Box bounds, bool includeOverlappingWindows)
    {
        var masks = new List<Box>();
        try
        {
            var req = Uia.Auto.CreateCacheRequest();
            req.AddProperty(UIA_PropertyIds.UIA_BoundingRectanglePropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_IsOffscreenPropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_IsPasswordPropertyId);
            var cond = Uia.Auto.CreateAndCondition(
                Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_IsOffscreenPropertyId, false),
                Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_IsPasswordPropertyId, true));
            var passwords = Uia.Auto.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req);
            for (int i = 0; i < (passwords?.Length ?? 0); i++)
            {
                var r = passwords!.GetElement(i).CachedBoundingRectangle;
                if (r.right > r.left && r.bottom > r.top)
                    masks.Add(new Box { Left = r.left - 2, Top = r.top - 2, Right = r.right + 2, Bottom = r.bottom + 2 });
            }
        }
        catch (COMException) { }

        if (includeOverlappingWindows)
        {
            foreach (var other in Desk.All())
            {
                if (other.Handle == h || other.Minimized) continue;
                var hide = Desk.Own.Contains(other.Pid) ||
                           Protected.Contains(other.App.ToLowerInvariant()) ||
                           (IncognitoShield && IsPrivateBrowserWindow(other.App, other.Title));
                if (!hide || !Win.GetWindowRect(other.Handle, out var ob)) continue;
                if (ob.Right > bounds.Left && ob.Left < bounds.Right && ob.Bottom > bounds.Top && ob.Top < bounds.Bottom)
                    masks.Add(ob);
            }
        }
        return masks;
    }

    public async Task<SettledResult> Settle(nint window, CancellationToken c = default)
    {
        if (!InputArmed || window == 0 || !Win.IsWindow(window) || Win.IsIconic(window))
            return SettledResult.None;
        if (!Win.GetWindowRect(window, out var b) || b.W < 16 || b.H < 16)
            return SettledResult.None;

        int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77), vw = Win.GetSystemMetrics(78), vh = Win.GetSystemMetrics(79);
        if (vw > 0 && vh > 0)
        {
            b = new Box
            {
                Left = Math.Clamp(b.Left, vx, vx + vw),
                Top = Math.Clamp(b.Top, vy, vy + vh),
                Right = Math.Clamp(b.Right, vx, vx + vw),
                Bottom = Math.Clamp(b.Bottom, vy, vy + vh)
            };
        }
        if (b.W < 16 || b.H < 16) return SettledResult.None;

        byte[] prev;
        try { prev = Ocr.Grab(b.Left, b.Top, b.W, b.H); }
        catch { return SettledResult.None; }

        var sw = Stopwatch.StartNew();
        return await ScreenVision.RunSettleAsync(
            SettlePolicy.Default,
            () => sw.ElapsedMilliseconds,
            Task.Delay,
            () =>
            {
                if (!Win.IsWindow(window) || Win.IsIconic(window)) return null;
                byte[] next;
                try { next = Ocr.Grab(b.Left, b.Top, b.W, b.H); }
                catch { return null; }
                var delta = ScreenVision.DiffFrames(prev, next, b.W, b.H);
                prev = next;
                return delta;
            },
            c);
    }

    static bool IsPasswordAt(Point pt)
    {
        try
        {
            var el = Uia.Auto.ElementFromPoint(new tagPOINT { x = pt.X, y = pt.Y });
            return el != null && el.CurrentIsPassword != 0;
        }
        catch (COMException) { return false; }
    }

    static (int NormX, int NormY) VirtualPoint(Point pt)
    {
        int vx = Win.GetSystemMetrics(76), vy = Win.GetSystemMetrics(77);
        int vw = Math.Max(1, Win.GetSystemMetrics(78)), vh = Math.Max(1, Win.GetSystemMetrics(79));
        return (
            (int)(((pt.X - vx) * 65536L + vw / 2) / vw),
            (int)(((pt.Y - vy) * 65536L + vh / 2) / vh));
    }

    /// <summary>
    /// Spatial mouse operation at verified physical desktop coordinates (derived from an element or a VisualFrame):
    /// click, double_click, right_click, middle_click, hover, or drag.
    /// </summary>
    public async Task<Outcome> MouseAction(string action, Point start, Point? end = null, nint window = 0, string? label = null, CancellationToken c = default)
    {
        if (action is not ("click" or "double_click" or "right_click" or "middle_click" or "hover" or "drag"))
            return new(false, $"Acción de mouse no soportada: {action}.");
        if (action == "drag" && end == null)
            return new(false, "Falta el punto de destino para arrastrar.");

        await One.WaitAsync(c);
        try
        {
            var h = window != 0 ? window : Win.GetForegroundWindow();
            Guard(h);
            if (!await Desk.Focus(h, c))
                return new(false, "No pude traer esa ventana al frente.");

            if (Win.GetAncestor(Win.WindowFromPoint(start), 2) != h)
                return new(false, "Otra ventana cubre el punto objetivo.");
            if (end is { } dest && Win.GetAncestor(Win.WindowFromPoint(dest), 2) != h)
                return new(false, "Otra ventana cubre el punto de destino.");
            if (IsPasswordAt(start) || (end is { } d0 && IsPasswordAt(d0)))
                return new(false, "Ese punto pertenece a un campo de contraseña; escríbelo tú mismo.");

            var beforeTitle = Win.Title(h);
            var beforeSnap = Snapshot(h);
            var userLastInput = Win.LastInput();
            var targetBox = new Target(label ?? action, "point", start.X - 10, start.Y - 10, 20, 20, 1, "visual") { Window = h };

            if (pointer != null)
            {
                pointer.Mark("box", targetBox, label);
                await Task.Delay(pointer.Move(start.X, start.Y) + 35, c);
            }
            if (Win.LastInput() != userLastInput)
            {
                pointer?.Clear();
                return new(false, "Moviste el mouse, así que cedí el control.");
            }
            c.ThrowIfCancellationRequested();

            Win.GetCursorPos(out var home);
            var (sx, sy) = VirtualPoint(start);
            static Win.INPUT Mouse(int nx, int ny, uint flags) =>
                new() { Type = 0, M = new Win.MOUSEINPUT { X = nx, Y = ny, Flags = flags } };

            if (action == "hover")
            {
                Win.SendInput(1, [Mouse(sx, sy, 0xC001)], Marshal.SizeOf<Win.INPUT>());
                var settledHover = await Settle(h, c);
                pointer?.Clear();
                _sight = null;
                var hoverChanged = settledHover.MeaningfulChanges > 0 || Snapshot(h) != beforeSnap || Win.Title(h) != beforeTitle;
                return new(true, $"Cursor colocado sobre {label ?? $"({start.X}, {start.Y})"}.", true,
                    new { action, at = new { x = start.X, y = start.Y }, settledMs = settledHover.WaitedMs, changed = hoverChanged });
            }

            if (action == "drag")
            {
                var finish = end!.Value;
                pointer?.Press();
                Win.SendInput(2, [Mouse(sx, sy, 0xC001), Mouse(sx, sy, 0x0002)], Marshal.SizeOf<Win.INPUT>());
                await Task.Delay(45, c);
                const int steps = 10;
                for (int i = 1; i <= steps; i++)
                {
                    c.ThrowIfCancellationRequested();
                    var ix = start.X + (finish.X - start.X) * i / steps;
                    var iy = start.Y + (finish.Y - start.Y) * i / steps;
                    var (nx, ny) = VirtualPoint(new Point { X = ix, Y = iy });
                    Win.SendInput(1, [Mouse(nx, ny, 0xC001)], Marshal.SizeOf<Win.INPUT>());
                    await Task.Delay(16, c);
                }
                var (ex, ey) = VirtualPoint(finish);
                Win.SendInput(1, [Mouse(ex, ey, 0x0004)], Marshal.SizeOf<Win.INPUT>());
                await Task.Delay(40, c);
                Win.SetCursorPos(home.X, home.Y);
            }
            else
            {
                var (downFlag, upFlag) = action switch
                {
                    "right_click" => (0x0008u, 0x0010u),
                    "middle_click" => (0x0020u, 0x0040u),
                    _ => (0x0002u, 0x0004u)
                };
                pointer?.Press();
                if (action == "double_click")
                {
                    Win.SendInput(3, [Mouse(sx, sy, 0xC001), Mouse(sx, sy, downFlag), Mouse(sx, sy, upFlag)], Marshal.SizeOf<Win.INPUT>());
                    await Task.Delay(45, c);
                    Win.SendInput(2, [Mouse(sx, sy, downFlag), Mouse(sx, sy, upFlag)], Marshal.SizeOf<Win.INPUT>());
                }
                else
                {
                    Win.SendInput(3, [Mouse(sx, sy, 0xC001), Mouse(sx, sy, downFlag), Mouse(sx, sy, upFlag)], Marshal.SizeOf<Win.INPUT>());
                }
                await Task.Delay(45, c);
                Win.SetCursorPos(home.X, home.Y);
            }

            _sight = null;
            var settled = await Settle(h, c);
            pointer?.Clear();
            var verified = settled.MeaningfulChanges > 0 || Win.Title(h) != beforeTitle || Win.GetForegroundWindow() != h || Snapshot(h) != beforeSnap;
            var targetDesc = label ?? $"({start.X}, {start.Y})";
            var msg = action switch
            {
                "double_click" => verified ? $"Doble clic en {targetDesc}." : $"Hice doble clic en {targetDesc}, pero no detecté cambios visuales aún.",
                "right_click" => verified ? $"Clic derecho en {targetDesc}." : $"Hice clic derecho en {targetDesc}, pero no detecté menú o cambio aún.",
                "middle_click" => verified ? $"Clic central en {targetDesc}." : $"Hice clic central en {targetDesc}.",
                "drag" => verified ? $"Arrastré desde {targetDesc} hasta ({end!.Value.X}, {end.Value.Y})." : $"Arrastré desde {targetDesc}, pero no detecté cambio visual.",
                _ => verified ? $"Clic en {targetDesc}." : $"Hice clic en {targetDesc}, pero no detecté cambio visual aún."
            };
            return new(true, msg, verified, new
            {
                action,
                at = new { x = start.X, y = start.Y },
                to = end is { } d ? new { x = d.X, y = d.Y } : null,
                settledMs = settled.WaitedMs,
                changes = settled.MeaningfulChanges
            });
        }
        finally { One.Release(); }
    }
}
