using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CrosshairMarker;

internal static class OcrScreenshot
{
    // Called on the UI thread. Keep the monitor/virtual desktop coordinate system
    // used by saved OCR zones and by the multi-monitor region selector.
    public static async Task<Bitmap> CaptureAsync(Rectangle bounds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var game = GameWindowActivity.GetVisibleDayZWindow();
        if (game is null || !bounds.IntersectsWith(game.ClientBounds))
            return CaptureDesktop(bounds);

        try
        {
            using var frame = await WindowGraphicsCapture.CaptureAsync(game, null, token);
            return PlaceFrame(frame, bounds);
        }
        catch (Exception ex) when (ex is DayZCompanionException or COMException or UnauthorizedAccessException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            if (GameWindowActivity.GetVisibleWindowState(game.Handle) != game) throw;
            AppRuntimeLog.Error("Window capture unavailable, using desktop without companion overlays", ex);
            return CaptureDesktop(bounds);
        }
    }

    internal static Bitmap PlaceFrame(CapturedWindowImage frame, Rectangle bounds)
    {
        var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.Black);
            var target = frame.ClientBounds;
            target.Offset(-bounds.Left, -bounds.Top);
            graphics.DrawImage(frame.Image, target, 0, 0, frame.Image.Width, frame.Image.Height, GraphicsUnit.Pixel);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    internal static Bitmap CaptureDesktop(Rectangle bounds)
    {
        var overlays = Application.OpenForms.Cast<Form>()
            .Where(window => window is MapOverlayForm or OverlayForm or BattlePassOverlayForm
                or PerformanceOverlayForm or RadialWheel or LiveLayoutForm or PlayerPositionSelectionHintForm)
            .Where(window => window.Visible && bounds.IntersectsWith(window.Bounds)).ToArray();
        try
        {
            foreach (var window in overlays) window.Hide();
            if (overlays.Length > 0) DwmFlush();
            var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            try
            {
                using var graphics = Graphics.FromImage(image);
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                return image;
            }
            catch { image.Dispose(); throw; }
        }
        finally
        {
            foreach (var window in overlays)
                if (!window.IsDisposed) window.Show();
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
