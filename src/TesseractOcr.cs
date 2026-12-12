using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace CrosshairMarker;

internal static class TesseractOcr
{
    private static readonly string RuntimeDirectory = Path.Combine(AppContext.BaseDirectory, "ocr");
    private static readonly string ExecutablePath = Path.Combine(RuntimeDirectory, "tesseract.exe");
    private static readonly string LanguageDirectory = Path.Combine(RuntimeDirectory, "tessdata");
    private const string UnavailableMessage = "Встроенный OCR недоступен. Переустановите Companion.";

    public static async Task<string?> RunAsync(string imagePath, CancellationToken cancellationToken, int segmentation = 6)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(ExecutablePath)
        {
            WorkingDirectory = RuntimeDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            imagePath, "stdout", "--tessdata-dir", LanguageDirectory, "-l", "rus+eng", "--psm",
            segmentation.ToString(CultureInfo.InvariantCulture), "--dpi", "192"
        })
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new DayZCompanionException(UnavailableMessage);
        }
        catch (Win32Exception ex)
        {
            AppRuntimeLog.Error("Bundled OCR could not start", ex);
            throw new DayZCompanionException(UnavailableMessage);
        }

        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(output, error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        if (process.ExitCode == 0) return await output;
        if (!File.Exists(Path.Combine(LanguageDirectory, "rus.traineddata")) ||
            !File.Exists(Path.Combine(LanguageDirectory, "eng.traineddata")) || process.ExitCode < 0)
            throw new DayZCompanionException(UnavailableMessage);
        return null;
    }
}
