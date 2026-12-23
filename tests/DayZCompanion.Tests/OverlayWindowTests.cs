using System.Diagnostics;
using System.Drawing;
using Edge = CrosshairMarker.LiveLayoutForm.Edge;
using Piece = CrosshairMarker.LiveLayoutForm.Piece;
using System.Runtime.InteropServices;
using CrosshairMarker;

internal static class OverlayWindowTests
{
    public static void OcrCoordinates()
    {
        using var frame = new CapturedWindowImage(new Bitmap(200, 80), new Rectangle(-250, 10, 200, 80), DateTimeOffset.Now);
        using (var graphics = Graphics.FromImage(frame.Image)) graphics.Clear(Color.Lime);
        using var image = OcrScreenshot.PlaceFrame(frame, new Rectangle(-300, -10, 300, 120));
        if (image.Size != new Size(300, 120) || image.GetPixel(49, 20).G != 0 ||
            image.GetPixel(50, 20).G != 255 || image.GetPixel(249, 99).G != 255 || image.GetPixel(250, 99).G != 0)
            throw new Exception("Window capture shifted saved OCR zones");
    }

    public static void OcrUnderMap() => RunOnSta(() =>
    {
        using var game = new System.Windows.Forms.Form { ClientSize = new Size(320, 200), BackColor = Color.Lime, TopMost = true };
        game.Show();
        game.Refresh();
        var state = GameWindowActivity.GetVisibleWindowState(game.Handle) ?? throw new Exception("Missing test window");
        using var sample = new Bitmap(1, 1);
        Color ReadPixel()
        {
            using var graphics = Graphics.FromImage(sample);
            graphics.CopyFromScreen(state.ClientBounds.Left + 120, state.ClientBounds.Top + 80, 0, 0, sample.Size);
            return sample.GetPixel(0, 0);
        }
        PumpUntil(() => ReadPixel() is { G: > 230, R: < 20 });
        using var map = new MapOverlayForm { Bounds = state.ClientBounds, BackColor = Color.Red, TopMost = true, Opacity = 0.99 };
        map.Show();
        map.Refresh();
        PumpUntil(() => ReadPixel() is { R: > 230, G: < 20 });
        using var desktop = OcrScreenshot.CaptureDesktop(state.ClientBounds);
        if (!map.Visible || desktop.GetPixel(120, 80).G < 200) throw new Exception($"Desktop fallback failed: {desktop.GetPixel(120, 80)}, visible={map.Visible}");
        PumpUntil(() => ReadPixel() is { R: > 230, G: < 20 });
        var capture = WindowGraphicsCapture.CaptureAsync(state, null, CancellationToken.None);
        PumpUntil(() => capture.IsCompleted);
        using var frame = capture.GetAwaiter().GetResult();
        using var image = OcrScreenshot.PlaceFrame(frame, state.ClientBounds);
        if (!map.Visible || image.GetPixel(120, 80).G < 200) throw new Exception("Map obscured game pixels");
    }, "OCR capture failed");

