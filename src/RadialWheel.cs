using System.Runtime.InteropServices;

namespace CrosshairMarker;

internal sealed class RadialSettings
{
    public bool Enabled { get; set; }
    public int Key { get; set; } = 4;
    private HotkeyBinding? binding;
    public HotkeyBinding Binding
    {
        get => binding ??= new HotkeyBinding((Keys)((int)Keys.F1 + Key - 1)) { Control = false, Alt = false };
        set => binding = value;
    }
    public string?[] Colors { get; set; } = new string?[8];
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public int Diameter { get; set; }
    public string Mode { get; set; } = "mouse";
    public bool UseOverviewProfile { get; set; }
    public Dictionary<string, string> Profiles { get; set; } = new();
    public string[] Labels { get; set; } = Defaults();
    public string[] Types { get; set; } = [];
    public static string[] Defaults() => ["Авто", "Опасность", "Клад", "Сбор", "Метка", "Смерть", "Тайник", "База"];

    // Older configurations stored only the label. Resolve it once on load.
    internal static MapMarkerType LegacyMarker(string label)
    {
        var type = label switch
        {
            "Опасность" => "triangle", "Клад" => "star", "Сбор" => "flag", "Метка" => "default",
            "Смерть" => "skull", "Тайник" => "camp", "База" => "home", _ => null
        };
        return MapMarkerType.All.FirstOrDefault(m => type == null ? m.Name == label : m.Id == type)
            ?? MapMarkerType.All.Single(m => m.Id == "default");
    }

    public MapMarkerType MarkerAt(int index) =>
        MapMarkerType.All.FirstOrDefault(m => m.Id == Types?.ElementAtOrDefault(index)) ?? LegacyMarker(Labels[index]);

    public void Normalize()
    {
        Profiles ??= new();
        if (Key is < 1 or > 12) Key = 4;
        if (Mode is not ("mouse" or "scroll" or "keys" or "focus")) Mode = "mouse";
        if (!Binding.TryGetKeys(out var key) || key is Keys.Escape or Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin || (int)key is < 1 or > 254)
            Binding.Enabled = false;
        Diameter = Diameter == 0 ? 0 : Math.Clamp(Diameter, 260, 1000);
        OffsetX = Math.Clamp(OffsetX, -16000, 16000);
        OffsetY = Math.Clamp(OffsetY, -16000, 16000);
        var colors = new string?[8];
        for (int i = 0; i < Math.Min(8, Colors?.Length ?? 0); i++)
            if (Colors![i] is { Length: 7 } color && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit)) colors[i] = color;
        Colors = colors;
        var labels = Defaults();
        for (int i = 0; i < Math.Min(8, Labels?.Length ?? 0); i++)
            if (Labels![i]?.Trim() is { Length: > 0 and <= 300 } name) labels[i] = name;
        Labels = labels;
        Types = Enumerable.Range(0, labels.Length).Select(i => MarkerAt(i).Id).ToArray();
    }

    public RadialSettings Clone() => new() { Enabled = Enabled, Key = Key, Binding = Binding.Clone(), Colors = [.. Colors], Diameter = Diameter, OffsetX = OffsetX, OffsetY = OffsetY, Mode = Mode, Labels = [.. Labels], Types = [.. Types], UseOverviewProfile = UseOverviewProfile, Profiles = new(Profiles) };
}

