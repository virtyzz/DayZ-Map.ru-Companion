using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CrosshairMarker;

internal sealed class PlayerPositionCaptureService : IDisposable
{
    private readonly WindowGraphicsCapture.PersistentCapture capture = new();
    private volatile bool tracking;
    public void ReleaseSession()
    {
        capture.Stop();
        if (!ocrGate.Wait(0)) return;
        try { worker.Dispose(); digits.Reset(); }
        finally { ocrGate.Release(); }
    }
    public void SetTrackingEnabled(bool enabled)
    {
        tracking = enabled;
        if (!enabled) ReleaseSession();
    }

    private readonly SemaphoreSlim ocrGate = new(1, 1);
    private readonly GpsOcrWorker worker = new();
    private readonly GpsDigits digits = new();
    private byte[] testMask = [], pixels = [], row = [];
    private volatile bool disposed;

    public void Dispose()
    {
        capture.Dispose();
        disposed = true;
        if (!ocrGate.Wait(0)) return;
        try { worker.Dispose(); }
        finally { ocrGate.Release(); }
    }
    private static readonly Regex StrictPosition = new(@"^\s*(?:x\s*[:=]?\s*)?(?<x>\d{1,6})\s+\s*(?:y\s*[:=]?\s*)?(?<y>-?\d{1,6})\s+\s*(?:z\s*[:=]?\s*)?(?<z>\d{1,6})\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly object diagnosticsSync = new();
    private readonly string diagnosticsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DayZMarkerCompanion", "player-position-diagnostics");
    private PlayerPositionDiagnostics? diagnostics;
    private DateTimeOffset lastDiagnosticsSavedAt;

    public string DiagnosticsDirectory => diagnosticsDirectory;
    public PlayerPositionDiagnostics? GetDiagnostics() { lock (diagnosticsSync) return diagnostics; }

    public async Task<PlayerPositionOcrResult> TestAsync(PlayerPositionTrackingSettings settings, TreasureMapOption? map)
    {
        if (!settings.HasRegion) return new("", null, "Не настроена область координат.");
        var (_, frame) = await CaptureCoordinatesAsync(settings, CancellationToken.None);
        return await RecognizeFrameAsync(frame, map, CancellationToken.None, saveDiagnostics: true);
    }

    public async Task<CapturedWindowImage> CaptureSelectionImageAsync(CancellationToken token = default)
    {
        var window = GameWindowActivity.GetVisibleDayZWindow() ?? throw new DayZCompanionException("Изображение игры недоступно. Повторите попытку после возвращения в DayZ.");
        var borderless = await WindowGraphicsCapture.GetBorderlessAccessAsync();
        return await capture.CaptureAsync(window, null, token, tracking, borderless);
    }

    public async Task<(GameWindowState Window, CapturedWindowImage Frame)> CaptureCoordinatesAsync(PlayerPositionTrackingSettings settings, CancellationToken token)
    {
        if (!settings.HasRegion) throw new DayZCompanionException("Не настроена область координат.");
        var window = GameWindowActivity.GetVisibleDayZWindow() ?? throw new DayZCompanionException("Изображение игры недоступно. Повторите попытку после возвращения в DayZ.");
        settings.AttachRegionToWindow(window.ClientBounds, SystemInformation.VirtualScreen);
        var region = settings.GetScreenRectangle(new Rectangle(Point.Empty, window.ClientBounds.Size));
        var borderless = await WindowGraphicsCapture.GetBorderlessAccessAsync();
        return (window, await capture.CaptureAsync(window, region, token, tracking, borderless));
    }

    // Owns the frame for the duration of OCR. The capture loop can keep sampling.
    public async Task<PlayerPositionOcrResult> RecognizeFrameAsync(CapturedWindowImage frame, TreasureMapOption? map, CancellationToken token, bool saveDiagnostics = false, bool confirm = false, byte[]? submittedMask = null)
    {
        using (frame)
        {
            await ocrGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (submittedMask is null) ReadHudMask(frame.Image, ref testMask, ref row);
                var result = await RecognizeAsync(frame, map, token, saveDiagnostics, confirm, submittedMask ?? testMask).ConfigureAwait(false);
                return result.Position is null ? result : result with { Position = result.Position with { MeasuredAt = frame.MeasuredAt } };
            }
            finally
            {
                if (disposed || !tracking) { worker.Dispose(); digits.Reset(); }
                ocrGate.Release();
            }
        }
    }

