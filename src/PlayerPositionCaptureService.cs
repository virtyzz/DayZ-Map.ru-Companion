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
    public void ReleaseSession() => capture.Stop();
    public void SetTrackingEnabled(bool enabled) { tracking = enabled; if (!enabled) capture.Stop(); }
    public void Dispose() => capture.Dispose();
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
    public async Task<PlayerPositionOcrResult> RecognizeFrameAsync(CapturedWindowImage frame, TreasureMapOption? map, CancellationToken token, bool saveDiagnostics = false)
    {
        using (frame)
        {
            token.ThrowIfCancellationRequested();
            var result = await RecognizeAsync(frame, map, token, saveDiagnostics);
            return result.Position is null ? result : result with { Position = result.Position with { MeasuredAt = frame.MeasuredAt } };
        }
    }

    private async Task<PlayerPositionOcrResult> RecognizeAsync(CapturedWindowImage frame, TreasureMapOption? map, CancellationToken cancellationToken, bool saveDiagnostics)
    {
        var image = frame.Image;
        var temporary = Path.Combine(Path.GetTempPath(), "dayz-position-" + Guid.NewGuid().ToString("N") + ".png");
        var fallbackTemporary = Path.Combine(Path.GetTempPath(), "dayz-position-fallback-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using var prepared = PrepareHighContrast(image);
            prepared.Save(temporary, ImageFormat.Png);
            var raw = await TesseractOcr.RunAsync(temporary, cancellationToken, background: true) ?? "";
            var result = Parse(raw, map);
            if (result.Position is not null)
            {
                SaveDiagnosticsIfNeeded(frame, prepared, result, saveDiagnostics);
                return result;
            }

            // The HUD is a single line. Raw-line segmentation can recover digits
            // that block segmentation misreads, such as a 7 reported as '/'.
            var rawLine = await TesseractOcr.RunAsync(temporary, cancellationToken, segmentation: 13, background: true) ?? "";
            result = Parse(rawLine, map);
            if (result.Position is null)
            {
                using var fallback = PrepareFallback(image);
                fallback.Save(fallbackTemporary, ImageFormat.Png);
                var fallbackRaw = await TesseractOcr.RunAsync(fallbackTemporary, cancellationToken, background: true) ?? "";
                var fallbackResult = Parse(fallbackRaw, map);
                result = fallbackResult.Position is not null
                    ? fallbackResult
                    : new PlayerPositionOcrResult($"contrast: {raw.Trim()} | raw line: {rawLine.Trim()} | fallback: {fallbackRaw.Trim()}", null, fallbackResult.Message);
            }
            SaveDiagnosticsIfNeeded(frame, prepared, result, saveDiagnostics);
            return result;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (File.Exists(fallbackTemporary)) File.Delete(fallbackTemporary);
        }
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

    internal static byte[] ReadHudMask(Bitmap image)
    {
        var mask = new byte[image.Width * image.Height];
        var row = new byte[image.Width * 4];
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < image.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (var x = 0; x < image.Width; x++)
                {
                    var offset = x * 4;
                    mask[y * image.Width + x] = IsHudPixel(row[offset + 2], row[offset + 1], row[offset]) ? (byte)1 : (byte)0;
                }
            }
        }
        finally { image.UnlockBits(data); }
        return mask;
    }

    private static bool IsHudPixel(int red, int green, int blue)
    {
        var maximum = Math.Max(red, Math.Max(green, blue));
        var minimum = Math.Min(red, Math.Min(green, blue));
        return red * 299 + green * 587 + blue * 114 >= 165_000 && maximum - minimum <= 95;
    }

    private static Bitmap PrepareHighContrast(Bitmap source)
    {
        const int scale = 4;
        var output = new Bitmap(source.Width * scale, source.Height * scale, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(output);
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(source, new Rectangle(Point.Empty, output.Size));
        for (var y = 0; y < output.Height; y++)
        for (var x = 0; x < output.Width; x++)
        {
            var pixel = output.GetPixel(x, y);
            // DayZ HUD coordinates are near-white and nearly neutral. This
            // removes terrain, roads and coloured map details before OCR.
            output.SetPixel(x, y, IsHudPixel(pixel.R, pixel.G, pixel.B) ? Color.White : Color.Black);
        }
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
