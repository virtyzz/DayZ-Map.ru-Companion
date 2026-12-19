using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CrosshairMarker;

// Dedicated child keeps the native model warm, isolates native faults and inherits no game handles.
internal sealed class GpsOcrWorker : IDisposable
{
    internal const string Argument = "--gps-ocr-worker";
    private Process? child;
    private DateTime retryAfter;
    private readonly byte[] header = new byte[16];

    public async Task<string?> ReadAsync(byte[] pixels, int width, int height, int channels, int mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (DateTime.UtcNow < retryAfter) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (child is null)
            {
                var executable = System.Reflection.Assembly.GetEntryAssembly() == typeof(GpsOcrWorker).Assembly &&
                    Environment.ProcessPath is { } path && !Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                    ? path : Path.Combine(AppContext.BaseDirectory, "DayZMapCompanion.exe");
                var start = new ProcessStartInfo(executable, Argument)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false),
                    StandardInputEncoding = new UTF8Encoding(false)
                };
                start.Environment["OMP_THREAD_LIMIT"] = "1";
                child = Process.Start(start) ?? throw new IOException("OCR worker failed to start");
                child.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            BitConverter.TryWriteBytes(header.AsSpan(), width);
            BitConverter.TryWriteBytes(header.AsSpan(4), height);
            BitConverter.TryWriteBytes(header.AsSpan(8), channels);
            BitConverter.TryWriteBytes(header.AsSpan(12), mode);
            var input = child.StandardInput.BaseStream;
            await input.WriteAsync(header, timeout.Token);
            await input.WriteAsync(pixels.AsMemory(0, checked(width * height * channels)), timeout.Token);
            await input.FlushAsync(timeout.Token);
            var line = await child.StandardOutput.ReadLineAsync(timeout.Token);
            return line is null ? throw new EndOfStreamException() : Encoding.UTF8.GetString(Convert.FromBase64String(line));
        }
        catch (Exception ex)
        {
            Dispose();
            token.ThrowIfCancellationRequested();
            retryAfter = DateTime.UtcNow.AddSeconds(30);
            AppRuntimeLog.Error("GPS worker unavailable, using bundled CLI", ex);
            return null;
        }
    }

    public void Dispose()
    {
        if (child is null) return;
        using var process = child;
        child = null;
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(300)) process.Kill();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal static int Run()
    {
        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "ocr");
            // Resolve transitive dependencies only in the packaged OCR folder and System32.
            if (LoadLibraryExW(Path.Combine(directory, Library), 0, 0x100 | 0x800) == 0) return 2;
            var api = TessBaseAPICreate();
            if (api == 0) return 3;
            try
            {
                if (TessBaseAPIInit3(api, Path.Combine(directory, "tessdata"), "rus+eng") != 0) return 4;
                using var input = new BinaryReader(Console.OpenStandardInput());
                using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                byte[] buffer = [];
                while (true)
                {
                    int w;
                    try { w = input.ReadInt32(); } catch (EndOfStreamException) { return 0; }
                    var h = input.ReadInt32();
                    var channels = input.ReadInt32();
                    var mode = input.ReadInt32();
                    if (w <= 0 || h <= 0 || channels is not (1 or 3) || mode is not (6 or 13) ||
                        (long)w * h > 32_000_000) return 5;
                    var count = w * h * channels;
                    if (buffer.Length < count) buffer = new byte[count];
                    input.BaseStream.ReadExactly(buffer.AsSpan(0, count));
                    TessBaseAPISetPageSegMode(api, mode);
                    TessBaseAPISetImage(api, buffer, w, h, channels, w * channels);
                    TessBaseAPISetSourceResolution(api, 192);
                    var ptr = TessBaseAPIGetUTF8Text(api);
                    if (ptr == 0) return 6;
                    try { output.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(Marshal.PtrToStringUTF8(ptr) ?? ""))); }
                    finally { TessDeleteText(ptr); TessBaseAPIClear(api); }
                }
            }
            finally { TessBaseAPIDelete(api); }
        }
        catch (Exception) { return 1; }
    }

    private const string Library = "libtesseract-5.dll";
    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport(Library)] private static extern nint TessBaseAPICreate();
    [DllImport(Library)] private static extern int TessBaseAPIInit3(nint api, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string languages);
    [DllImport(Library)] private static extern void TessBaseAPISetPageSegMode(nint api, int mode);
    [DllImport(Library)] private static extern void TessBaseAPISetImage(nint api, byte[] image, int width, int height, int channels, int stride);
    [DllImport(Library)] private static extern void TessBaseAPISetSourceResolution(nint api, int dpi);
    [DllImport(Library)] private static extern nint TessBaseAPIGetUTF8Text(nint api);
    [DllImport(Library)] private static extern void TessDeleteText(nint text);
    [DllImport(Library)] private static extern void TessBaseAPIClear(nint api);
    [DllImport(Library)] private static extern void TessBaseAPIDelete(nint api);
}
