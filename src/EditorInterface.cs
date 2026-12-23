using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed record EditorPreferences
{
    public string Home { get; set; } = "overview";
    public bool SidebarCollapsed { get; set; } = true;
    public bool HideCompletedTasks { get; set; }
    public bool SortMarkersByDistance { get; set; }
    public bool ExitOnClose { get; set; }
    public bool Notifications { get; set; } = true;
    public bool Sounds { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public int Scale { get; set; } = 100;
    public string Accent { get; set; } = "#00e2ed";
    public int KeepDays { get; set; }
    public string TaskCategory { get; set; } = "Daily";
    public Dictionary<string,int> Pages { get; set; } = new();
    public string? LastScan { get; set; }
    public string[] HiddenMetrics { get; set; } = [];
    public string[] Colors { get; set; } = [];

    public void Normalize()
    {
        if (Home is not ("overview" or "player-position" or "dayz" or "wheel" or "treasures" or "crosshair"
            or "image" or "profiles" or "tasks" or "performance" or "account" or "general" or "position-settings"
            or "marker-settings" or "treasure-settings" or "monitor" or "task-settings" or "performance-settings"
            or "hotkeys" or "updates" or "diagnostics")) Home = "overview";
        if (TaskCategory is not ("Daily" or "Weekly" or "Seasonal" or "Manual")) TaskCategory = "Daily";
        if (Accent is not { Length: 7 } || Accent[0] != '#' || !Accent.Skip(1).All(Uri.IsHexDigit)) Accent = "#00e2ed";
        if (KeepDays is not (7 or 30 or 90 or 365)) KeepDays = 0;
        Scale = Math.Clamp(Scale, 85, 120);
        Pages ??= new();
        Colors ??= [];
        HiddenMetrics ??= [];
    }
}

internal sealed partial class EditorForm
{
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    private static int ScreenScale(Rectangle bounds) =>
        GetDpiForMonitor(MonitorFromPoint(bounds.Location, 2), 0, out var dpi, out _) == 0 ? (int)Math.Round(dpi / .96) : 100;

    private static string SettingsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppIdentity.DataDirectoryName);
    private (int Count, long Bytes) folderSize;
    private DateTime folderRefresh;
    private DateTime cleanupAt;
    private string? selectedGps;
    private DateTimeOffset? lastCheck;

    private static string AsPng(Bitmap image)
    {
        using var buffer = new MemoryStream();
        image.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(buffer.ToArray());
    }
    private object InterfaceData()
    {
        var path = config.CurrentProfile.ImageLayer.Path;
        var hasImage = TryGetImageSize(path, out var size);
        var region = dayZSettings.PlayerPositionTracking;
        var bounds = region.RegionRelativeToWindow ? GameWindowActivity.GetVisibleDayZWindow()?.ClientBounds : SystemInformation.VirtualScreen;
        var rect = bounds.HasValue ? region.GetScreenRectangle(bounds.Value) : Rectangle.Empty;
        if (DateTime.UtcNow >= folderRefresh)
        {
            folderRefresh = DateTime.UtcNow.AddSeconds(5);
            try
            {
                var files = new DirectoryInfo(treasureStore.ImagesDirectory).GetFiles("*.png");
                folderSize = (files.Length, files.Sum(f => f.Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                folderSize = default;
            }
        }
        var ocr = Path.Combine(AppContext.BaseDirectory, "ocr");
        return new
        {
            gps = selectedGps ?? TreasurePreviewDataUri(playerPositionCaptureService.GetDiagnostics()?.SourceImagePath ?? ""),
            width = rect.Width, height = rect.Height,
            image = hasImage ? TreasurePreviewDataUri(path!) : null,
            name = Path.GetFileName(path), imageWidth = size.Width, imageHeight = size.Height,
            files = folderSize.Count, bytes = folderSize.Bytes,
            ocr = new[] { "tesseract.exe", "tessdata/eng.traineddata", "tessdata/rus.traineddata" }.All(file => File.Exists(Path.Combine(ocr, file))),
            helper = File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "PresentMon-2.6.0-x64.exe"))
        };
    }

    private bool Confirm(string message) => MessageBox.Show(this, message, AppIdentity.DisplayName, MessageBoxButtons.YesNo,
        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void CleanExpired(List<TreasureCapture> items)
    {
        if (config.Interface.KeepDays is < 1 or > 3650 || DateTime.UtcNow < cleanupAt || treasureSending || treasureCaptureInProgress || treasureCaptureService.Processing) return;
        cleanupAt = DateTime.UtcNow.AddMinutes(30);
        RemoveCaptures(items, items.Where(c => c.SentAt < DateTimeOffset.UtcNow.AddDays(-config.Interface.KeepDays)).ToList(), false);
    }

    private void RemoveCaptures(List<TreasureCapture> items, List<TreasureCapture> selected, bool ask)
    {
        if (selected.Count == 0) return;
        if (treasureSending || treasureCaptureService.Processing || treasureCaptureInProgress)
            throw new InvalidOperationException("Дождитесь завершения обработки захватов.");
        var paths = selected.Where(i => Guid.TryParseExact(i.Id, "N", out _)).Select(i => treasureStore.CreateImagePath(i.Id))
            .Where(File.Exists).Distinct().ToList();
        if (ask && !Confirm($"Удалить захваты ({selected.Count}) и связанные PNG ({paths.Count})?")) return;
        var ids = selected.Select(i => i.Id).ToHashSet();
        items.RemoveAll(i => ids.Contains(i.Id));
        treasureStore.Save(items);
        foreach (var file in paths) File.Delete(file);
        folderRefresh = default;
    }

    private async Task HandleInterfaceAsync(JsonElement root)
    {
        var action = GetString(root, "action");
        var message = "Готово";
        switch (action)
        {
            case "background":
                using (var dialog = new OpenFileDialog { Filter = "Скриншот игры (*.png, *.jpg)|*.png;*.jpg;*.jpeg" })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    var value = TreasurePreviewDataUri(dialog.FileName) ?? throw new InvalidDataException("Не удалось открыть снимок.");
                    await webView.CoreWebView2.ExecuteScriptAsync($"setGameBackground({JsonSerializer.Serialize(value)})");
                }
                return;
            case "liveLayout":
                var piece = GetString(root, "piece") switch
                {
                    "wheel" => LiveLayoutForm.Piece.Wheel,
                    "tasks" => LiveLayoutForm.Piece.Tasks,
                    "map" => LiveLayoutForm.Piece.Map,
                    "fps" => LiveLayoutForm.Piece.Metrics,
                    _ => LiveLayoutForm.Piece.Aim
                };
                BeginInvoke(new Action(() => LiveLayoutRequested?.Invoke(piece)));
                return;
            case "layoutPreview":
            {
                var metrics = dayZSettings.Performance;
                using var fps = PerformanceOverlayRenderer.Render(new Size(metrics.Width, metrics.Height), metrics,
                    performanceSnapshot with { Fps = performanceSnapshot.Fps ?? 124, Ping = performanceSnapshot.Ping ?? 42 });
                using var aim = CrosshairRenderer.RenderBitmap(new Size(160,160), config.CurrentProfile);
                using var wheel = WheelRenderer.Render(440, config.Wheel, -1, false, layout:true);
                var images = new { aim = AsPng(aim), wheel = AsPng(wheel), fps = AsPng(fps) };
                await webView.CoreWebView2.ExecuteScriptAsync($"showLayoutPreview({JsonSerializer.Serialize(images)})");
                return;
            }
            case "thumbnails":
                var pictures = new List<string>();
                foreach (var item in config.Profiles.Take(100))
                {
                    using var picture = CrosshairRenderer.RenderBitmap(new Size(100, 80), item);
                    pictures.Add(AsPng(picture));
                }
                await webView.CoreWebView2.ExecuteScriptAsync($"showThumbnails({JsonSerializer.Serialize(pictures)})");
                return;
            case "performancePreview":
                var style = root.GetProperty("style").Deserialize<PerformanceSettings>(JsonOptions)!;
                style.Normalize();
                var demo = performanceSnapshot with
                {
                    Fps = performanceSnapshot.Fps ?? 124, Ping = performanceSnapshot.Ping ?? 42,
                    FrameTime = performanceSnapshot.FrameTime ?? 8.1, OnePercentLow = performanceSnapshot.OnePercentLow ?? 87,
                    Jitter = performanceSnapshot.Jitter ?? 2,
                    FrameTimeHistory = performanceSnapshot.FrameTimeHistory ?? [8,7,9,8,7,11,8,9,8,13,9,8]
                };
                using (var bitmap = PerformanceOverlayRenderer.Render(new Size(style.Width, style.Height),style,demo))
                    await webView.CoreWebView2.ExecuteScriptAsync($"showOverlay({JsonSerializer.Serialize(AsPng(bitmap))})");
                return;
            case "sound": System.Media.SystemSounds.Asterisk.Play(); return;
            case "center": await UpdateSessionMapPositionAsync(true); return;
            case "diagnose":
                if (account?.User is not null) await account.RefreshAsync(editorLifetime.Token);
                DayZStatusRequested?.Invoke();
                message = "Проверка завершена";
                break;
            case "coordinates":
                var p = dayZSettings.PlayerPositionTracking;
                if (p.LastX == null || p.LastZ == null) return;
                Clipboard.SetText($"X {p.LastX} · Y {p.LastY} · Z {p.LastZ}");
                message = "Координаты скопированы";
                break;
            case "path":
                if (dayZStatus.PrivateMarkersPath is null) throw new InvalidOperationException("Файл не выбран.");
                Clipboard.SetText(dayZStatus.PrivateMarkersPath);
                message = "Путь скопирован";
                break;
            case "api":
                if (dayZStatus.Port == null) return;
                Clipboard.SetText($"http://127.0.0.1:{dayZStatus.Port}");
                message = "Адрес скопирован";
                break;
            case "folder": OpenDayZMarkersFolder(); return;
            case "configFolder": OpenFileLocation(SettingsFolder); return;
            case "site": Process.Start(new ProcessStartInfo("https://dayz-map.ru/") { UseShellExecute = true }); return;
            case "restore":
                EnsureSessionMarkerImportAllowed();
                if (!Confirm("Заменить все метки игры выбранной копией? Текущий файл будет сохранён как резервная копия.")) return;
                new DayZMarkersService(dayZSettings).Restore(GetString(root, "path"), EnsureSessionMarkerImportAllowed);
                message = "Метки восстановлены";
                break;
            case "identify":
                foreach (var (screen,index) in Screen.AllScreens.Select((screen,index) => (screen,index)))
                {
                    var badge = new Form { ShowInTaskbar = false, TopMost = true, FormBorderStyle = FormBorderStyle.None,
                        StartPosition = FormStartPosition.Manual, Location = new Point(screen.Bounds.X + 40, screen.Bounds.Y + 40),
                        Size = new Size(140,110), BackColor = Color.FromArgb(22,33,38) };
                    badge.Controls.Add(new Label { Text = (index+1).ToString(), ForeColor = Color.Turquoise, Font = new Font("Segoe UI", 44),
                        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
                    badge.Show();
                    _ = HideNumberAsync(badge);
                }
                return;
            case "drop":
                var data = root.GetProperty("data").GetBytesFromBase64();
                if (data.Length > 16*1024*1024) throw new InvalidDataException("Изображение больше 16 МБ.");
                using (var stream = new MemoryStream(data))
                using (var image = Image.FromStream(stream,true,true))
                {
                    var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
                    try
                    {
                        image.Save(temp, System.Drawing.Imaging.ImageFormat.Png);
                        var layer = config.CurrentProfile.ImageLayer;
                        layer.Path = assetStore.ImportImage(temp);
                        layer.Enabled = true;
                        SetAnchorToImageCenter(layer);
                        EmitChanged();
                    }
                    finally { File.Delete(temp); }
                }
                message = "Изображение добавлено";
                break;
            case "backup": case "export": case "import": case "exportProfile": case "importProfile":
                if (!Transfer(action, GetString(root,"id"))) return;
                message = action.StartsWith("import") ? "Настройки загружены" : "Файл сохранён";
                break;
            default: return;
        }
        await SendStateAsync();
        await webView.CoreWebView2.ExecuteScriptAsync($"notice({JsonSerializer.Serialize(message)})");
    }

    private static async Task HideNumberAsync(Form badge)
    {
        await Task.Delay(2500);
        badge.Dispose();
    }

    private sealed record SettingsBundle(AppConfig App, DayZCompanionSettings Game, BattlePassSettings Tasks);

    private bool Transfer(string action, string id)
    {
        const string filter = "JSON (*.json)|*.json";
        var profile = action.EndsWith("Profile");
        string Backup()
        {
            var dir = Directory.CreateDirectory(Path.Combine(SettingsFolder, "Backups")).FullName;
            var file = Path.Combine(dir, $"Companion-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new SettingsBundle(config, dayZSettings, battlePassSettings), JsonOptions));
            return file;
        }
        if (action == "backup") { OpenFileLocation(Backup()); return true; }
        if (action.StartsWith("export"))
        {
            using var save = new SaveFileDialog { Filter = filter, FileName = profile ? "Crosshair.json" : "Companion.json" };
            if (save.ShowDialog(this) != DialogResult.OK) return false;
            File.WriteAllText(save.FileName, profile ? JsonSerializer.Serialize(config.Profiles.Single(p=>p.Id==id), JsonOptions)
                : JsonSerializer.Serialize(new SettingsBundle(config, dayZSettings, battlePassSettings), JsonOptions));
            return true;
        }
        using var open = new OpenFileDialog { Filter = filter };
        if (open.ShowDialog(this) != DialogResult.OK) return false;
        using var doc = JsonDocument.Parse(File.ReadAllText(open.FileName));
        var json = doc.RootElement;
        if (profile)
        {
            if (!json.TryGetProperty("ImageLayer", out _)) throw new InvalidDataException("Нужен файл профиля.");
            var next = json.Deserialize<CrosshairProfile>(JsonOptions) ?? throw new InvalidDataException();
            next.Id = Guid.NewGuid().ToString("N");
            var copy = config.Clone();
            copy.Profiles.Add(next);
            copy.Normalize();
            config = copy;
            EmitChanged();
            return true;
        }
        var bundle = json.Deserialize<SettingsBundle>(JsonOptions);
        if (bundle is not { App: not null, Game: not null, Tasks: not null }) throw new InvalidDataException("Нужен файл настроек Companion.");
        bundle.App.Normalize();
        bundle.Game.Normalize();
        bundle.Tasks.Normalize();
        if (!Confirm("Заменить настройки приложения, GPS, оверлеев, заданий и автозапуска из файла? Проверьте источник и параметры видимости позиции. Текущие настройки будут сохранены в Backups.")) return false;
        Backup();
        config = bundle.App;
        EmitChanged();
        ApplyDayZSettingsFromWeb(json.GetProperty("Game"));
        ApplyBattlePassSettingsFromWeb(json.GetProperty("Tasks"));
        return true;
    }
}
