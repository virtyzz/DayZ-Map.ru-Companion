using System.Runtime.InteropServices;
using System.Text.Json;

namespace CrosshairMarker;

internal sealed record MapOverlaySettings
{
    public bool Enabled { get; set; }
    public int Opacity { get; set; } = 50;
    public bool CenterOnPlayer { get; set; } = true;
    public bool KeepZoom { get; set; } = true;
    public int CenteringZoom { get; set; } = 8;
    public int Left { get; set; } = 24;
    public int Top { get; set; } = 96;
    public int Width { get; set; } = 480;
    public int Height { get; set; } = 480;

    public void Normalize()
    {
        Opacity = Math.Clamp(Opacity, 10, 100);
        CenteringZoom = Math.Clamp(CenteringZoom, 2, 12);
        Left = Math.Max(0, Left);
        Top = Math.Max(0, Top);
        Width = Math.Max(160, Width);
        Height = Math.Max(160, Height);
    }

    public Rectangle GetBounds(Rectangle area)
    {
        int w = Math.Min(Width, area.Width), h = Math.Min(Height, area.Height);
        return new(area.X + Math.Min(Left, area.Width - w), area.Y + Math.Min(Top, area.Height - h), w, h);
    }
}

internal sealed class MapOverlayForm : Form
{
    public MapOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(20, 24, 27);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80000 | 0x80 | 0x20; // no activate, layered, tool, click-through
            return p;
        }
    }
}

internal sealed partial class EditorForm
{
    private readonly MapOverlayForm mapOverlay = new();
    private readonly System.Windows.Forms.Timer mapTimer = new() { Interval = 200 };
    private JsonElement overviewPlacement;
    private bool inGameMap;
    private bool checkingMap;
    private DateTime retryMapAfter;
    private Task? editorInitialization;
    private HotkeyManager? mapZoomKeys;
    internal event Action<int>? OverlayZoomChanged;

    private void MapOverlayVisibilityChanged(object? sender, EventArgs e)
    {
        mapZoomKeys?.UnregisterAll();
        if (!mapOverlay.Visible || !dayZSettings.MapOverlay.CenterOnPlayer) return;
        mapZoomKeys ??= new HotkeyManager();
        Bind(nameof(HotkeyBindings.MapZoomIn), config.Hotkeys.MapZoomIn, 1);
        Bind(nameof(HotkeyBindings.MapZoomOut), config.Hotkeys.MapZoomOut, -1);

        void Bind(string name, HotkeyBinding binding, int step)
        {
            config.HotkeyRegistrationErrors.Remove(name);
            if (binding.Enabled && binding.TryGetKeys(out var key) &&
                !mapZoomKeys.Register(key, binding.ToModifiers(), () => _ = ChangeOverlayZoomAsync(step)))
                config.HotkeyRegistrationErrors[name] = "Не удалось назначить клавишу зума в игре.";
        }
    }

    private async Task ChangeOverlayZoomAsync(int step)
    {
        if (!inGameMap || !mapOverlay.Visible || !dayZSettings.MapOverlay.CenterOnPlayer ||
            sessionMapView?.CoreWebView2 is not { } core ||
            GameWindowActivity.GetVisibleDayZWindow() is not { } game || GetForegroundWindow() != game.Handle) return;
        try
        {
            var result = await core.ExecuteScriptAsync($"window.DayZCompanionAdjustFollowZoom?.({step})");
            if (IsDisposed || core != sessionMapView?.CoreWebView2 ||
                !int.TryParse(result, out var zoom) || zoom is < 2 or > 12) return;
            dayZSettings.MapOverlay.KeepZoom = false;
            dayZSettings.MapOverlay.CenteringZoom = zoom;
            OverlayZoomChanged?.Invoke(zoom);
            await SendStateAsync();
        }
        catch (Exception ex) { if (!IsDisposed) AppRuntimeLog.Error("Map overlay follow zoom", ex); }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    internal Task InitializeEditorAsync()
    {
        _ = Handle;
        _ = webView.Handle;
        return editorInitialization ??= InitializeWebViewAsync();
    }

    internal static string? GameMapAddress(PerformanceSnapshot snapshot) =>
        SessionMapAddress(string.IsNullOrEmpty(snapshot.Server) ? "cherno" :
            new string(snapshot.MapName.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()));

    private async Task RefreshGameMapAsync()
    {
        if (checkingMap || IsDisposed || !webReady || (!inGameMap && !dayZSettings.MapOverlay.Enabled)) return;
        checkingMap = true;
        try
        {
            var settings = dayZSettings.MapOverlay;
            var game = settings.Enabled ? GameWindowActivity.GetVisibleDayZWindow() : null;
            var address = GameMapAddress(performanceSnapshot);
            if (game == null || GetForegroundWindow() != game.Handle || address == null)
            {
                if (!inGameMap) return;
                inGameMap = false;
                mapOverlay.Hide();
                if (sessionMapView is { } view)
                {
                    view.Visible = false;
                    Controls.Add(view);
                    view.BringToFront();
                    await SetMapModeAsync(false);
                }
                if (!IsDisposed) await PlaceSessionMapAsync(overviewPlacement);
                return;
            }

            if (DateTime.UtcNow < retryMapAfter || sessionMapLoginFailed) return;
            var bounds = settings.GetBounds(game.ClientBounds);
            if (mapOverlay.Bounds != bounds) mapOverlay.Bounds = bounds;
            // Keep WS_EX_LAYERED (and therefore mouse pass-through) even at full opacity.
            var opacity = Math.Min(0.99999, settings.Opacity / 100d);
            if (mapOverlay.Opacity != opacity) mapOverlay.Opacity = opacity;
            if (sessionMapView?.Parent == mapOverlay && sessionMapView.Bounds != mapOverlay.ClientRectangle)
                sessionMapView.Bounds = mapOverlay.ClientRectangle;
            if (!inGameMap || sessionMapAddress != address || sessionMapView == null)
            {
                mapOverlay.Hide();
                inGameMap = true;
                await PlaceSessionMapAsync(default, address);
                if (IsDisposed) return;
                if (sessionMapAddress != address) retryMapAfter = DateTime.UtcNow.AddSeconds(10);
            }
            if (!sessionMapLoaded || sessionMapAddress != address || GetForegroundWindow() != game.Handle ||
                !dayZSettings.MapOverlay.Enabled) return;
            if (!mapOverlay.Visible)
            {
                if (!await SetMapModeAsync(true) || IsDisposed || !sessionMapLoaded ||
                    !dayZSettings.MapOverlay.Enabled || GameMapAddress(performanceSnapshot) != address ||
                    GetForegroundWindow() != game.Handle) return;
                mapOverlay.Show();
            }
            if (!GameWindowActivity.PlaceAboveGame(mapOverlay, game)) mapOverlay.Hide();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            mapOverlay.Hide();
            retryMapAfter = DateTime.UtcNow.AddSeconds(10);
            AppRuntimeLog.Error("Map overlay", ex);
        }
        finally { checkingMap = false; }
    }

    private async Task<bool> SetMapModeAsync(bool overlay)
    {
        if (sessionMapView?.CoreWebView2 is not { } core) return false;
        var settings = dayZSettings.MapOverlay;
        var camera = JsonSerializer.Serialize(new { settings.CenterOnPlayer, settings.KeepZoom, settings.CenteringZoom });
        var result = await core.ExecuteScriptAsync(overlay
            ? $"window.DayZCompanionMapOverlay?.(true, {camera})"
            : "window.DayZCompanionMapOverlay?.(false)");
        return result == "true" && core == sessionMapView?.CoreWebView2;
    }
}