    public static void LiveLayout() => RunOnSta(() =>
    {
        var map = new MapOverlaySettings();
        if (!map.CenterOnPlayer || !map.KeepZoom || map.CenteringZoom != 8) throw new Exception("Overlay camera defaults");
        var saved = new DayZCompanionSettings { MapOverlay = new() { KeepZoom = false, CenteringZoom = 15 } };
        var restored = System.Text.Json.JsonSerializer.Deserialize<DayZCompanionSettings>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        restored.Normalize();
        if (restored.MapOverlay.CenteringZoom != 12 || restored.MapOverlay.KeepZoom ||
            restored.PlayerPositionTracking.CenterOnPlayer || !restored.PlayerPositionTracking.KeepZoom)
            throw new Exception("Overlay zoom or overview independence");
        if (map.Enabled || map.Opacity != 50) throw new Exception("Map defaults");
        map.Left = int.MaxValue;
        map.Opacity = 0;
        map.Normalize();
        if (map.Opacity != 10 || map.GetBounds(new Rectangle(-600,30,600,300)) != new Rectangle(-480,30,480,300))
            throw new Exception("Map bounds");
        if (EditorForm.GameMapAddress(new(Server: "fixture", MapName: "Deer Isle")) != "https://dayz-map.ru/deer-isle/" ||
            EditorForm.GameMapAddress(new(Server: "fixture", MapName: "unknown")) != null)
            throw new Exception("Map selection");
        Size size = new(1100, 680);
        Rectangle corner = new(740, 0, 360, 410);
        var resized = LiveLayoutForm.Adjust(Piece.Tasks,corner,Edge.Right|Edge.Bottom,100,60,size,false);
        if (resized != new Rectangle(740,0,360,470)) throw new Exception("Right edge drift");
        foreach (var piece in Enum.GetValues<Piece>())
        foreach (var edge in new[] { Edge.Right,Edge.Left,Edge.Top,Edge.Bottom,Edge.Left|Edge.Top,
            Edge.Right|Edge.Top,Edge.Left|Edge.Bottom,Edge.Right|Edge.Bottom })
        {
            var r = new Rectangle(320,130,320,320);
            var next = LiveLayoutForm.Adjust(piece,r,edge,25,25,size,false);
            if (r==next || (edge.HasFlag(Edge.Left) && next.Right!=r.Right)
                || (edge.HasFlag(Edge.Right) && next.Left!=r.Left)
                || (edge.HasFlag(Edge.Top) && next.Bottom!=r.Bottom)
                || (edge.HasFlag(Edge.Bottom) && next.Top!=r.Top))
                throw new Exception($"Anchor failed {piece} {edge}");
        }
        using var game = new System.Windows.Forms.Form { ClientSize=size };
        game.Show();
        var area=game.RectangleToScreen(game.ClientRectangle);
        // Windows can constrain the game client to the runner's desktop size.
        corner.X = area.Width - corner.Width;
        using var layout = new LiveLayoutForm(area,game.Handle,new AppConfig(),new BattlePassSettings {Left=corner.Left,Top=corner.Top,Width=corner.Width,Height=corner.Height},
            new BattlePassSnapshot(),[],new PerformanceSettings(),new PerformanceSnapshot(),Piece.Tasks);
        bool shown=false;
        layout.Shown += (_,_)=>shown=true;
        layout.Show();
        PumpUntil(()=>shown && layout.Visible && IsTopmost(layout));
        if (layout.Bounds!=area) throw new Exception("Layout does not cover the game client");
        if (Environment.GetEnvironmentVariable("COMPANION_UI_PREVIEW") is { } output)
        {
            Directory.CreateDirectory(output);
            using var image=layout.Snapshot();
            image.Save(Path.Combine(output,"live-layout.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        PostMessage(layout.Handle,0x100,0x25,0);
        PumpUntil(()=>layout.Changed(Piece.Tasks));
        PostMessage(layout.Handle,0x100,0x27,0);
        PumpUntil(()=>!layout.Changed(Piece.Tasks));
        static nint At(int x,int y) => (y<<16)|x;
        var dragEnd = At(corner.Right+60,corner.Bottom+56);
        PostMessage(layout.Handle,0x201,1,At(corner.Right-4,corner.Bottom-4));
        PostMessage(layout.Handle,0x200,1,dragEnd);
        PostMessage(layout.Handle,0x202,0,dragEnd);
        PumpUntil(()=>layout.Changed(Piece.Tasks));
        var tasks=new BattlePassSettings();
        layout.ApplyTo(new AppConfig(),tasks,new PerformanceSettings());
        if (tasks.Left!=corner.Left || tasks.Width!=360 || tasks.Height!=470) throw new Exception("Mouse drag shifted tasks");
        layout.Hide();
    },"Live layout failed");

    public static void WheelSettings()
    {
        var config = new AppConfig { Wheel = new() { Mode = "locked", Key = 0, Labels = ["Вода", " "] } };
        config.Normalize();
        if (config.Wheel.Mode != "mouse" || config.Wheel.Key != 4 || config.Wheel.Labels.Length != 8
            || config.Wheel.Labels[1] != "Опасность") throw new Exception("Invalid wheel defaults");
        var copy = config.Clone();
        copy.Wheel.Profiles["user:cherno"] = "dest";
        copy.Wheel.Labels[0] = "Дом";
        copy.Wheel.Types[1] = "water";
        copy.Wheel.Colors[0] = "#1188FF";
        copy.Wheel.Binding = new HotkeyBinding(System.Windows.Forms.Keys.H) { Control = false, Alt = true };
        copy.AimScale = 140;
        copy.Wheel.Diameter = 512;
        copy.Wheel.Mode = "focus";
        copy.Interface.SidebarCollapsed = false;
        copy.Interface.HideCompletedTasks = true;
        copy.Interface.SortMarkersByDistance = true;
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(System.Text.Json.JsonSerializer.Serialize(copy))!;
        restored.Normalize();
        if (restored.Wheel.Mode != "mouse" || restored.Interface.SidebarCollapsed ||
            !restored.Interface.HideCompletedTasks || !restored.Interface.SortMarkersByDistance ||
            !restored.Clone().Interface.HideCompletedTasks) throw new Exception("Wheel migration or interface preferences");
        if (config.Wheel.Types[1] != "triangle" || restored.Wheel.MarkerAt(1).Id != "water" ||
            restored.Wheel.MarkerAt(0).Id != "water") throw new Exception("Name and type are not independent");
        if (config.Wheel.Colors[0] != null || restored.Wheel.Colors[0] != "#1188FF" || restored.Wheel.Binding.DisplayText != "Alt+H"
            || restored.AimScale != 140 || restored.Wheel.Diameter != 512) throw new Exception("Wheel style and shortcut persistence");
        var legacy = System.Text.Json.JsonSerializer.Deserialize<RadialSettings>("""{"Key":9}""")!;
        legacy.Normalize();
        if (legacy.Binding.DisplayText != "F9") throw new Exception("Legacy key migration");
        if (config.Wheel.Profiles.Count != 0 || restored.Wheel.Profiles["user:cherno"] != "dest") throw new Exception("Profile persistence");
        if (config.Wheel.Labels[0] != "Вода" || restored.Wheel.Labels[0] != "Дом") throw new Exception("Sector persistence");
        if (RadialWheel.Sector(10, -5) != -1 || RadialWheel.Step(-1, -1) != 7 || RadialWheel.Step(7, 1) != 0)
            throw new Exception("Dead zone or wrap");
        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4;
            if (RadialWheel.Sector(100 * Math.Sin(angle), -100 * Math.Cos(angle)) != i) throw new Exception("Sector direction");
            using var image = WheelRenderer.Render(440, new(), i, false);
            if (image.GetPixel(0,0).A != 0 || image.GetPixel(220,220).A == 0) throw new Exception("Wheel alpha");
        }
    }

    // During scripted movement the test still opens a real wheel, but ignores WM_INPUT
    // originating from the desktop mouse while the message loop pumps key releases.
    private sealed class ScriptedMouse(RadialWheel wheel) : System.Windows.Forms.IMessageFilter, IDisposable
    {
        public bool PreFilterMessage(ref System.Windows.Forms.Message message) =>
            message.Msg == 0x00FF && message.HWnd == wheel.Handle;
        public void Dispose() => System.Windows.Forms.Application.RemoveMessageFilter(this);
    }

    public static void WheelPreview() => RunOnSta(() =>
    {
        using var owner = new System.Windows.Forms.Form { Width = 800, Height = 600 };
        var keys = new HashSet<int>();
        using var wheel = new RadialWheel(new(), GetActiveWindow, keys.Contains,
            () => GameWindowActivity.GetVisibleWindowState(owner.Handle));
        var deliveries = 0;
        string? submitted = null;
        wheel.SaveMarker = (settings, index, _) => { deliveries++; submitted = settings.Labels[index]; return Task.FromResult("OK"); };
        owner.Show();
        owner.Activate();
        PumpUntil(() => GetActiveWindow() == owner.Handle);
        foreach (var mode in new[] { "mouse", "scroll", "keys" })
        {
            wheel.Configure(new() { Mode = mode });
            wheel.Preview(owner.Handle);
            System.Windows.Forms.Application.DoEvents();
            if (!IsWindowVisible(wheel.Handle) || GetActiveWindow() != owner.Handle)
                throw new Exception($"Preview focus failed: {mode}, visible={wheel.Visible}, foreground={GetForegroundWindow()}, active={GetActiveWindow()}");
            if (mode == "keys")
            {
                keys.Add((int)System.Windows.Forms.Keys.F4);
                keys.Add((int)System.Windows.Forms.Keys.D2);
                var elapsed = Stopwatch.StartNew();
                PumpUntil(() => elapsed.ElapsedMilliseconds > 120);
                keys.Clear();
                PumpUntil(() => elapsed.ElapsedMilliseconds > 250);
                if (!IsWindowVisible(wheel.Handle)) throw new Exception("Missing confirmation");
            }
            else keys.Add((int)System.Windows.Forms.Keys.Escape);
            PumpUntil(() => !IsWindowVisible(wheel.Handle));
            keys.Clear();
            if (GetActiveWindow() != owner.Handle) throw new Exception("Preview did not close");
            if (deliveries != 0) throw new Exception("Preview must not upload marks");
        }
        using var scripted = new ScriptedMouse(wheel);
        System.Windows.Forms.Application.AddMessageFilter(scripted);
        var settings = new RadialSettings { Mode = "mouse", Enabled = true };
        settings.Labels[2] = "Вода";
        wheel.Configure(settings);
        keys.Add((int)System.Windows.Forms.Keys.F4);
        PumpUntil(() => IsWindowVisible(wheel.Handle));
        wheel.ApplyRelativeMotion(100, 0);
        if (deliveries != 0) throw new Exception("Sent before release");
        keys.Clear();
        PumpUntil(() => deliveries == 1);
        if (submitted != "Вода") throw new Exception($"Wrong configured sector: {submitted}, expected Вода");
        wheel.Configure(settings);
        keys.Add((int)System.Windows.Forms.Keys.F4);
        PumpUntil(() => IsWindowVisible(wheel.Handle));
        wheel.ApplyRelativeMotion(0, -100);
        keys.Add((int)System.Windows.Forms.Keys.Escape);
        PumpUntil(() => !IsWindowVisible(wheel.Handle));
        if (deliveries != 1) throw new Exception("Escape must not send");
        keys.Clear();
        settings.Binding = new HotkeyBinding(System.Windows.Forms.Keys.H) { Control=false, Alt=true };
        wheel.Configure(settings);
        keys.Add(18);
        keys.Add((int)System.Windows.Forms.Keys.H);
        PumpUntil(() => IsWindowVisible(wheel.Handle));
        wheel.ApplyRelativeMotion(100,0);
        keys.Clear();
        PumpUntil(() => deliveries==2);
    }, "Wheel preview");

    public static void PerformanceVisibilityFollowsGame()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var game = new System.Windows.Forms.Form { Bounds = new System.Drawing.Rectangle(120, 120, 700, 450) };
                game.Show();
                var available = false;
                using var overlay = new PerformanceOverlayForm(() => available && game.Visible && game.WindowState != System.Windows.Forms.FormWindowState.Minimized
                    ? new GameWindowState(game.Handle, game.RectangleToScreen(game.ClientRectangle)) : null);
                var settings = new PerformanceSettings { Enabled = true };
                overlay.Apply(settings, new PerformanceSnapshot(Running: true));
                if (overlay.Visible) throw new Exception("Default overlay is visible outside the game");
                available = true;
                PumpUntil(() => overlay.Visible);
                using var other = new System.Windows.Forms.Form { Bounds = new System.Drawing.Rectangle(150, 150, 160, 100) };
                other.Show(); other.Activate();
                var foreground = GetForegroundWindow();
                PumpUntil(() => overlay.Visible && GetWindow(overlay.Handle, 2) == game.Handle);
                var until = Stopwatch.StartNew();
                while (until.ElapsedMilliseconds < 3300)
                {
                    System.Windows.Forms.Application.DoEvents(); Thread.Sleep(15);
                    if (!overlay.Visible || IsTopmost(overlay)) throw new Exception("Background overlay disappeared or became globally topmost");
                }
                if (GetForegroundWindow() != foreground) throw new Exception("Game attachment stole focus");
                if (GetWindow(overlay.Handle, 2) != game.Handle) throw new Exception("Overlay escaped game's Z order");
                game.Location = new System.Drawing.Point(180, 190);
                PumpUntil(() => overlay.Left == game.RectangleToScreen(game.ClientRectangle).Left + settings.Left);
                if (!game.RectangleToScreen(game.ClientRectangle).Contains(overlay.Bounds)) throw new Exception("Overlay extends beyond game client area");
                game.WindowState = System.Windows.Forms.FormWindowState.Minimized;
                PumpUntil(() => !overlay.Visible);
                game.WindowState = System.Windows.Forms.FormWindowState.Normal;
                PumpUntil(() => overlay.Visible);
                // Hidden/closed games hide it without a measurement update.
                available = false;
                PumpUntil(() => !overlay.Visible);
                settings.ShowOnlyInGame = false;
                overlay.Apply(settings, new PerformanceSnapshot(Running: false));
                if (!overlay.Visible) throw new Exception("Unchecked option hides overlay after game exits");
                settings.ShowOnlyInGame = true;
                overlay.Apply(settings, new PerformanceSnapshot(Running: false));
                if (overlay.Visible) throw new Exception("Checkbox change did not hide overlay immediately");
                settings.ShowOnlyInGame = false; settings.ShowOverlay = false;
                overlay.Apply(settings, new PerformanceSnapshot(Running: true));
                if (overlay.Visible) throw new Exception("Master show setting was ignored");
                settings.ShowOverlay = true; settings.Enabled = false;
                overlay.Apply(settings, new PerformanceSnapshot());
                if (overlay.Visible) throw new Exception("Disabled measurements show a normal overlay");
                settings.ShowOnlyInGame = true; settings.EditingEnabled = true;
                overlay.Apply(settings, new PerformanceSnapshot());
                if (!overlay.Visible) throw new Exception("Positioning preview is unavailable outside game");
                settings.EditingEnabled = false;
                overlay.Apply(settings, new PerformanceSnapshot());
                if (overlay.Visible) throw new Exception("Finishing positioning did not restore game-only policy");
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("Performance visibility failed", failure);
    }

    public static void RecoverTopmost()
        => RunOnSta(Run, "Overlay recovery failed");

    public static void CrosshairAndQuestsFollowGame()
        => RunOnSta(TestCrosshairAndQuests, "DayZ-only visibility failed");

    private static void RunOnSta(Action action, string message)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception($"{message}: {failure}", failure);
    }