internal sealed class RadialWheel : Form
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
    private readonly Func<IntPtr> foreground;
    private readonly Func<GameWindowState?> gameWindow;
    private readonly Func<int, bool> downKey;
    private RadialSettings settings;
    private IntPtr target;
    private bool held, capturing, waiting, notice;
    private bool previewOnly;
    private string message = "";
    private long selectionId;
    private Task<WheelDestination>? destination;
    public Func<RadialSettings, Task<WheelDestination>>? ResolveDestination { get; set; }
    public Func<RadialSettings, int, WheelDestination?, Task<string>>? SaveMarker { get; set; }
    private long deadline;
    private int selected = -1, scroll;
    private double dx, dy;
    private Point oldCursor;
    private int Trigger => settings.Binding.TryGetKeys(out var key) ? (int)key : 0;
    private bool ModifiersMatch() => Down(17) == settings.Binding.Control && Down(18) == settings.Binding.Alt
        && Down(16) == settings.Binding.Shift && (Down(91) || Down(92)) == settings.Binding.Win;
    // WinForms queries CreateParams before the derived constructor runs.
    private bool FocusMode => settings?.Mode == "focus";
    protected override bool ShowWithoutActivation => !FocusMode;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            // Layered tool window. Only cursor mode takes focus and hit tests.
            p.ExStyle |= 0x80000 | 0x80;
            if (!FocusMode) p.ExStyle |= 0x08000000 | 0x20;
            return p;
        }
    }

    public RadialWheel(RadialSettings initial, Func<IntPtr>? activeWindow = null, Func<int, bool>? keyState = null,
        Func<GameWindowState?>? gameWindow = null)
    {
        foreground = activeWindow ?? GetForegroundWindow;
        this.gameWindow = gameWindow ?? GameWindowActivity.GetVisibleDayZWindow;
        downKey = keyState ?? (key => GetAsyncKeyState(key) < 0);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        settings = initial.Clone();
        timer.Tick += (_, _) => TickWheel();
        Configure(initial);
    }

    public void Configure(RadialSettings next)
    {
        Finish(false);
        var recreate = FocusMode != (next.Mode == "focus");
        settings = next.Clone();
        if (recreate && IsHandleCreated) RecreateHandle();
        held = Down(Trigger);
        timer.Enabled = settings.Enabled;
    }

    public void Preview(IntPtr editor)
    {
        if (settings.Binding.Enabled && foreground() == editor) Open(editor, true);
    }

    private bool Down(int key) => downKey(key);
    private void TickWheel()
    {
        var down = settings.Binding.Enabled && Down(Trigger);
        var pressed = down && !held;
        held = down;
        if (notice && pressed && settings.Enabled) Finish(false);
        if (target == IntPtr.Zero)
        {
            if (pressed && ModifiersMatch()
                && gameWindow() is { } game && game.Handle == foreground())
                Open(game.Handle, false);
            return;
        }
        if (foreground() != (FocusMode && !notice ? Handle : target)
            || Down(27) || (Down(18) && !settings.Binding.Alt) || Environment.TickCount64 >= deadline
            || !IsWindowVisible(target) || IsIconic(target))
        {
            Finish(false);
            return;
        }
        if (notice) return;
        if (down && ModifiersMatch()) waiting = false;
        if (FocusMode)
        {
            var point = Cursor.Position;
            SelectSector(Sector(point.X - Left - Width / 2, point.Y - Top - Height / 2, Width * .22));
        }
        else if (settings.Mode == "keys")
        {
            for (int i = 0; i < 8; i++)
                if ((Trigger != 49+i && Down(49 + i)) || (Trigger != 97+i && Down(97 + i))) SelectSector(i);
            if ((Trigger != 48 && Down(48)) || (Trigger != 96 && Down(96))) SelectSector(-1);
        }
        if (!down && !waiting) Finish(true);
    }

    private void Open(IntPtr ownerWindow, bool preview)
    {
        if (target != IntPtr.Zero || GameWindowActivity.GetVisibleWindowState(ownerWindow) is not { } window) return;
        var bounds = window.ClientBounds;
        var size = Math.Min(540, Math.Min(Math.Min(bounds.Width, bounds.Height), Math.Max(380, bounds.Height * 2 / 5)));
        if (!preview && settings.Diameter > 0) size = Math.Min(settings.Diameter, Math.Min(bounds.Width, bounds.Height));
        if (size < 200) return;
        target = ownerWindow;
        previewOnly = preview;
        selectionId++;
        deadline = Environment.TickCount64 + (preview ? 15000 : 30000);
        waiting = preview;
        notice = false;
        selected = -1;
        scroll = 0;
        dx = dy = 0;
        Bounds = new Rectangle(
            bounds.Left + Math.Clamp((bounds.Width-size)/2 + (preview ? 0 : settings.OffsetX), 0, bounds.Width-size),
            bounds.Top + Math.Clamp((bounds.Height-size)/2 + (preview ? 0 : settings.OffsetY), 0, bounds.Height-size), size, size);
        oldCursor = Cursor.Position;
        timer.Start();
        try
        {
            destination = ResolveDestination?.Invoke(settings);
            Draw();
            // Form.TopMost can activate the window during handle creation.
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13); // no move, size or activation
            Show();
            if (destination is { IsCompletedSuccessfully: false } pending)
                _ = RefreshDestinationAsync(selectionId, pending);
            if (FocusMode)
            {
                Activate();
                if (foreground() != Handle) { Finish(false); return; }
                if (GetForegroundWindow() == Handle) Cursor.Position = new Point(Left + Width/2, Top + Height/2);
            }
            else if (settings.Mode is "mouse" or "scroll")
            {
                capturing = RegisterMouse(0x100, Handle);
                if (!capturing)
                {
                    AppRuntimeLog.Error("Wheel: Raw Input registration failed.");
                    Finish(false);
                }
            }
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Wheel could not open", ex);
            Finish(false);
        }
    }

    private async Task RefreshDestinationAsync(long id, Task<WheelDestination> pending)
    {
        try { await pending; }
        catch (Exception ex) { AppRuntimeLog.Error("Wheel destination lookup failed", ex); }
        if (!IsDisposed && id == selectionId && target != IntPtr.Zero && !notice) Draw();
    }

    private void Finish(bool confirm)
    {
        if (target == IntPtr.Zero) return;
        if (capturing) RegisterMouse(1, IntPtr.Zero);
        capturing = false;
        if (FocusMode && !notice && foreground() == Handle)
        {
            if (GetForegroundWindow() == Handle)
            {
                Cursor.Position = oldCursor;
                SetForegroundWindow(target);
            }
            else SetActiveWindow(target);
        }
        if (confirm && selected >= 0 && !notice)
        {
            notice = true;
            message = previewOnly ? "Предпросмотр • без отправки" : "Отправляю на DayZ-Map.ru…";
            deadline = Environment.TickCount64 + (previewOnly ? 1250 : 12000);
            Draw();
            if (!previewOnly) _ = DeliverAsync(selectionId, selected);
            return;
        }
        target = IntPtr.Zero;
        Hide();
        timer.Enabled = settings.Enabled;
    }

    private async Task DeliverAsync(long id, int index)
    {
        string result;
        try
        {
            var displayed = destination == null ? null : await destination;
            if (IsDisposed || id != selectionId || !notice || target == IntPtr.Zero) return;
            result = SaveMarker == null ? "Отправка недоступна" : await SaveMarker(settings, index, displayed);
        }
        catch (DayZCompanionException ex) { result = ex.Message; }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Wheel marker delivery failed", ex);
            result = "Не удалось подтвердить запись";
        }
        if (IsDisposed || target == IntPtr.Zero || !notice || id != selectionId) return;
        message = result;
        deadline = Environment.TickCount64 + 3200;
        Draw();
    }

    private void SelectSector(int index)
    {
        if (index == selected) return;
        selected = index;
        Draw();
    }

    private void Draw()
    {
        var displayed = destination == null ? null : destination.IsCompletedSuccessfully ? destination.Result
            : new WheelDestination("", "", "Карта и профиль", null, destination.IsCompleted ? "Недоступны" : "Загрузка…");
        using var bitmap = WheelRenderer.Render(Width, settings, selected, notice, message, previewOnly, destination: displayed);
        LayeredWindowBitmap.Apply(this, bitmap);
    }

    internal static int Sector(double x, double y, double radius = 24)
        => x*x + y*y < radius*radius ? -1 : (int)Math.Floor(Math.Atan2(x, -y) * 4 / Math.PI + 8.5) % 8;

    internal static int Step(int current, int direction)
        => ((current < 0 ? (direction > 0 ? -1 : 0) : current) + direction + 8) % 8;

    private void ReadMouse(IntPtr data)
    {
        uint size = (uint)Marshal.SizeOf<RawMouse>();
        var header = (uint)(8 + 2 * IntPtr.Size);
        if (GetRawInputData(data, 0x10000003, out var mouse, ref size, header) != header + 24 || mouse.Type != 0) return;
        if (settings.Mode == "scroll" && (mouse.Buttons & 0x400) != 0)
        {
            scroll -= (short)(mouse.Buttons >> 16);
            while (Math.Abs(scroll) >= 120)
            {
                var direction = Math.Sign(scroll);
                scroll -= direction * 120;
                SelectSector(Step(selected, direction));
            }
        }
        if ((mouse.Flags & 1) == 0) ApplyRelativeMotion(mouse.X, mouse.Y);
    }

    internal void ApplyRelativeMotion(int x, int y)
    {
        if (!capturing || (x == 0 && y == 0)) return;
        if (settings.Mode != "mouse") return;
        dx += x;
        dy += y;
        var scale = Math.Max(1, Math.Sqrt(dx*dx + dy*dy) / 110);
        dx /= scale;
        dy /= scale;
        SelectSector(Sector(dx, dy));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0xFF && capturing) ReadMouse(m.LParam);
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Finish(false);
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            Finish(false);
            timer.Dispose();
        }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouse
    {
        public uint Type, Size;
        public IntPtr Device, Param;
        public uint Flags, Buttons, RawButtons;
        public int X, Y;
        public uint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    private static bool RegisterMouse(uint flags, IntPtr window)
    {
        var device = new Device { Page = 1, Usage = 2, Flags = flags, Target = window };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>());
    }

    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref Device devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr data, uint command, out RawMouse value, ref uint size, uint header);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int w, int h, uint flags);
}
