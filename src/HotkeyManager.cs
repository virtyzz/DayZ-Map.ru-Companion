using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed class HotkeyManager : NativeWindow, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private readonly Dictionary<int, Action> actions = [];
    private int nextId = 1;
    private bool disposed;

    public HotkeyManager()
    {
        CreateHandle(new CreateParams());
    }

    public bool Register(Keys key, HotkeyModifiers modifiers, Action action)
    {
        var id = nextId++;
        if (!NativeMethods.RegisterHotKey(Handle, id, (uint)modifiers, (uint)key))
        {
            return false;
        }

        actions[id] = action;
        return true;
    }

    // Raw Input observes the binding without reserving it in Windows.
    private Action? observer;
    private Keys observedKey;
    private HotkeyModifiers observedModifiers;
    private bool held;

    public bool ObserveKeyboard(Keys key, HotkeyModifiers modifiers, Action action)
    {
        if (!KeyboardDevice(0x100, Handle)) return false; // RIDEV_INPUTSINK
        observer = action;
        observedKey = key;
        observedModifiers = modifiers & ~HotkeyModifiers.NoRepeat;
        held = Down(key);
        return true;
    }

    private static bool Down(Keys key) => GetAsyncKeyState((int)key) < 0;

    private void ReadKeyboard(IntPtr handle)
    {
        uint size = (uint)Marshal.SizeOf<KeyboardInput>();
        if (GetRawInputData(handle, 0x10000003, out var input, ref size, (uint)(8 + 2 * IntPtr.Size)) != size ||
            input.Type != 1 || input.Key != (int)observedKey) return;
        bool pressed = (input.Flags & 1) == 0;
        if (held == pressed) return;
        held = pressed;
        if (!pressed) return;
        var modifiers = HotkeyModifiers.None;
        if (Down(Keys.ControlKey)) modifiers |= HotkeyModifiers.Control;
        if (Down(Keys.Menu)) modifiers |= HotkeyModifiers.Alt;
        if (Down(Keys.ShiftKey)) modifiers |= HotkeyModifiers.Shift;
        if (Down(Keys.LWin) || Down(Keys.RWin)) modifiers |= HotkeyModifiers.Win;
        if (modifiers == observedModifiers) observer?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public uint Type, Size;
        public IntPtr Device, Param;
        public ushort MakeCode, Flags, Reserved, Key;
        public uint Message, ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Device
    {
        public ushort Page, Usage;
        public uint Flags;
        public IntPtr Target;
    }

    private static bool KeyboardDevice(uint flags, IntPtr target)
    {
        var device = new Device { Page = 1, Usage = 6, Flags = flags, Target = target };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>());
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, out KeyboardInput input, ref uint size, uint header);

    public void UnregisterAll()
    {
        if (observer != null)
        {
            KeyboardDevice(1, IntPtr.Zero);
            observer = null;
        }
        foreach (var id in actions.Keys.ToList())
        {
            NativeMethods.UnregisterHotKey(Handle, id);
        }
        actions.Clear();
        nextId = 1;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF && observer != null) ReadKeyboard(m.LParam);
        if (m.Msg == WM_HOTKEY && actions.TryGetValue(m.WParam.ToInt32(), out var action))
        {
            action();
            return;
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        UnregisterAll();
        DestroyHandle();
        disposed = true;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}

[Flags]
internal enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000
}
