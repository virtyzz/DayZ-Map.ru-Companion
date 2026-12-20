using CrosshairMarker;
using System.Drawing;
using System.Net;
using System.Text.Json;

internal static class GpsOptimizationTests
{
    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }

    public static async Task MapFeed()
    {
        var bridge = new PlayerPositionMapBridge(() => new TreasureDestinationSession(new string('m', 32),
            DateTimeOffset.MaxValue, [new("cherno", "Chernarus", 15360, 15360)], []));
        bridge.SetTrackingEnabled(true);
        var settings = new PlayerPositionTrackingSettings { MapId = "cherno" };
        var callbacks = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var samples = new List<double?>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postedAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var feed = new SessionMapPositionFeed(bridge, action =>
        {
            callbacks.Enqueue(action);
            if (samples.Count > 0) postedAgain.TrySetResult();
        }, () =>
        {
            samples.Add(bridge.GetLatestPosition()?.X);
            return release.Task;
        });
        void Publish(int x) => bridge.Queue(settings, new PlayerPosition(x, 12, 6100, DateTimeOffset.UtcNow));
        void Dispatch()
        {
            if (!callbacks.TryDequeue(out var callback)) throw new Exception("Missing GPS update");
            callback();
        }
        await Task.Run(() => { for (int i = 1; i <= 100; i++) Publish(i); });
        Check(callbacks.Count == 1, "GPS callbacks accumulated before UI dispatch");
        Dispatch();
        Check(samples.SequenceEqual(new double?[] { 100 }), "Map did not receive latest private sample");
        for (int i = 101; i <= 200; i++) Publish(i);
        Check(callbacks.IsEmpty, "Concurrent dispatch while WebView2 is busy");
        release.SetResult();
        await postedAgain.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Dispatch();
        Check(samples.Count == 2 && samples[1] == 200, "Lost latest measurement during refresh");
        bridge.SetTrackingEnabled(false);
        Dispatch();
        Check(samples.Count == 3 && samples[2] == null, "Disabled tracking left a marker");
        feed.Dispose();
        bridge.SetTrackingEnabled(true);
        Publish(201);
        Check(callbacks.IsEmpty, "Hidden map still receiving updates");
    }

    public static void Buffers()
    {
        using var pool = new CaptureBitmapPool();
        using var frames = new PlayerPositionHudFrames();
        var size = new Size(48, 16);
        var image = pool.Rent(size);
        image.SetPixel(3, 5, Color.White);
        using (var frame = new CapturedWindowImage(image, new(Point.Empty, size), DateTimeOffset.UtcNow) { Pool = pool })
            frames.Observe(frame, TimeSpan.FromSeconds(1), null, takeOwnership: true);
        using var pending = frames.TakePending()!;
        Check(ReferenceEquals(image, pending.Image) && image.GetPixel(3, 5).R == 255, "Ownership transfer lost surface");
        using var other = pool.Rent(size);
        Check(other != image, "OCR image reused during recognition");
        pending.Dispose();
        using var again = pool.Rent(size);
        Check(again == image, "Released CPU buffer not reused");
        var original = new byte[48 * 16];
        var next = new byte[original.Length];
        next[200] = 1;
        Check(!PlayerPositionHudFrames.Changed(next, original, 48), "Isolated pixel triggered OCR");
        next[201] = 1;
        Check(PlayerPositionHudFrames.Changed(next, original, 48), "Stroke ignored");
    }

    public static void Checkpoints()
    {
        int saves = 0;
        var checkpoint = new PositionCheckpoint(new object(), () => saves++);
        checkpoint.Flush();
        for (int i = 0; i < 120; i++) checkpoint.MarkDirty();
        Check(saves == 0, "Synchronous telemetry write");
        checkpoint.Flush();
        checkpoint.Flush();
        Check(saves == 1, "Telemetry not coalesced");
        checkpoint.MarkDirty();
        checkpoint.Dispose();
        Check(saves == 2, "Last position lost");
    }

    public static void Glyphs()
    {
        var mask = new byte[24 * 8];
        for (int y = 0; y < 8; y++)
        {
            mask[y * 24] = mask[y * 24 + 8] = mask[y * 24 + 16] = 1;
            if (y < 3) mask[y * 24 + 9] = 1;
        }
        var keys = GpsDigits.Segment(mask, 24, 8);
        var digits = new GpsDigits();
        var now = DateTimeOffset.UtcNow;
        digits.Learn(keys, "1 2 1", now);
        Check(!digits.TryRead(keys, now, out _), "Unverified template used");
        digits.Learn(keys, "1 2 1", now.AddSeconds(1));
        Check(digits.TryRead(keys, now.AddSeconds(2), out var value) && value == "1 2 1", "Template miss");
        Check(!digits.TryRead(keys, now.AddSeconds(6), out _), "Missing control OCR");
        mask[1] = 1;
        Check(!digits.TryRead(GpsDigits.Segment(mask, 24, 8), now.AddSeconds(2), out _), "Changed glyph reused");
        digits.Learn(keys, "1 3 1", now.AddSeconds(2));
        Check(!digits.TryRead(keys, now.AddSeconds(3), out _), "Conflicting OCR reused");
    }

    public static void Worker()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "ocr", "libtesseract-5.dll")))
        {
            Console.WriteLine("Bundled OCR not staged, skipping native smoke test");
            return;
        }
        using var worker = new GpsOcrWorker();
        using var bitmap = new Bitmap(640, 90);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Arial", 35, FontStyle.Bold))
        {
            graphics.Clear(Color.White);
            graphics.DrawString("8320  120  6896", font, Brushes.Black, 10, 10);
        }
        var pixels = new byte[640 * 90];
        for (int y = 0; y < 90; y++)
            for (int x = 0; x < 640; x++)
                pixels[y * 640 + x] = bitmap.GetPixel(x, y).R;
        for (int i = 0; i < 3; i++)
        {
            var text = worker.ReadAsync(pixels, 640, 90, 1, 6, CancellationToken.None).GetAwaiter().GetResult();
            Check(text is not null && PlayerPositionCaptureService.Parse(text, null).Position is { X: 8320, Y: 120, Z: 6896 },
                $"Native OCR failed on frame {i}: {text}");
        }
        using var service = new PlayerPositionCaptureService();
        service.SetTrackingEnabled(true);
        var measured = DateTimeOffset.UtcNow;
        for (int i = 0; i < 3; i++)
        {
            var hud = new Bitmap(320, 48);
            using (var graphics = Graphics.FromImage(hud))
            using (var font = new Font("Arial", 19, FontStyle.Bold))
            {
                graphics.Clear(Color.Black);
                graphics.DrawString("8320  120  6896", font, Brushes.White, 4, 4);
            }
            var frame = new CapturedWindowImage(hud, new(Point.Empty, hud.Size), measured.AddSeconds(i));
            var reading = service.RecognizeFrameAsync(frame, null, CancellationToken.None).GetAwaiter().GetResult();
            Check(reading.Position is { X: 8320, Y: 120, Z: 6896 } && reading.Position.MeasuredAt == frame.MeasuredAt,
                $"HUD pipeline failed: {reading.RawText}");
        }
    }

    public static async Task NoLocalGps()
    {
        var settings = JsonSerializer.Deserialize<PlayerPositionTrackingSettings>(
            """{"Enabled":true,"LocalPositionStream":true,"IntervalSeconds":0.5}""")!;
        Check(settings.Enabled && settings.IntervalSeconds == 0.5 &&
              !JsonSerializer.Serialize(settings).Contains("LocalPositionStream"), "Legacy setting survived migration");
        using var server = new DayZCompanionServer(new() { AutoPort = true });
        server.Start();
        if (!server.Port.HasValue) throw new TestSkippedException(server.Status);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}/api/v1/"), Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("Origin", "https://dayz-map.ru");
        using var health = await client.GetAsync("health");
        Check(health.IsSuccessStatusCode, "Local API is offline");
        foreach (var route in new[] { "events", "pending", "session", "ack" })
        {
            using var request = new HttpRequestMessage(route is "events" or "pending" ? HttpMethod.Get : HttpMethod.Post,
                $"player-position/{route}");
            if (request.Method == HttpMethod.Post) request.Content = new StringContent("{}");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Check(response.StatusCode == HttpStatusCode.NotFound, $"Unexpected local GPS endpoint: {route}");
        }
    }
}