    private async Task<PlayerPositionOcrResult> RecognizeAsync(CapturedWindowImage frame, TreasureMapOption? map,
        CancellationToken token, bool diagnostic, bool confirm, byte[] mask)
    {
        var image = frame.Image;
        var glyphs = GpsDigits.Segment(mask, image.Width, image.Height);
        if (!diagnostic && !confirm && digits.TryRead(glyphs, frame.MeasuredAt, out var text))
        {
            var cached = Parse(text, map);
            if (cached.Position is not null) return cached;
        }

        var width = checked(image.Width * 4);
        var height = checked(image.Height * 4);
        if (pixels.Length < checked(width * height)) pixels = new byte[width * height];
        for (int y = 0; y < height / 4; y++)
        {
            int start = y * 4 * width;
            for (int x = 0; x < width / 4; x++)
                pixels.AsSpan(start + x * 4, 4).Fill(mask[y * (width / 4) + x] == 0 ? (byte)0 : (byte)255);
            for (int n = 1; n < 4; n++)
                Buffer.BlockCopy(pixels, start, pixels, start + n * width, width);
        }

        using var prepared = new LazyBitmap(() => ContrastBitmap(pixels, width, height));
        var raw = await ReadAsync(pixels, width, height, 1, 6, prepared, token);
        var result = Parse(raw, map);
        if (result.Position is not null && !diagnostic)
            digits.Learn(glyphs, result.RawText, frame.MeasuredAt);
        if (result.Position is null)
        {
            var rawLine = await ReadAsync(pixels, width, height, 1, 13, prepared, token);
            result = Parse(rawLine, map);
            if (result.Position is null)
            {
                using var fallback = new LazyBitmap(() => PrepareFallback(image));
                var rgb = fallback.Value;
                var length = checked(rgb.Width * rgb.Height * 3);
                var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    var data = rgb.LockBits(new Rectangle(Point.Empty, rgb.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        for (int y = 0; y < rgb.Height; y++)
                            Marshal.Copy(data.Scan0 + y * data.Stride, buffer, y * rgb.Width * 3, rgb.Width * 3);
                    }
                    finally { rgb.UnlockBits(data); }
                    for (int i = 0; i < length; i += 3)
                        (buffer[i], buffer[i+2]) = (buffer[i+2], buffer[i]);
                    var fallbackRaw = await ReadAsync(buffer, rgb.Width, rgb.Height, 3, 6, fallback, token);
                    result = Parse(fallbackRaw, map);
                    if (result.Position is null)
                        result = new($"contrast: {raw.Trim()} | raw line: {rawLine.Trim()} | fallback: {fallbackRaw.Trim()}", null, result.Message);
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
            }
        }
        if (diagnostic || result.Position is null) SaveDiagnosticsIfNeeded(frame, prepared.Value, result, diagnostic);
        return result;
    }

    private sealed class LazyBitmap(Func<Bitmap> create) : IDisposable
    {
        private Bitmap? value;
        public Bitmap Value => value ??= create();
        public void Dispose() => value?.Dispose();
    }

    private async Task<string> ReadAsync(byte[] data, int width, int height, int channels, int mode,
        LazyBitmap source, CancellationToken token)
    {
        var text = await worker.ReadAsync(data, width, height, channels, mode, token);
        if (text is not null) return text;
        var path = Path.Combine(Path.GetTempPath(), $"dayz-position-{Guid.NewGuid():N}.png");
        try
        {
            source.Value.Save(path, ImageFormat.Png);
            return await TesseractOcr.RunAsync(path, token, mode, background: true) ?? "";
        }
        finally { File.Delete(path); }
    }

    internal static PlayerPositionOcrResult Parse(string rawText, TreasureMapOption? map)
    {
        var text = string.Join(' ', rawText.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        // Tesseract can read the HUD border as brackets or trailing punctuation.
        text = text.TrimStart(' ', '\t', '[').TrimEnd(' ', '\t', '.', ',', ';', ':', ']', '_');
        var match = StrictPosition.Match(text);
        if (!match.Success) return new PlayerPositionOcrResult(text, null, "Ожидались ровно три целых числа X Y Z.");
        var x = int.Parse(match.Groups["x"].Value); var y = int.Parse(match.Groups["y"].Value); var z = int.Parse(match.Groups["z"].Value);
        if (map is not null && map.Width > 0 && map.Height > 0 && (x < 0 || x > map.Width || z < 0 || z > map.Height))
            return new PlayerPositionOcrResult(text, null, $"Координаты вне карты: X 0–{map.Width}, Z 0–{map.Height}.");
        return new PlayerPositionOcrResult(text, new PlayerPosition(x, y, z, DateTimeOffset.UtcNow), "Координаты распознаны.");
    }

    private static Bitmap PrepareFallback(Bitmap source)
    {
        var output = new Bitmap(source.Width * 3, source.Height * 3, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(output);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(Point.Empty, output.Size));
        return output;
    }

    internal static void ReadHudMask(Bitmap image, ref byte[] mask, ref byte[] row)
    {
        int width = image.Width, height = image.Height;
        if (mask.Length != checked(width * height)) mask = new byte[width * height];
        if (row.Length != width * 4) row = new byte[width * 4];
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    mask[y * width + x] = IsHudPixel(row[offset + 2], row[offset + 1], row[offset]) ? (byte)1 : (byte)0;
                }
            }
        }
        finally { image.UnlockBits(data); }
    }

    private static bool IsHudPixel(int red, int green, int blue)
    {
        var maximum = Math.Max(red, Math.Max(green, blue));
        var minimum = Math.Min(red, Math.Min(green, blue));
        return red * 299 + green * 587 + blue * 114 >= 165_000 && maximum - minimum <= 95;
    }

    private static Bitmap ContrastBitmap(byte[] pixels, int width, int height)
    {
        var output = new Bitmap(width, height, PixelFormat.Format8bppIndexed);
        var palette = output.Palette;
        for (int i = 0; i < 256; i++) palette.Entries[i] = Color.FromArgb(i, i, i);
        output.Palette = palette;
        var data = output.LockBits(new Rectangle(Point.Empty, output.Size), ImageLockMode.WriteOnly, output.PixelFormat);
        try { Marshal.Copy(pixels, 0, data.Scan0, width * height); }
        finally { output.UnlockBits(data); }
        return output;
    }

    private void SaveDiagnosticsIfNeeded(CapturedWindowImage frame, Bitmap prepared, PlayerPositionOcrResult result, bool forced)
    {
        var now = DateTimeOffset.Now;
        lock (diagnosticsSync)
        {
            if (!forced && result.Position is not null) return;
            if (!forced && now - lastDiagnosticsSavedAt < TimeSpan.FromSeconds(10)) return;
            Directory.CreateDirectory(diagnosticsDirectory);
            var sourcePath = Path.Combine(diagnosticsDirectory, "last-source.png");
            var processedPath = Path.Combine(diagnosticsDirectory, "last-processed.png");
            frame.Image.Save(sourcePath, ImageFormat.Png);
            prepared.Save(processedPath, ImageFormat.Png);
            diagnostics = new PlayerPositionDiagnostics(frame.MeasuredAt, result.RawText, result.Message, result.Position is not null, sourcePath, processedPath);
            File.WriteAllText(Path.Combine(diagnosticsDirectory, "last-result.json"), JsonSerializer.Serialize(diagnostics, new JsonSerializerOptions { WriteIndented = true }));
            lastDiagnosticsSavedAt = now;
        }
    }
}
