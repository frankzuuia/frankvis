using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.Json.Nodes;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Hands;
using Itachi.Service;
using Itachi.Voice;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Box = Itachi.Hands.Box;
using Point = Itachi.Hands.Point;

namespace Itachi.Tests;

public sealed partial class ApplicationResolutionTests
{
    [Fact]
    public void ScreenVision_fit_and_coordinate_mapping_handle_dpi_and_negative_monitors()
    {
        Assert.Equal((1456, 819), ScreenVision.Fit(1920, 1080, 1456));
        Assert.Equal((800, 600), ScreenVision.Fit(800, 600, 1456));
        Assert.Equal((655, 1456), ScreenVision.Fit(1080, 2400, 1456));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenVision.Fit(0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenVision.Fit(100, -5));

        var primaryBounds = new Box { Left = 100, Top = 50, Right = 2020, Bottom = 1130 }; // 1920x1080
        var frame = new VisualFrame(
            Window: 42,
            DesktopBounds: primaryBounds,
            ImageWidth: 1456,
            ImageHeight: 819,
            ScaleX: 1920.0 / 1456.0,
            ScaleY: 1080.0 / 819.0,
            Jpeg: [0xFF, 0xD8, 0xFF, 0xD9],
            CapturedAt: DateTime.UtcNow);

        Assert.Equal(new Point { X = 100, Y = 50 }, frame.ToDesktop(0, 0));
        var centerPx = frame.ToDesktop(728, 409.5);
        Assert.InRange(centerPx.X, 1059, 1061);
        Assert.InRange(centerPx.Y, 589, 591);

        var centerNorm = frame.ToDesktop(500, 500, thousandths: true);
        Assert.InRange(centerNorm.X, 1059, 1061);
        Assert.InRange(centerNorm.Y, 589, 591);

        var (backX, backY) = frame.ToImage(centerPx.X, centerPx.Y);
        Assert.InRange(backX, 727, 729);
        Assert.InRange(backY, 409, 410);

        // Secondary left monitor with negative virtual-desktop coordinates.
        var leftMonitor = new Box { Left = -1920, Top = -120, Right = 0, Bottom = 960 };
        var leftFrame = frame with { DesktopBounds = leftMonitor };
        Assert.Equal(new Point { X = -1920, Y = -120 }, leftFrame.ToDesktop(0, 0));
        var bottomRight = leftFrame.ToDesktop(1455, 818);
        Assert.InRange(bottomRight.X, -2, -1);
        Assert.InRange(bottomRight.Y, 958, 959);
    }

    [Fact]
    public async Task ScreenVision_privacy_mask_erases_password_pixels_before_jpeg_encoding()
    {
        const int w = 120, h = 80;
        var bounds = new Box { Left = 200, Top = 100, Right = 320, Bottom = 180 };
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 250;     // B
            bgra[i + 1] = 250; // G
            bgra[i + 2] = 250; // R
            bgra[i + 3] = 255; // A
        }

        // Paint bright red "password glyphs" inside desktop box (230,120)..(290,160) -> local (30,20)..(90,60).
        for (int y = 20; y < 60; y++)
            for (int x = 30; x < 90; x++)
            {
                var p = (y * w + x) * 4;
                bgra[p] = 0;
                bgra[p + 1] = 0;
                bgra[p + 2] = 255;
                bgra[p + 3] = 255;
            }

        var passwordBox = new Box { Left = 230, Top = 120, Right = 290, Bottom = 160 };
        var outsideBox = new Box { Left = 500, Top = 500, Right = 600, Bottom = 600 };
        var applied = ScreenVision.MaskRects(bgra, w, h, bounds, [passwordBox, outsideBox]);
        Assert.Equal(1, applied);

        for (int y = 20; y < 60; y++)
            for (int x = 30; x < 90; x++)
            {
                var p = (y * w + x) * 4;
                Assert.Equal(ScreenVision.MaskBlue, bgra[p]);
                Assert.Equal(ScreenVision.MaskGreen, bgra[p + 1]);
                Assert.Equal(ScreenVision.MaskRed, bgra[p + 2]);
            }

        // Exterior pixel stays untouched white.
        Assert.Equal((byte)250, bgra[0]);
        Assert.Equal((byte)250, bgra[1]);
        Assert.Equal((byte)250, bgra[2]);