    private static void Run()
    {
        using var quests = new BattlePassOverlayForm();
        using var performance = new PerformanceOverlayForm();
        quests.Apply(new BattlePassSettings(), new BattlePassSnapshot());
        performance.Apply(new PerformanceSettings { ShowOverlay = true, Enabled = true, ShowOnlyInGame = false }, new PerformanceSnapshot(Running: true));
        var windows = new System.Windows.Forms.Form[] { quests, performance };
        var bounds = windows.Select(window => window.Bounds).ToArray();
        var foreground = GetForegroundWindow();
        foreach (var window in windows)
        {
            if (!SetWindowPos(window.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13))
                throw new Exception("Could not simulate loss of topmost");
            if (IsTopmost(window)) throw new Exception("Window was not demoted");
        }
        PumpUntil(() => windows.All(IsTopmost));
        if (GetForegroundWindow() != foreground) throw new Exception("Recovery changed foreground window");
        for (var i = 0; i < windows.Length; i++)
            if (windows[i].Bounds != bounds[i]) throw new Exception("Recovery changed placement");

        // Editing recreates the native handles; recovery must still target the new ones.
        quests.Apply(new BattlePassSettings { OverlayEditingEnabled = true }, new BattlePassSnapshot());
        performance.Apply(new PerformanceSettings { ShowOverlay = true, Enabled = true, EditingEnabled = true }, new PerformanceSnapshot(Running: true));
        foreach (var window in windows) SetWindowPos(window.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13);
        PumpUntil(() => windows.All(IsTopmost));

        quests.SuspendVisibility();
        performance.Apply(new PerformanceSettings { ShowOverlay = false }, new PerformanceSnapshot());
        var until = Stopwatch.StartNew();
        while (until.ElapsedMilliseconds < 3300)
        {
            System.Windows.Forms.Application.DoEvents();
            if (windows.Any(window => window.Visible)) throw new Exception("Watchdog resurrected a hidden overlay");
            Thread.Sleep(15);
        }
    }

