using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace CrosshairMarker;

internal sealed class BattlePassTracker
{
    private static readonly Regex ProgressPattern = new(@"(?<!\d)(\d{1,3})\s*/\s*(\d{1,3})(?!\d)", RegexOptions.Compiled);
    private readonly BattlePassStore store;

    public BattlePassTracker(BattlePassStore store) => this.store = store;

    public async Task<BattlePassScanResult> ScanAsync(BattlePassPage page, BattlePassSettings settings, CancellationToken ct = default)
    {
        if (!settings.ContainsPage(page)) return new(false, "Эта страница не настроена для сканирования.", 0);
        var screen = MonitorInfo.ResolveScreen(settings.MonitorDeviceName);
        var zones = GetTaskZones(settings, page);
        using var screenshot = Capture(screen.Bounds);
        if (settings.SaveDebugScreenshot)
        {
            using var debug = (Bitmap)screenshot.Clone();
            DrawDebugZones(debug, zones);
            store.SaveDebugScreenshot(debug);
        }
        var tasks = new List<BattlePassTask>();
        foreach (var taskZones in zones)
        {
            ct.ThrowIfCancellationRequested();
            using var titleImage = CropRelative(screenshot, taskZones.Title);
            using var descriptionImage = CropRelative(screenshot, taskZones.Description);
            using var progressImage = CropRelative(screenshot, taskZones.Progress);
            using var xpImage = CropRelative(screenshot, taskZones.Experience);
            using var statusImage = CropRelative(screenshot, taskZones.Status);
            var title = Clean(await RunOcrAsync(titleImage, 6, ct));
            var description = Clean(await RunOcrAsync(descriptionImage, 6, ct));
            var progress = ProgressPattern.Match(await RunOcrAsync(progressImage, 7, ct));
            var xp = Regex.Match(await RunOcrAsync(xpImage, 7, ct), @"\d+");
            var status = Clean(await RunOcrAsync(statusImage, 7, ct));
            if (!progress.Success && string.IsNullOrWhiteSpace(title)) continue;
            var current = progress.Success ? int.Parse(progress.Groups[1].Value) : 0;
            var target = progress.Success ? int.Parse(progress.Groups[2].Value) : 0;
            tasks.Add(new BattlePassTask { Page = page, Slot = taskZones.Slot, Title = string.IsNullOrWhiteSpace(title) ? "Задание не распознано" : title, Description = description, ExperienceReward = xp.Success ? int.Parse(xp.Value) : null, Current = current, Target = target, Completed = status.Contains("ВЫПОЛ", StringComparison.OrdinalIgnoreCase) || (target > 0 && current >= target), UpdatedAt = DateTimeOffset.Now });
        }

        if (tasks.Count == 0) return new(false, "Задания не найдены. Откройте вкладку Battle Pass и проверьте выбранный монитор.", 0);
        var snapshot = store.LoadSnapshot();
        snapshot.ReplacePage(page, tasks, DateTimeOffset.Now);
        store.SaveSnapshot(snapshot);
        return new(true, $"Считано заданий: {tasks.Count}.", tasks.Count);
    }

    public void CreateZonesPreview(BattlePassSettings settings)
    {
        var screen = MonitorInfo.ResolveScreen(settings.MonitorDeviceName);
        using var screenshot = Capture(screen.Bounds);
        DrawDebugZones(screenshot, GetTaskZones(settings, settings.CapturePage));
        store.SaveDebugScreenshot(screenshot);
    }

    public Bitmap CaptureCalibrationImage(BattlePassSettings settings)
    {
        var screen = MonitorInfo.ResolveScreen(settings.MonitorDeviceName);
        return Capture(screen.Bounds);
    }

    private static List<BattlePassOcrTaskZones> GetTaskZones(BattlePassSettings settings, BattlePassPage page)
    {
        var layout = settings.GetOcrLayout(page);
        if (layout.Tasks is { Count: > 0 } tasks) return tasks;

        layout = layout.Clone();
        layout.Normalize();
        return layout.Tasks!;
    }

    private static void DrawDebugZones(Bitmap image, List<BattlePassOcrTaskZones> tasks)
    {
        using var graphics = Graphics.FromImage(image);
        using var font = new Font(FontFamily.GenericSansSerif, Math.Max(14, image.Width / 90), FontStyle.Bold);
        var imageBounds = new Rectangle(Point.Empty, image.Size);
        foreach (var task in tasks)
        {
            foreach (var (zone, name, color) in task.Fields())
            {
                using var pen = new Pen(color, 3);
                DrawZone(graphics, pen, font, $"{task.Slot + 1}. {name}", zone.ToPixels(imageBounds));
            }
        }
    }

    private static void DrawZone(Graphics graphics, Pen pen, Font font, string label, Rectangle bounds)
    {
        graphics.DrawRectangle(pen, bounds);
        var labelSize = graphics.MeasureString(label, font);
        using var background = new SolidBrush(Color.FromArgb(200, pen.Color));
        graphics.FillRectangle(background, bounds.Left, bounds.Top, labelSize.Width + 10, labelSize.Height + 4);
        graphics.DrawString(label, font, Brushes.Black, bounds.Left + 5, bounds.Top + 2);
    }

    private static Bitmap Capture(Rectangle bounds)
    {
        var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        return image;
    }

    private static Bitmap CropRelative(Bitmap source, BattlePassOcrZone zone)
    {
        var bounds = zone.ToPixels(new Rectangle(Point.Empty, source.Size));
        var result = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(result);
        graphics.DrawImage(source, new Rectangle(Point.Empty, result.Size), bounds, GraphicsUnit.Pixel);
        return result;
    }

    private static async Task<string> RunOcrAsync(Bitmap source, int psm, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), "dayz-bp-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using var prepared = Prepare(source);
            prepared.Save(path, ImageFormat.Png);
            return await TesseractOcr.RunAsync(path, ct, psm) ?? "";
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static Bitmap Prepare(Bitmap source)
    {
        var output = new Bitmap(source.Width * 3, source.Height * 3, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(output);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(Point.Empty, output.Size));
        return output;
    }

    private static string Clean(string value) => string.Join(' ', value.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();

}

internal sealed record BattlePassScanResult(bool Success, string Message, int TaskCount);