        var jpeg = await ScreenVision.EncodeJpegAsync(bgra, w, h, 90, 60);
        Assert.True(jpeg.Length > 100);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);

        using var mem = new InMemoryRandomAccessStream();
        await mem.WriteAsync(jpeg.AsBuffer());
        mem.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(mem);
        Assert.Equal(90u, decoder.PixelWidth);
        Assert.Equal(60u, decoder.PixelHeight);
        using var decoded = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        var decodedBytes = new byte[90 * 60 * 4];
        decoded.CopyToBuffer(decodedBytes.AsBuffer());

        // Center of masked region in 90x60 image is (45, 30): must remain dark slate, never bright red.
        var centerOffset = (30 * 90 + 45) * 4;
        Assert.True(decodedBytes[centerOffset + 2] < 65, $"Expected dark red channel in masked area, got {decodedBytes[centerOffset + 2]}");
        Assert.True(decodedBytes[centerOffset] < 75, $"Expected dark blue channel in masked area, got {decodedBytes[centerOffset]}");
    }

    [Fact]
    public async Task ScreenVision_settle_waits_for_quiet_ignores_caret_and_cuts_infinite_spinners()
    {
        var a = new byte[40 * 30 * 4];
        var b = new byte[40 * 30 * 4];
        // Alpha-only change does not count.
        b[3] = 128;
        Assert.Equal(0, ScreenVision.DiffFrames(a, b, 40, 30).ChangedPixels);

        // Paint a 10x8 rectangle at (5,6)..(15,14) -> 80 changed pixels, dirty area = 80.
        for (int y = 6; y < 14; y++)
            for (int x = 5; x < 15; x++)
                b[(y * 40 + x) * 4 + 1] = 200;
        var diff = ScreenVision.DiffFrames(a, b, 40, 30);
        Assert.Equal(80, diff.ChangedPixels);
        Assert.Equal(80, diff.DirtyArea);

        // 1. One real UI render at t=30ms, then quiet -> settles once quiet window passes.
        long clock = 0;
        int step = 0;
        var normal = await ScreenVision.RunSettleAsync(
            SettlePolicy.Default,
            () => clock,
            (ms, _) => { clock += ms; return Task.CompletedTask; },
            () => ++step == 1
                ? new FrameDelta(2400, new Box { Left = 0, Top = 0, Right = 60, Bottom = 40 })
                : new FrameDelta(120, new Box { Left = 2, Top = 2, Right = 14, Bottom = 12 })); // <= 600 px caret ignored
        Assert.False(normal.HitCeiling);
        Assert.False(normal.SpinnerCut);
        Assert.Equal(1, normal.MeaningfulChanges);
        Assert.InRange(normal.WaitedMs, 100, 300);

        // 2. Repeating spinner (< 25,000 px² identical dirty box every frame) cuts early around SpinnerMinWaitMs (550ms), well before 1500ms ceiling.
        clock = 0;
        var spinnerBox = new Box { Left = 100, Top = 100, Right = 140, Bottom = 140 }; // 1600 px²
        var spinner = await ScreenVision.RunSettleAsync(
            SettlePolicy.Default,
            () => clock,
            (ms, _) => { clock += ms; return Task.CompletedTask; },
            () => new FrameDelta(950, spinnerBox));
        Assert.True(spinner.SpinnerCut);
        Assert.False(spinner.HitCeiling);
        Assert.InRange(spinner.WaitedMs, 550, 900);
    }

    [Fact]
    public async Task Multimodal_think_compacts_earlier_screenshots_and_live_streams_jpeg_frame()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-vis-");
        try
        {
            var scripted = new Scripted("local");
            using var k = new Kernel(dir.FullName, minds: _ => [scripted]);
            var pending = new Queue<VisualFrame>([
                new VisualFrame(1, new Box { Left = 0, Top = 0, Right = 800, Bottom = 600 }, 800, 600, 1, 1, [0xFF, 0xD8, 0x01, 0xFF, 0xD9], DateTime.UtcNow),
                new VisualFrame(1, new Box { Left = 0, Top = 0, Right = 800, Bottom = 600 }, 800, 600, 1, 1, [0xFF, 0xD8, 0x02, 0xFF, 0xD9], DateTime.UtcNow)
            ]);

            var lookTool = new Tool("look_stub", "stub", new { type = "object", properties = new { } }, (_, _) => Task.FromResult("ok"));
            scripted
                .Use("look_stub", new { })
                .Use("look_stub", new { })
                .Say("Veo el mapa.");

            var thought = await k.Cortex.Think(
                "system",
                [("user", "mira dos veces")],
                [lookTool],
                deep: false,
                privateOnly: false,
                step: null,
                c: default,
                takeVisual: () => pending.Count > 0 ? pending.Dequeue() : null);

            Assert.Equal("Veo el mapa.", thought.Text);
            Assert.Equal(3, scripted.Saw.Count);

            var firstB64 = Convert.ToBase64String([0xFF, 0xD8, 0x01, 0xFF, 0xD9]);
            var secondB64 = Convert.ToBase64String([0xFF, 0xD8, 0x02, 0xFF, 0xD9]);
            Assert.Contains(firstB64, scripted.Saw[1]);
            // On step 3, the first screenshot MUST be compacted away and replaced by the second screenshot only.
            Assert.DoesNotContain(firstB64, scripted.Saw[2]);
            Assert.Contains("Earlier window screenshot superseded", scripted.Saw[2]);
            Assert.Contains(secondB64, scripted.Saw[2]);

            // Text-only fallback strips image_url cleanly.
            var arr = JsonNode.Parse(scripted.Saw[2])!.AsArray();
            Assert.True(Cortex.StripImages(arr));
            Assert.DoesNotContain("image_url", arr.ToJsonString());

            // Gemini Live WebSocket streams realtimeInput.video image/jpeg.
            using var fakeLive = new FakeGemini();
            k.Secrets.Set("gemini", "test-key");
            using var live = new LiveSession(k.Secrets, k.Settings, k.Usage, "gemini-4-live", new Continuity(), fakeLive.Url);
            await live.Connect("sys", [], default);
            byte[] sampleJpeg = [0xFF, 0xD8, 0x42, 0x99, 0xFF, 0xD9];
            await live.See(sampleJpeg);
            for (int i = 0; i < 100 && !fakeLive.Any(m => m.TryGetProperty("realtimeInput", out var ri) && ri.TryGetProperty("video", out _)); i++)
                await Task.Delay(10);
            Assert.True(fakeLive.Any(m =>
                m.TryGetProperty("realtimeInput", out var ri) &&
                ri.TryGetProperty("video", out var vid) &&
                vid.Str("mimeType") == "image/jpeg" &&
                vid.Str("data") == Convert.ToBase64String(sampleJpeg)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Mouse_action_validates_visual_frame_maps_coordinates_and_records_ledger()
    {
        var dir = Directory.CreateTempSubdirectory("jarvis-mouse-");
        try
        {
            using var k = new Kernel(dir.FullName);
            k.Settings.Set("lang", "es", Origin.Owner);
            var run = new Run { Words = "Arrastra el mapa de Ruhavik hacia el centro" };
            var mouse = Tools.For(k, k.Assistant, run.Words, "es", run, (_, _) => { }, _ => { }).Single(t => t.Name == "mouse_action");

            // 1. Rejects invented coordinates when no VisualFrame exists.
            var withoutFrame = await mouse.Run(Json.Element(new { action = "click", x = 300, y = 200 }), default);
            Assert.Contains("No recent visual screenshot", withoutFrame);
            Assert.Empty(k.Guardian.History());

            // 2. Attach a VisualFrame on a negative-coordinate secondary monitor (-1920, 100)..(0, 1180) scaled to 1456x819.
            run.AttachVisual(new VisualFrame(
                Window: 0,
                DesktopBounds: new Box { Left = -1920, Top = 100, Right = 0, Bottom = 1180 },
                ImageWidth: 1456,
                ImageHeight: 819,
                ScaleX: 1920.0 / 1456.0,
                ScaleY: 1080.0 / 819.0,
                Jpeg: [0xFF, 0xD8, 0xFF, 0xD9],
                CapturedAt: DateTime.UtcNow));

            // 3. Rejects out-of-bounds pixel coordinates without touching Guardian or mouse.
            var outOfBounds = await mouse.Run(Json.Element(new { action = "click", x = 1500, y = 200 }), default);
            Assert.Contains("outside", outOfBounds);
            Assert.Empty(k.Guardian.History());

            // 4. Maps valid normalized 0..1000 drag coordinates to exact desktop pixels and logs in Guardian ledger
            // (HandsService.InputArmed is false in unit tests, so OS cursor stays untouched).
            _ = await mouse.Run(Json.Element(new { action = "drag", x = 500, y = 500, to_x = 750, to_y = 250, thousandths = true }), default);
            var allowed = Assert.Single(k.Guardian.History(), h => h.Capability == "input.act" && h.Phase == "allowed");
            var args = allowed.Detail.GetProperty("args");
            Assert.Equal("drag", args.Str("action"));
            Assert.InRange((int)(args.Num("x") ?? 0), -961, -959);
            Assert.InRange((int)(args.Num("y") ?? 0), 639, 641);
            Assert.InRange((int)(args.Num("toX") ?? 0), -481, -479);
            Assert.InRange((int)(args.Num("toY") ?? 0), 369, 371);

            // 5. Direct HandsService validation guards and read-only live window capture (zero input injection).
            Assert.False((await k.Hands.MouseAction("unknown", default)).Ok);
            Assert.False((await k.Hands.MouseAction("drag", default, end: null)).Ok);
            Assert.Equal(SettledResult.None, await k.Hands.Settle(0));

            if (Desk.Working() is { } liveWin && !HandsService.IsPrivateBrowserWindow(liveWin.App, liveWin.Title))
            {
                var wasArmed = HandsService.InputArmed;
                try
                {
                    HandsService.InputArmed = true;
                    var captured = await k.Hands.CaptureVisual(liveWin.Handle, 1456);
                    if (captured != null)
                    {
                        Assert.True(captured.ImageWidth is > 0 and <= 1456);
                        Assert.True(captured.ImageHeight is > 0 and <= 1456);
                        Assert.True(captured.Jpeg.Length > 200);
                        Assert.Equal(0xFF, captured.Jpeg[0]);
                        Assert.Equal(0xD8, captured.Jpeg[1]);
                        Assert.Same(captured, k.Hands.LastVisualFrame);
                    }
                }
                catch (InvalidOperationException) { /* Elevated foreground window is legitimately refused by Guard */ }
                finally { HandsService.InputArmed = wasArmed; }
            }
        }
        finally { dir.Delete(true); }
    }
}