    private static void TestCrosshairAndQuests()
    {
        using var game = new System.Windows.Forms.Form { Bounds = new System.Drawing.Rectangle(120, 120, 700, 450) };
        game.Show();
        var available = false;
        GameWindowState? FindGame() => available ? GameWindowActivity.GetVisibleWindowState(game.Handle) : null;
        using var crosshair = new OverlayForm(FindGame);
        // Windows can deny a background test process global foreground access.
        // In that case use the active window of the isolated STA for the overlay.
        var ownsForeground = GetForegroundWindow() == game.Handle;
        IntPtr ActiveWindow() => ownsForeground ? GetForegroundWindow() : GetActiveWindow();
        using var quests = new BattlePassOverlayForm(FindGame, ActiveWindow);
        var config = new AppConfig { ShowOnlyInGame = true };
        var settings = new BattlePassSettings { ShowOnlyInGame = true };
        crosshair.ApplySettings(config.Clone());
        quests.Apply(settings.Clone(), new BattlePassSnapshot());
        if (crosshair.Visible || quests.Visible) throw new Exception("An overlay was visible without a game window");

        available = true;
        game.Activate();
        PumpUntil(() => crosshair.Visible && quests.Visible);
        using var other = new System.Windows.Forms.Form();
        other.Show(); other.Activate();
        var foreground = ActiveWindow();
        PumpUntil(() => !quests.Visible && crosshair.Visible);
        if (ActiveWindow() != foreground) throw new Exception("Hiding quests stole focus");
        settings.OverlayEditingEnabled = true;
        quests.Apply(settings, new BattlePassSnapshot());
        if (quests.Visible) throw new Exception("Editing exposed quests above another application");
        game.Activate();
        PumpUntil(() => quests.Visible);
        settings.OverlayEditingEnabled = false;
        quests.Apply(settings, new BattlePassSnapshot());
        foreground = game.Handle;
        IntPtr Below(IntPtr window) => GetWindow(window, 2);
        PumpUntil(() => (Below(crosshair.Handle) == quests.Handle && Below(quests.Handle) == game.Handle)
            || (Below(quests.Handle) == crosshair.Handle && Below(crosshair.Handle) == game.Handle));
        var order = Below(quests.Handle);
        game.Location = new System.Drawing.Point(180, 190);
        var client = FindGame()!.ClientBounds;
        PumpUntil(() => crosshair.Left == client.Left + (client.Width - crosshair.Width) / 2
            && quests.Left == client.Left + settings.Left);
        if (Below(quests.Handle) != order || IsTopmost(crosshair) || IsTopmost(quests) || ActiveWindow() != foreground)
            throw new Exception($"Order {order}/{Below(quests.Handle)}, topmost {IsTopmost(crosshair)}/{IsTopmost(quests)}, focus {foreground}/{ActiveWindow()}, quests {quests.Handle}, other {other.Handle}, visible {quests.Visible}");

        quests.SuspendVisibility();
        quests.Apply(settings, new BattlePassSnapshot());
        if (quests.Visible) throw new Exception("Applying settings exposed the overlay during capture");
        quests.ResumeVisibility();
        if (!quests.Visible) throw new Exception("The quest overlay did not resume after capture");

        if (ownsForeground) TestTreasureFocus(game);
        else Console.WriteLine("Treasure focus check requires a foreground test process. Run the crosshair test separately.");
        game.WindowState = System.Windows.Forms.FormWindowState.Minimized;
        PumpUntil(() => !crosshair.Visible && !quests.Visible);
        settings.OverlayEditingEnabled = true;
        quests.Apply(settings, new BattlePassSnapshot());
        if (quests.Visible) throw new Exception("Editing exposed quests above a minimized game");
        settings.OverlayEditingEnabled = false;
        quests.Apply(settings, new BattlePassSnapshot());
        if (quests.Visible) throw new Exception("The quest overlay stayed visible after positioning ended");

        config.ShowOnlyInGame = false;
        settings.ShowOnlyInGame = false;
        crosshair.ApplySettings(config);
        quests.Apply(settings, new BattlePassSnapshot());
        if (!crosshair.Visible || !quests.Visible || !IsTopmost(crosshair) || !IsTopmost(quests))
            throw new Exception("Disabling the option did not restore desktop overlays");

        var snapshot = new BattlePassSnapshot
        {
            UpdatedAt = DateTimeOffset.Now,
            Tasks = [new BattlePassTask { Slot = 1, Title = "Найти комплект инструментов", Current = 3, Target = 10,
                Description = "Осмотрите мастерские и гаражи." }]
        };
        foreach (var width in new[] { 360, 220 })
        {
            settings.Width = width;
            settings.Height = 650;
            settings.FontSize = width == 220 ? 28 : 14;
            quests.Apply(settings, snapshot, [new ManualTask { Title = "Собрать аптечки", Current = 2, Target = 2, IsEditing = false }]);
            using var preview = new System.Drawing.Bitmap(quests.Width, quests.Height);
            quests.DrawToBitmap(preview, quests.ClientRectangle);
            if (!quests.Controls.OfType<System.Windows.Forms.Button>().Any())
                throw new Exception("Manual task controls were not created");
        }
    }

