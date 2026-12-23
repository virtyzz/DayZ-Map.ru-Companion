using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed class CrosshairApplicationContext : ApplicationContext
{
    private readonly ConfigStore store;
    private readonly UpdateService updateService;
    private readonly OverlayForm overlay;
    private readonly TrayController tray;
    private readonly HotkeyManager hotkeys;
    private readonly RadialWheel wheel;
    private readonly DayZCompanionSettingsStore dayZSettingsStore;
    private DayZCompanionServer dayZCompanion;
    private DayZCompanionSettings dayZSettings;
    private readonly BattlePassStore battlePassStore;
    private readonly BattlePassTracker battlePassTracker;
    private readonly BattlePassOverlayForm battlePassOverlay;
    private readonly GlobalMouseClickInterceptor battlePassClickInterceptor;
    private BattlePassSettings battlePassSettings;
    private bool battlePassScanInProgress;
    private EditorForm? editor;
    private (IntPtr Handle, uint ProcessId, bool Visible, FormWindowState State)? focusReturn;
    private readonly TreasureCaptureStore treasureStore;
    private readonly TreasureCaptureService treasureCaptureService;
    private readonly TreasureMapBridge treasureMapBridge;
    private readonly PlayerPositionMapBridge playerPositionMapBridge;
    private readonly PlayerPositionCaptureService playerPositionCaptureService;
    private readonly PlayerPositionTrackingController playerPositionTracker;
    private readonly PositionCheckpoint positionCheckpoint;
    private readonly CompanionAccount account;
    private readonly CompanionPositionSync positionSync;
    private readonly PerformanceHelperClient performanceMonitor;
    private readonly PerformanceOverlayForm performanceOverlay;
    private readonly object playerPositionSettingsSync = new();
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60 * 60 * 1000 };
    private bool updateCheckInProgress;
    private bool exitInProgress;
    private CancellationTokenSource? updateCancellation;
    private AppConfig config;

    public CrosshairApplicationContext(bool atSignIn = false)
    {
        store = new ConfigStore();
        updateService = new UpdateService();
        config = store.Load();
        // Never mutate Run while Explorer is processing it or when settings could not be read.
        if (!atSignIn && !store.UsedDefaults) StartupManager.SetEnabled(config.StartWithWindows);
        overlay = new OverlayForm();
        overlay.ApplyProfile(config.CurrentProfile);
        overlay.ApplySettings(config);

        tray = new TrayController(
            onOpenOverview: OpenOverview,
            onOpenTreasures: OpenTreasureCaptures,
            onOpenPlayerPosition: OpenPlayerPosition,
            onOpenTasks: OpenTasks,
            onOpenCrosshair: OpenCrosshair,
            onExit: ExitApplication);

        hotkeys = new HotkeyManager();
        wheel = new RadialWheel(config.Wheel);
        treasureStore = new TreasureCaptureStore();
        treasureCaptureService = new TreasureCaptureService(treasureStore);
        treasureMapBridge = new TreasureMapBridge();
        account = new CompanionAccount();
        playerPositionMapBridge = new PlayerPositionMapBridge(() => account.GetDestinations("companion-local-position", includeOfflineMaps: true));
        playerPositionCaptureService = new PlayerPositionCaptureService();
        battlePassStore = new BattlePassStore();
        battlePassSettings = battlePassStore.LoadSettings();
        battlePassTracker = new BattlePassTracker(battlePassStore);
        battlePassOverlay = new BattlePassOverlayForm();
        battlePassClickInterceptor = new GlobalMouseClickInterceptor(
            battlePassOverlay.TryInterceptActionMouseDown,
            battlePassOverlay.TryInterceptActionMouseUp);
        battlePassOverlay.SettingsChanged += SaveBattlePassSettings;
        battlePassOverlay.SettingsPersistRequested += PersistBattlePassSettings;
        battlePassOverlay.SnapshotChanged += snapshot =>
        {
            battlePassStore.SaveSnapshot(snapshot);
            editor?.ApplyBattlePassState(battlePassSettings, snapshot);
        };
        battlePassOverlay.ManualTasksChanged += tasks =>
        {
            battlePassStore.SaveManualTasks(tasks);
            editor?.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
        };
        battlePassOverlay.ScanRequested += page => ScanBattlePass(page);
        ApplyBattlePassOverlay();
        RegisterConfiguredHotkeys();
        dayZSettingsStore = new DayZCompanionSettingsStore();
        dayZSettings = dayZSettingsStore.Load();
        if (config.StartMinimizedToTray && dayZSettings.PlayerPositionTracking is { Enabled: true, RequestedVisibility: not null })
            tray.NotifyNicknameRequired();
        performanceOverlay = new PerformanceOverlayForm();
        performanceOverlay.PlacementChanged += placement =>
        {
            var settings = dayZSettings.Performance;
            settings.MonitorDeviceName = placement.MonitorDeviceName;
            settings.Left = placement.Left;
            settings.Top = placement.Top;
            settings.Width = placement.Width;
            settings.Height = placement.Height;
            dayZSettingsStore.Save(dayZSettings);
            editor?.ApplyPerformancePlacement(placement);
        };
        performanceMonitor = new PerformanceHelperClient();
        async Task<WheelOverviewTarget?> ReadOverviewAsync(RadialSettings settings, CompanionSession owner)
        {
            var overview = settings.UseOverviewProfile && editor is { IsDisposed: false } current
                ? await current.ReadWheelTargetAsync(owner) : null;
            if (!account.IsCurrent(owner)) throw new DayZCompanionException("Аккаунт изменился • повторите отправку");
            return overview;
        }
        wheel.ResolveDestination = async settings =>
        {
            var owner = account.Session;
            if (owner == null) return new("", "", "Нет аккаунта", null, "Войдите в Companion");
            var overview = await ReadOverviewAsync(settings, owner);
            var destinations = account.GetDestinations(owner.User.Id, includeOfflineMaps: false);
            TreasureMapOption map;
            try { map = PlayerPositionMapResolver.Resolve(destinations, performanceMonitor.Snapshot); }
            catch (DayZCompanionException) { return new(owner.User.Id, "", "Карта не определена", null, "Проверьте сервер DayZ"); }
            return WheelMarkerDelivery.Resolve(settings, destinations, map, overview);
        };
        wheel.SaveMarker = async (settings, index, displayed) =>
        {
            var owner = account.Session ?? throw new DayZCompanionException("Войдите в аккаунт Companion");
            var overview = await ReadOverviewAsync(settings, owner);
            return await WheelMarkerDelivery.SendAsync(settings, index,
                account.GetDestinations(owner.User.Id, includeOfflineMaps: false),
                playerPositionMapBridge.GetLatestPosition(), performanceMonitor.Snapshot,
                batch => account.SendTreasuresAsync(owner, batch, batch.Coordinates, CancellationToken.None), overview, displayed);
        };
        performanceMonitor.EnableRejected += _ =>
        {
            dayZSettings.Performance.Enabled = false;
            dayZSettingsStore.Save(dayZSettings);
            if (editor is { } currentEditor && dayZCompanion is { } server) currentEditor.ApplyDayZState(dayZSettings, server.GetStatus(performanceMonitor.Snapshot.Server));
        };
        performanceMonitor.Changed += snapshot =>
        {
            performanceOverlay.Apply(dayZSettings.Performance, snapshot);
            editor?.ApplyPerformanceState(snapshot);
        };
        ApplyMeasurementSettings();
        playerPositionMapBridge.SetTrackingEnabled(dayZSettings.PlayerPositionTracking.Enabled && !dayZSettings.PlayerPositionTracking.Paused);
        playerPositionMapBridge.UpdateSettings(dayZSettings.PlayerPositionTracking);
        positionCheckpoint = new PositionCheckpoint(playerPositionSettingsSync, () => dayZSettingsStore.Save(dayZSettings));
        playerPositionMapBridge.Delivered += update =>
        {
            lock (playerPositionSettingsSync)
            {
                if (!string.Equals(dayZSettings.PlayerPositionTracking.TrackingId, update.TrackingId, StringComparison.Ordinal)) return;
                dayZSettings.PlayerPositionTracking.LastSentAt = DateTimeOffset.Now;
                dayZSettings.PlayerPositionTracking.LastError = "";
                positionCheckpoint.MarkDirty();
            }
        };
        playerPositionTracker = new PlayerPositionTrackingController(playerPositionCaptureService, playerPositionMapBridge, () =>
        {
            lock (playerPositionSettingsSync) return dayZSettings.PlayerPositionTracking.Clone();
        }, settings =>
        {
            lock (playerPositionSettingsSync)
            {
                var current = dayZSettings.PlayerPositionTracking;
                // Delivery can be acknowledged while OCR is running. Do not let
                // the older OCR snapshot erase that acknowledgement.
                if (current.LastSentAt > settings.LastSentAt) settings.LastSentAt = current.LastSentAt;
                // Keep configuration edited during capture; merge only runtime
                // results and the automatically resolved destination map.
                var configurationChanged = current.MapId != settings.MapId ||
                    (!current.RegionRelativeToWindow && settings.RegionRelativeToWindow);
                current.SelectMap(settings.MapId);
                if (!current.RegionRelativeToWindow && settings.RegionRelativeToWindow) current.CopyRegionFrom(settings);
                current.LastX = settings.LastX;
                current.LastY = settings.LastY;
                current.LastZ = settings.LastZ;
                current.LastSentAt = settings.LastSentAt;
                current.LastError = settings.LastError;
                current.ConsecutiveErrors = settings.ConsecutiveErrors;
                if (configurationChanged)
                {
                    playerPositionMapBridge.UpdateSettings(current);
                    dayZSettingsStore.Save(dayZSettings);
                }
                else positionCheckpoint.MarkDirty();
            }
        }, () => performanceMonitor.Snapshot);
        if (DayZSettingsMigration.ApplyLegacyWindowBounds(config, dayZSettings))
        {
            dayZSettingsStore.Save(dayZSettings);
        }
        positionSync = new CompanionPositionSync(account, playerPositionMapBridge, () => performanceMonitor.Snapshot);
        dayZCompanion = new DayZCompanionServer(dayZSettings);
        dayZCompanion.Start();
        playerPositionTracker.Refresh();
        updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        updateTimer.Start();
        _ = CheckForUpdateAsync();

        if (!config.StartMinimizedToTray)
        {
            OpenEditor(config.Interface.Home);
        }
        else if (dayZSettings.MapOverlay.Enabled) OpenEditor(config.Interface.Home, hidden: true);
    }

    private void ToggleOverlay() => SetOverlayVisibility(!config.OverlayVisible);

    private void SetOverlayVisibility(bool visible)
    {
        config.OverlayVisible = visible;
        overlay.ApplySettings(config);
        store.SaveAtomic(config);
        if (editor is { IsDisposed: false }) editor.ApplyExternalConfig(config);
    }

    private void OpenBattlePassTasks()
    {
        using var form = new BattlePassTasksForm(battlePassStore);
        form.Changed += () =>
        {
            ApplyBattlePassOverlay();
            editor?.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
        };
        form.ShowDialog();
    }

    private void ClearBattlePass()
    {
        if (MessageBox.Show("Удалить все сохранённые задания Battle Pass?", "Battle Pass", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }
        battlePassStore.SaveSnapshot(new BattlePassSnapshot());
        ApplyBattlePassOverlay();
        editor?.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
    }

    private void OpenBattlePassDebugScreenshot()
    {
        var path = battlePassStore.DebugScreenshotPath;
        if (path is null)
        {
            MessageBox.Show("Отладочный снимок ещё не создан. Включите его сохранение и выполните сканирование.", "Battle Pass", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void ToggleBattlePassOverlay()
    {
        battlePassSettings.OverlayVisible = !battlePassSettings.OverlayVisible;
        SaveBattlePassSettings(battlePassSettings);
    }

    private async void ScanBattlePass(BattlePassPage? requestedPage = null, bool hideEditor = false)
    {
        var page = requestedPage ?? battlePassSettings.CapturePage;
        if (battlePassScanInProgress || !battlePassSettings.ContainsPage(page)) return;
        battlePassScanInProgress = true;
        var editorWasVisible = hideEditor && editor is { Visible: true };
        if (editorWasVisible) editor?.Hide();
        try
        {
            await Task.Delay(editorWasVisible ? 350 : 120);
            var result = await battlePassTracker.ScanAsync(page, battlePassSettings);
            ApplyBattlePassOverlay();
            if (!result.Success)
            {
                MessageBox.Show(result.Message, "Battle Pass", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Battle Pass scan failed", ex);
            MessageBox.Show(ex.Message, "Battle Pass", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            battlePassScanInProgress = false;
            if (editorWasVisible && editor is { IsDisposed: false })
            {
                editor.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
                editor.Show();
                editor.Activate();
            }
        }
    }

    private void SaveBattlePassSettings(BattlePassSettings next)
    {
        battlePassSettings = next.Clone();
        battlePassSettings.Normalize();
        battlePassStore.SaveSettings(battlePassSettings);
        ApplyBattlePassOverlay();
        editor?.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
    }

    private void PersistBattlePassSettings(BattlePassSettings next)
    {
        battlePassSettings = next.Clone();
        battlePassSettings.Normalize();
        battlePassStore.SaveSettings(battlePassSettings);
        editor?.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
    }

    private void HandleBattlePassCommand(string command)
    {
        const string scanPrefix = "scanBattlePass:";
        const string calibratePrefix = "calibrateBattlePassZones:";
        if (command.StartsWith(scanPrefix, StringComparison.Ordinal))
        {
            if (BattlePassPage.TryParse(command[scanPrefix.Length..], out var page)) ScanBattlePass(page, hideEditor: true);
            return;
        }
        if (command.StartsWith(calibratePrefix, StringComparison.Ordinal))
        {
            var target = command[calibratePrefix.Length..];
            if (target.Contains(':'))
            {
                if (BattlePassPage.TryParse(target, out var page) && battlePassSettings.ContainsPage(page) &&
                    battlePassSettings.OwnPageLayout(page) is not null)
                    CalibrateBattlePassZones(page: page);
            }
            else if (Enum.TryParse<BattlePassSection>(target, out var section) &&
                Enum.IsDefined(section) && !battlePassSettings.SectionSettings(section).UseShared)
                CalibrateBattlePassZones(section);
            return;
        }
        switch (command)
        {
            case "scanBattlePass": ScanBattlePass(); break;
            case "editBattlePassTasks": OpenBattlePassTasks(); break;
            case "clearBattlePass": ClearBattlePass(); break;
            case "showBattlePassDebug": OpenBattlePassDebugScreenshot(); break;
            case "previewBattlePassZones": PreviewBattlePassZones(); break;
            case "calibrateBattlePassZones": CalibrateBattlePassZones(); break;
        }
    }


    private async void CalibrateBattlePassZones(BattlePassSection? section = null, BattlePassPage? page = null)
    {
        var editorWasVisible = editor is { Visible: true };
        if (editorWasVisible) editor?.Hide();
        try
        {
            await Task.Delay(editorWasVisible ? 350 : 120);
            using var screenshot = await battlePassTracker.CaptureCalibrationImageAsync(battlePassSettings);
            using var form = new BattlePassCalibrationForm((Bitmap)screenshot.Clone(), battlePassSettings, section, page);
            form.Saved += SaveBattlePassSettings;
            form.ShowDialog();
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Battle Pass zones calibration failed", ex);
            MessageBox.Show(ex.Message, "Battle Pass", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (editorWasVisible && editor is { IsDisposed: false })
            {
                editor.Show();
                editor.Activate();
            }
        }
    }

    private async void PreviewBattlePassZones()
    {
        try
        {
            await battlePassTracker.CreateZonesPreviewAsync(battlePassSettings);
            OpenBattlePassDebugScreenshot();
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Battle Pass zones preview failed", ex);
            MessageBox.Show(ex.Message, "Battle Pass", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ApplyBattlePassOverlay() => battlePassOverlay.Apply(battlePassSettings, battlePassStore.LoadSnapshot(), battlePassStore.LoadManualTasks());

    private void OpenOverview() => OpenEditor("overview");

    private void OpenTasks() => OpenEditor("tasks");

    private void OpenCrosshair() => OpenEditor("crosshair");

    private void OpenTreasureCaptures()
    {
        OpenEditor("treasures");
    }

    private void OpenPlayerPosition() => OpenEditor("player-position");

    private void ApplyMeasurementSettings(bool allowElevation = false)
    {
        var effective = dayZSettings.Performance.Clone();
        effective.Enabled |= dayZSettings.MapOverlay.Enabled;
        effective.Enabled |= dayZSettings.PlayerPositionTracking is { Enabled: true, Paused: false };
        performanceMonitor.Apply(effective, allowElevation);
    }

    private async void CaptureTreasure()
    {
        // The frame must be captured while DayZ still owns the foreground.
        // Opening the editor first makes fullscreen DayZ show its pause menu
        // before the screen snapshot can be taken.
        try { await treasureCaptureService.CaptureAndQueueAsync(); }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Treasure capture failed", ex);
            MessageBox.Show(ex.Message, "Клады", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private bool arranging;

    private void EditLiveLayout(LiveLayoutForm.Piece selected)
    {
        if (arranging || editor is not { IsDisposed:false } owner) return;
        var game = GameWindowActivity.GetVisibleDayZWindow();
        var area = game?.ClientBounds ?? Screen.FromControl(owner).Bounds;
        if (area.Width < 820 || area.Height < 400)
        {
            MessageBox.Show(owner, "Увеличьте окно DayZ хотя бы до 820 × 400.", "Оверлеи");
            return;
        }
        arranging = true;
        try
        {
            using var layout = new LiveLayoutForm(area,game?.Handle ?? IntPtr.Zero,config.Clone(),battlePassSettings,
                battlePassStore.LoadSnapshot(),battlePassStore.LoadManualTasks(),dayZSettings.Performance.Clone(),performanceMonitor.Snapshot,selected,dayZSettings.MapOverlay);
            battlePassOverlay.SuspendVisibility();
            try
            {
                overlay.SetLayoutActive(true);
                performanceOverlay.SetLayoutActive(true);
                var paused = config.Wheel.Clone();
                paused.Enabled = false;
                wheel.Configure(paused);
                hotkeys.UnregisterAll();
                owner.Hide();
                if (game != null) SetForegroundWindow(game.Handle);
                if (layout.ShowDialog() != DialogResult.OK) return;
                layout.ApplyTo(config,battlePassSettings,dayZSettings.Performance,dayZSettings.MapOverlay);
                if (layout.Changed(LiveLayoutForm.Piece.Aim) || layout.Changed(LiveLayoutForm.Piece.Wheel))
                {
                    store.SaveAtomic(config);
                    overlay.ApplySettings(config);
                    owner.ApplyExternalConfig(config);
                }
                if (layout.Changed(LiveLayoutForm.Piece.Tasks)) SaveBattlePassSettings(battlePassSettings);
                if (layout.Changed(LiveLayoutForm.Piece.Metrics) || layout.Changed(LiveLayoutForm.Piece.Map))
                {
                    dayZSettingsStore.Save(dayZSettings);
                    owner.ApplyDayZState(dayZSettings,dayZCompanion.GetStatus(performanceMonitor.Snapshot.Server));
                }
            }
            finally
            {
                if (!exitInProgress)
                {
                    if (!owner.IsDisposed) { owner.Show(); owner.Activate(); }
                    battlePassOverlay.ResumeVisibility();
                    overlay.SetLayoutActive(false);
                    performanceOverlay.Apply(dayZSettings.Performance,performanceMonitor.Snapshot);
                    performanceOverlay.SetLayoutActive(false);
                    wheel.Configure(config.Wheel);
                    RegisterConfiguredHotkeys();
                }
            }
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Overlay arrangement failed",ex);
            MessageBox.Show("Не удалось настроить оверлеи. " + ex.Message, "Расположение оверлеев");
        }
        finally { arranging = false; }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);

    private void ToggleCompanionFocus()
    {
        const int restore = 9; // SW_RESTORE preserves maximization after minimizing.
        if (exitInProgress || arranging || battlePassScanInProgress || editor is { IsDisposed: false, Enabled: false }) return;
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return;
        var current = editor is { IsDisposed: false } ? editor : null;
        if (current is { IsHandleCreated: true } && foreground == current.Handle)
        {
            if (focusReturn is not { } target) return;
            GetWindowThreadProcessId(target.Handle, out var owner);
            if (owner != target.ProcessId || !IsWindowVisible(target.Handle))
            {
                focusReturn = null;
                return;
            }
            if (IsIconic(target.Handle)) ShowWindow(target.Handle, restore);
            if (!SetForegroundWindow(target.Handle) && GetForegroundWindow() != target.Handle) return;
            focusReturn = null;
            if (!target.Visible) current.Hide();
            if (current.WindowState != target.State) current.WindowState = target.State;
            return;
        }

        GetWindowThreadProcessId(foreground, out var processId);
        if (processId == 0 || processId == Environment.ProcessId) return;
        focusReturn = (foreground, processId, current?.Visible == true, current?.WindowState ?? FormWindowState.Normal);
        if (current == null) OpenEditor(config.Interface.Home);
        else
        {
            if (!current.Visible) current.Show();
            if (current.WindowState == FormWindowState.Minimized) ShowWindow(current.Handle, restore);
            current.Activate();
        }
    }

    private void OpenEditor(string tab, bool hidden = false)
    {
        if (editor is { IsDisposed: false })
        {
            if (!editor.Visible) editor.Show();
            editor.OpenTab(tab);
            editor.Activate();
            return;
        }

        editor = new EditorForm(config, updateService, dayZSettings, dayZCompanion.GetStatus(performanceMonitor.Snapshot.Server), battlePassSettings, battlePassStore.LoadSnapshot(), treasureStore, treasureCaptureService, treasureMapBridge, playerPositionMapBridge, playerPositionCaptureService, tab, account, positionSync);
        editor.LiveLayoutRequested += EditLiveLayout;
        editor.OverlayZoomChanged += zoom =>
        {
            dayZSettings.MapOverlay.KeepZoom = false;
            dayZSettings.MapOverlay.CenteringZoom = zoom;
            dayZSettingsStore.Save(dayZSettings);
        };
        editor.FormClosed += (_, _) => focusReturn = null;
        editor.WheelPreviewRequested += () => wheel.Preview(editor.Handle);
        editor.OverlayVisibilityChanged += SetOverlayVisibility;
        editor.ConfigChanged += nextConfig =>
        {
            var startupChanged = config.StartWithWindows != nextConfig.StartWithWindows;
            nextConfig.OverlayVisible = config.OverlayVisible;
            config = nextConfig;
            config.Normalize();
            wheel.Configure(config.Wheel);
            if (startupChanged)
            {
                StartupManager.SetEnabled(config.StartWithWindows);
            }
            overlay.ApplyProfile(config.CurrentProfile);
            overlay.ApplySettings(config);
            RegisterConfiguredHotkeys();
            store.SaveAtomic(config);
            editor?.ApplyExternalConfig(config);
        };
        editor.MonitorChanged += deviceName =>
        {
            config.EditorMonitorDeviceName = deviceName;
            store.SaveAtomic(config);
        };
        editor.EditorBoundsChanged += bounds =>
        {
            dayZSettings.EditorWindowBounds = bounds;
            dayZSettingsStore.Save(dayZSettings);
            config.EditorWindowBounds = bounds;
            store.SaveAtomic(config);
        };
        editor.DayZSettingsChanged += nextSettings => ApplyEditorDayZSettings(nextSettings);
        editor.PlayerPositionSettingsChanged += (position, selectionChanged) => ApplyEditorDayZSettings(dayZSettings, position, selectionChanged);

        void ApplyEditorDayZSettings(DayZCompanionSettings nextSettings, PlayerPositionTrackingSettings? position = null,
            bool selectionChanged = false)
        {
            bool requestPerformanceElevation;
            bool restartHttp;
            lock (playerPositionSettingsSync)
            {
                nextSettings.Normalize();
                requestPerformanceElevation = !dayZSettings.Performance.Enabled && nextSettings.Performance.Enabled;
                var runtime = dayZSettings.PlayerPositionTracking.Clone();
                restartHttp = dayZSettings.RequiresHttpRestart(nextSettings);
                dayZSettings.CopyFrom(nextSettings);
                if (position is not null)
                {
                    if (selectionChanged) runtime.SaveMapProfiles(position.MapId, position.ProfileIds ?? []);
                    position.CopyRegionFrom(runtime);
                    position.MapId = runtime.MapId;
                    position.ProfileIds = runtime.ProfileIds;
                    position.ProfileIdsByMap = runtime.ProfileIdsByMap;
                    dayZSettings.PlayerPositionTracking = position;
                }
                else
                {
                    dayZSettings.PlayerPositionTracking.MapId = runtime.MapId;
                    dayZSettings.PlayerPositionTracking.ProfileIds = runtime.ProfileIds;
                    dayZSettings.PlayerPositionTracking.ProfileIdsByMap = runtime.ProfileIdsByMap;
                }
                // The editor changes configuration, not telemetry reported by
                // the OCR worker or map acknowledgement.
                dayZSettings.PlayerPositionTracking.LastX = runtime.LastX;
                dayZSettings.PlayerPositionTracking.LastY = runtime.LastY;
                dayZSettings.PlayerPositionTracking.LastZ = runtime.LastZ;
                dayZSettings.PlayerPositionTracking.LastSentAt = runtime.LastSentAt;
                dayZSettings.PlayerPositionTracking.ConsecutiveErrors = runtime.ConsecutiveErrors;
                dayZSettings.PlayerPositionTracking.LastError = runtime.LastError;
                playerPositionMapBridge.SetTrackingEnabled(dayZSettings.PlayerPositionTracking.Enabled && !dayZSettings.PlayerPositionTracking.Paused);
                playerPositionMapBridge.UpdateSettings(dayZSettings.PlayerPositionTracking);
                dayZSettingsStore.Save(dayZSettings);
            }
            if (restartHttp)
            {
                dayZCompanion.Dispose();
                dayZCompanion = new DayZCompanionServer(dayZSettings);
                dayZCompanion.Start();
            }
            playerPositionTracker.Refresh();
            ApplyMeasurementSettings(requestPerformanceElevation);
            performanceOverlay.Apply(dayZSettings.Performance, performanceMonitor.Snapshot);
            editor?.ApplyDayZState(dayZSettings, dayZCompanion.GetStatus(performanceMonitor.Snapshot.Server));
        }
        editor.DayZStatusRequested += () => editor?.ApplyDayZState(dayZSettings, dayZCompanion.GetStatus(performanceMonitor.Snapshot.Server));
        editor.ApplyPerformanceState(performanceMonitor.Snapshot);
        editor.PlayerPositionRegionRequested += () => editor?.SelectPlayerPositionRegionAsync() ?? Task.CompletedTask;
        editor.BattlePassSettingsChanged += SaveBattlePassSettings;
        editor.BattlePassCommandRequested += HandleBattlePassCommand;
        editor.ManualTaskCommandRequested += (action, task) =>
        {
            var tasks = battlePassStore.LoadManualTasks();
            var existing = tasks.Find(item => item.Id == task.Id);
            if (action == "delete") tasks.RemoveAll(item => item.Id == task.Id);
            else if (existing is null) tasks.Add(task);
            else
            {
                existing.Title = task.Title;
                existing.Current = task.Current;
                existing.Target = task.Target;
            }
            battlePassStore.SaveManualTasks(tasks);
            ApplyBattlePassOverlay();
            editor.ApplyBattlePassState(battlePassSettings, battlePassStore.LoadSnapshot());
        };
        editor.ExitRequested += ExitApplication;
        editor.FormClosing += (_, e) =>
        {
            if (exitInProgress || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            if (config.Interface.ExitOnClose) editor.BeginInvoke(new Action(ExitApplication));
            else editor.Hide();
        };
        editor.UpdateRequested += async () => await InstallUpdateAsync();
        editor.UpdateCancelRequested += () => { if (updateService.Progress.CanCancel) updateCancellation?.Cancel(); };
        if (hidden) _ = editor.InitializeEditorAsync();
        else editor.Show();
    }

    private async Task CheckForUpdateAsync()
    {
        if (!config.Interface.AutoUpdate) return;
        if (updateCheckInProgress) return;
        updateCheckInProgress = true;
        try
        {
            var info = await updateService.GetLatestAsync(forceRefresh: true);
            var now = DateTimeOffset.Now;
            if (!UpdateService.ShouldShowReminder(info, config.LastPromptedUpdateVersion, config.LastUpdatePromptAt, now)) return;

            config.LastPromptedUpdateVersion = info.LatestVersion;
            config.LastUpdatePromptAt = now;
            store.SaveAtomic(config);

            var result = MessageBox.Show(
                $"Доступна новая версия {AppIdentity.DisplayName} {info.LatestVersion}.\n\nТекущая версия: {info.CurrentVersion}\n\nОткрыть обновление в Companion?",
                $"Обновление {AppIdentity.DisplayName}",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (result == DialogResult.Yes) OpenUpdates();
        }
        finally
        {
            updateCheckInProgress = false;
        }
    }

    public void OpenUpdates() => OpenEditor("updates");

    private async Task InstallUpdateAsync()
    {
        if (updateCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        updateCancellation = cancellation;
        try
        {
            updateService.Report(new(true, "Проверка доступной версии…", CanCancel: true));
            var info = await updateService.GetLatestAsync(true, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var directory = AppUpdater.CreateDirectory();
            using var lease = AppUpdater.AcquireDirectory(directory);
            var installer = await updateService.DownloadInstallerAsync(info, directory, cancellation.Token);
            updateService.Report(new(true, "Открытие окна установки…"));
            await AppUpdater.StartHostAsync(installer, info.InstallerSha256!);
            // Leave the WebView callback before disposing its owning window.
            if (editor is { IsDisposed: false }) editor.BeginInvoke(new Action(ExitApplication));
            else ExitApplication();
        }
        catch (OperationCanceledException) { updateService.Report(new(false, "Скачивание обновления отменено.")); }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("In-app update failed", ex);
            updateService.Report(new(false, "Не удалось обновить Companion: " + ex.Message));
        }
        finally
        {
            updateCancellation = null;
            AppUpdater.CleanupCompletedAttempts();
        }
    }

    private void SelectProfile(string profileId)
    {
        if (config.Profiles.All(profile => profile.Id != profileId))
        {
            return;
        }

        config.ActiveProfileId = profileId;
        overlay.ApplyProfile(config.CurrentProfile);
        store.SaveAtomic(config);
    }

    private void RegisterConfiguredHotkeys()
    {
        hotkeys.UnregisterAll();
        config.HotkeyRegistrationErrors.Clear();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        RegisterHotkey(nameof(HotkeyBindings.ToggleOverlay), config.Hotkeys.ToggleOverlay, ToggleOverlay, signatures);
        RegisterHotkey(nameof(HotkeyBindings.NextProfile), config.Hotkeys.NextProfile, () => SelectAdjacentProfile(1), signatures);
        RegisterHotkey(nameof(HotkeyBindings.PreviousProfile), config.Hotkeys.PreviousProfile, () => SelectAdjacentProfile(-1), signatures);
        RegisterHotkey(nameof(HotkeyBindings.OpacityUp), config.Hotkeys.OpacityUp, () => AdjustOpacity(15), signatures);
        RegisterHotkey(nameof(HotkeyBindings.OpacityDown), config.Hotkeys.OpacityDown, () => AdjustOpacity(-15), signatures);
        RegisterHotkey(nameof(HotkeyBindings.SizeUp), config.Hotkeys.SizeUp, () => AdjustSize(1), signatures);
        RegisterHotkey(nameof(HotkeyBindings.SizeDown), config.Hotkeys.SizeDown, () => AdjustSize(-1), signatures);
        RegisterHotkey(nameof(HotkeyBindings.ToggleMapOverlay), config.Hotkeys.ToggleMapOverlay, () =>
        {
            dayZSettings.MapOverlay.Enabled = !dayZSettings.MapOverlay.Enabled;
            dayZSettingsStore.Save(dayZSettings);
            ApplyMeasurementSettings();
            if (editor is null or { IsDisposed: true }) OpenEditor(config.Interface.Home, hidden: true);
            else editor.ApplyDayZState(dayZSettings, dayZCompanion.GetStatus(performanceMonitor.Snapshot.Server));
        }, signatures);
        RegisterHotkey(nameof(HotkeyBindings.ToggleBattlePassOverlay), config.Hotkeys.ToggleBattlePassOverlay, ToggleBattlePassOverlay, signatures);
        RegisterHotkey(nameof(HotkeyBindings.ScanBattlePass), config.Hotkeys.ScanBattlePass, () => ScanBattlePass(), signatures);
        RegisterHotkey(nameof(HotkeyBindings.ToggleBattlePassDescriptions), config.Hotkeys.ToggleBattlePassDescriptions, ToggleBattlePassDescriptions, signatures);
        RegisterHotkey(nameof(HotkeyBindings.CaptureTreasure), config.Hotkeys.CaptureTreasure, CaptureTreasure, signatures);
        RegisterHotkey(nameof(HotkeyBindings.ToggleCompanionFocus), config.Hotkeys.ToggleCompanionFocus, ToggleCompanionFocus, signatures);
    }

    private void ToggleBattlePassDescriptions()
    {
        battlePassSettings.ShowTaskDescriptions = !battlePassSettings.ShowTaskDescriptions;
        SaveBattlePassSettings(battlePassSettings);
    }

    private void RegisterHotkey(string name, HotkeyBinding binding, Action action, ISet<string> signatures)
    {
        if (!binding.Enabled || !binding.TryGetKeys(out var key))
        {
            return;
        }

        if (!signatures.Add(binding.Signature))
        {
            config.HotkeyRegistrationErrors[name] = "Занята другой горячей клавишей Companion.";
            return;
        }
        var registered = name == nameof(HotkeyBindings.ToggleMapOverlay)
            ? hotkeys.ObserveKeyboard(key, binding.ToModifiers(), action)
            : hotkeys.Register(key, binding.ToModifiers(), action);
        if (!registered)
        {
            config.HotkeyRegistrationErrors[name] = "Недоступна: занята Windows или другим приложением.";
        }
    }

    private void SelectAdjacentProfile(int direction)
    {
        if (config.Profiles.Count <= 1)
        {
            return;
        }

        var currentIndex = config.Profiles.FindIndex(profile => profile.Id == config.ActiveProfileId);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextIndex = (currentIndex + direction + config.Profiles.Count) % config.Profiles.Count;
        SelectProfile(config.Profiles[nextIndex].Id);
    }

    private void AdjustOpacity(int delta)
    {
        MutateCurrentProfile(profile =>
        {
            var alpha = Math.Clamp(profile.Color.A + delta, 0, 255);
            profile.Color = profile.Color with { A = alpha };
        });
    }

    private void AdjustSize(int direction)
    {
        MutateCurrentProfile(profile =>
        {
            profile.Length = Math.Clamp(profile.Length + direction * 2, 1, 80);
            profile.Gap = Math.Clamp(profile.Gap + direction, 0, 50);
            profile.DotSize = Math.Clamp(profile.DotSize + direction, 1, 30);
        });
    }

    private void MutateCurrentProfile(Action<CrosshairProfile> mutation)
    {
        var profile = config.Profiles.FirstOrDefault(profile => profile.Id == config.ActiveProfileId);
        if (profile is null)
        {
            return;
        }

        mutation(profile);
        overlay.ApplyProfile(profile);
        store.SaveAtomic(config);

        if (editor is { IsDisposed: false })
        {
            editor.ApplyExternalConfig(config);
        }
    }

    private void ExitApplication()
    {
        if (exitInProgress)
        {
            return;
        }

        exitInProgress = true;
        updateCancellation?.Cancel();
        AppRuntimeLog.Info("Application shutdown requested.");
        try
        {
            ShutdownStep("player position tracker", () => playerPositionTracker.Dispose());
            ShutdownStep("Companion account synchronization", () => positionSync.Dispose());
            ShutdownStep("position checkpoint", positionCheckpoint.Dispose);
            ShutdownStep("player position capture", () => playerPositionCaptureService.Dispose());
            ShutdownStep("performance monitor", () => performanceMonitor.Dispose());
            ShutdownStep("performance overlay", () => performanceOverlay.Dispose());
            ShutdownStep("update timer", () => { updateTimer.Stop(); updateTimer.Dispose(); });
            ShutdownStep("application settings", () => store.SaveAtomic(config));
            ShutdownStep("Battle Pass settings", () => battlePassStore.SaveSettings(battlePassSettings));
            ShutdownStep("DayZ Companion HTTP service", () => dayZCompanion.Dispose());
            ShutdownStep("Battle Pass mouse interceptor", () => battlePassClickInterceptor.Dispose());
            ShutdownStep("hotkeys", () => hotkeys.Dispose());
            ShutdownStep("radial wheel", wheel.Dispose);
            ShutdownStep("tray icon", () => tray.Dispose());
            ShutdownStep("crosshair overlay", () => overlay.Close());
            ShutdownStep("Battle Pass overlay", () => battlePassOverlay.Close());
            ShutdownStep("editor window", () => editor?.Close());
        }
        finally
        {
            AppRuntimeLog.Info("Application shutdown completed; stopping UI message loop.");
            ExitThread();
        }
    }

    private static void ShutdownStep(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error($"Could not shut down {name}", ex);
        }
    }
}
