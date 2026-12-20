using System.Drawing;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace CrosshairMarker;

internal sealed class TreasureCaptureService
{
    private static readonly Regex LabeledCoordinates = new(@"[xх]\s*[:=]?\s*(?<x>\d{3,6})\D{0,48}?[zз]\s*[:=]?\s*(?<z>\d{3,6})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Number = new(@"(?<!\d)(\d{3,6})(?!\d)", RegexOptions.Compiled);
    private readonly TreasureCaptureStore store;

    public TreasureCaptureService(TreasureCaptureStore store) => this.store = store;

    public event Action? QueueChanged;
    public bool Processing { get; private set; }
    public int Queued { get; private set; }

    public async Task CaptureAndQueueAsync()
    {
        var capture = await CaptureImageAsync();
        if (capture is null) return;
        var captures = store.Load();
        captures.Insert(0, capture);
        store.Save(captures);
        ResumeQueue();
    }

    public void ResumeQueue()
    {
        if (Processing)
        {
            Queued = store.Load().Count(item => item.Status == TreasureRecognitionStatus.Queued);
            QueueChanged?.Invoke();
            return;
        }
        _ = ProcessQueueAsync();
    }

    private async Task ProcessQueueAsync()
    {
        Processing = true;
        try
        {
            while (true)
            {
                var captures = store.Load();
                var pending = captures.Where(item => item.Status is TreasureRecognitionStatus.Queued or TreasureRecognitionStatus.Recognizing).ToList();
                if (pending.Count == 0) break;
                Queued = pending.Count - 1;
                var capture = pending[^1];
                capture.Status = TreasureRecognitionStatus.Recognizing;
                store.Save(captures);
                QueueChanged?.Invoke();
                try
                {
                    await Task.Run(() => RecognizeCaptureAsync(capture));
                }
                catch (Exception ex)
                {
                    AppRuntimeLog.Error("Treasure OCR failed", ex);
                    capture.Status = TreasureRecognitionStatus.Ambiguous;
                    capture.RawText = "OCR error: " + ex.Message;
                }

                // Preserve captures, edits and deletions made while OCR was running.
                var latest = store.Load();
                var index = latest.FindIndex(item => item.Id == capture.Id && item.Status == TreasureRecognitionStatus.Recognizing);
                if (index < 0) continue;
                latest[index] = capture;
                store.Save(latest);
            }
        }
        catch (Exception ex) { AppRuntimeLog.Error("Treasure queue failed", ex); }
        finally
        {
            Processing = false;
            Queued = 0;
            QueueChanged?.Invoke();
        }
    }

    public async Task<TreasureCapture?> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var capture = await CaptureImageAsync(cancellationToken);
        if (capture is null) return null;
        await RecognizeCaptureAsync(capture, cancellationToken);
        return capture;
    }

    private bool selecting;

    private async Task<TreasureCapture?> CaptureImageAsync(CancellationToken token = default)
    {
        if (selecting) return null;
        selecting = true;
        try
        {
            var screenBounds = SystemInformation.VirtualScreen;
            using var screen = await OcrScreenshot.CaptureAsync(screenBounds, token);
            var region = ScreenRegionSelector.SelectRegion(screen);
            return region.HasValue ? SaveSelection(screen, screenBounds, region.Value) : null;
        }
        finally { selecting = false; }
    }

    private TreasureCapture? SaveSelection(Bitmap screen, Rectangle screenBounds, Rectangle region)
    {
        var capture = new TreasureCapture { Status = TreasureRecognitionStatus.Queued };
        var imagePath = store.CreateImagePath(capture.Id);
        try
        {
            var selection = Rectangle.Intersect(screenBounds, region);
            if (selection.Width == 0 || selection.Height == 0) return null;
            var source = new Rectangle(selection.Left - screenBounds.Left, selection.Top - screenBounds.Top, selection.Width, selection.Height);
            using var image = screen.Clone(source, PixelFormat.Format32bppArgb);
            image.Save(imagePath, ImageFormat.Png);
            capture.ImagePath = imagePath;
            return capture;
        }
        catch
        {
            if (File.Exists(imagePath)) File.Delete(imagePath);
            throw;
        }
    }

    public async Task RecognizeCaptureAsync(TreasureCapture capture, CancellationToken cancellationToken = default)
    {
        using var source = new Bitmap(capture.ImagePath);
        var ocr = await RecognizeAsync(source, cancellationToken);
        capture.RawText = ocr.RawText;
        capture.X = ocr.X;
        capture.Z = ocr.Z;
        capture.Status = ocr.Status;
    }

    private static async Task<TreasureOcrResult> RecognizeAsync(Bitmap image, CancellationToken cancellationToken)
    {
        var temporary = Path.Combine(Path.GetTempPath(), "dayz-treasure-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using (var prepared = Prepare(image)) prepared.Save(temporary, ImageFormat.Png);
            var raw = await TesseractOcr.RunAsync(temporary, cancellationToken);
            return raw is null
                ? new TreasureOcrResult("", null, null, TreasureRecognitionStatus.Ambiguous, "Tesseract не смог распознать выбранную область.")
                : Parse(raw);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static TreasureOcrResult Parse(string rawText)
    {
        var text = string.Join(' ', rawText.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var labeled = LabeledCoordinates.Match(text);
        if (labeled.Success)
        {
            return new TreasureOcrResult(text, int.Parse(labeled.Groups["x"].Value), int.Parse(labeled.Groups["z"].Value), TreasureRecognitionStatus.Recognized, "Координаты распознаны.");
        }

        var values = Number.Matches(text).Select(item => int.Parse(item.Value)).ToList();
        if (values.Count == 2)
        {
            return new TreasureOcrResult(text, values[0], values[1], TreasureRecognitionStatus.Recognized, "Найдена пара чисел.");
        }
        return new TreasureOcrResult(text, null, null, TreasureRecognitionStatus.Ambiguous, "Координаты не распознаны однозначно.");
    }

    private static Bitmap Prepare(Bitmap source)
    {
        var output = new Bitmap(source.Width * 3, source.Height * 3, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(output);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(Point.Empty, output.Size));
        return output;
    }

}