    private static void TestTreasureFocus(System.Windows.Forms.Form game)
    {
        var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
        using var bitmap = new System.Drawing.Bitmap(desktop.Width, desktop.Height);
        using var timer = new System.Windows.Forms.Timer { Interval = 150 };
        var cancel = false;
        var posted = false;
        timer.Tick += (_, _) =>
        {
            var selector = System.Windows.Forms.Application.OpenForms.OfType<ScreenRegionSelector>().FirstOrDefault();
            if (selector is null) return;
            if (posted)
            {
                selector.Close();
                return;
            }
            posted = true;
            timer.Interval = 2500;
            if (cancel) PostMessage(selector.Handle, 0x100, 27, 0); // Escape
            else
            {
                PostMessage(selector.Handle, 0x201, 1, (20 << 16) | 20);
                PostMessage(selector.Handle, 0x202, 0, (90 << 16) | 100);
            }
        };
        foreach (var escape in new[] { false, true })
        {
            game.Activate();
            cancel = escape;
            posted = false;
            timer.Interval = 150;
            timer.Start();
            var region = ScreenRegionSelector.SelectRegion(bitmap);
            timer.Stop();
            if (region.HasValue == escape || GetForegroundWindow() != game.Handle)
                throw new Exception($"Treasure selection failed to restore focus (cancel={escape})");
        }
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr handle, uint message, nint wParam, nint lParam);

    private static bool IsTopmost(System.Windows.Forms.Form window) => (GetWindowLong(window.Handle, -20) & 8) != 0;

    private static void PumpUntil(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.ElapsedMilliseconds > 6000) throw new Exception("Overlay did not recover within 6 seconds");
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
