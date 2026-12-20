using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed class HotkeyBindings
{
    public HotkeyBinding ToggleCompanionFocus { get; set; } = DefaultToggleCompanionFocus();
    public HotkeyBinding ToggleOverlay { get; set; } = DefaultToggleOverlay();
    public HotkeyBinding PreviousProfile { get; set; } = DefaultPreviousProfile();
    public HotkeyBinding NextProfile { get; set; } = DefaultNextProfile();
    public HotkeyBinding OpacityUp { get; set; } = DefaultOpacityUp();
    public HotkeyBinding OpacityDown { get; set; } = DefaultOpacityDown();
    public HotkeyBinding SizeUp { get; set; } = DefaultSizeUp();
    public HotkeyBinding SizeDown { get; set; } = DefaultSizeDown();
    public HotkeyBinding ToggleMapOverlay { get; set; } = DefaultToggleMapOverlay();
    public HotkeyBinding MapZoomIn { get; set; } = DefaultMapZoom(Keys.Add);
    public HotkeyBinding MapZoomOut { get; set; } = DefaultMapZoom(Keys.Subtract);
    public HotkeyBinding ToggleBattlePassOverlay { get; set; } = DefaultToggleBattlePassOverlay();
    public HotkeyBinding ScanBattlePass { get; set; } = DefaultScanBattlePass();
    public HotkeyBinding EditBattlePassOverlay { get; set; } = DefaultEditBattlePassOverlay();
    public HotkeyBinding ToggleBattlePassDescriptions { get; set; } = DefaultToggleBattlePassDescriptions();
    public HotkeyBinding CaptureTreasure { get; set; } = DefaultCaptureTreasure();

    public static HotkeyBindings Default() => new();
    public static HotkeyBinding DefaultToggleCompanionFocus() => new(Keys.Space);

    public static HotkeyBinding DefaultToggleOverlay() => new(Keys.X);
    public static HotkeyBinding DefaultPreviousProfile() => new(Keys.Left);
    public static HotkeyBinding DefaultNextProfile() => new(Keys.Right);
    public static HotkeyBinding DefaultOpacityUp() => new(Keys.Up);
    public static HotkeyBinding DefaultOpacityDown() => new(Keys.Down);
    public static HotkeyBinding DefaultSizeUp() => new(Keys.PageUp);
    public static HotkeyBinding DefaultSizeDown() => new(Keys.PageDown);
    public static HotkeyBinding DefaultToggleMapOverlay() => new(Keys.M);
    private static HotkeyBinding DefaultMapZoom(Keys key) => new(key) { Control = false, Alt = false };
    public static HotkeyBinding DefaultToggleBattlePassOverlay() => new(Keys.F8);
    public static HotkeyBinding DefaultScanBattlePass() => new() { Enabled = false };
    public static HotkeyBinding DefaultEditBattlePassOverlay() => new(Keys.F10);
    public static HotkeyBinding DefaultToggleBattlePassDescriptions() => new(Keys.F12);
    public static HotkeyBinding DefaultCaptureTreasure() => new(Keys.F7);

    public void Normalize()
    {
        ToggleOverlay ??= DefaultToggleOverlay();
        ToggleCompanionFocus ??= DefaultToggleCompanionFocus();
        PreviousProfile ??= DefaultPreviousProfile();
        NextProfile ??= DefaultNextProfile();
        OpacityUp ??= DefaultOpacityUp();
        OpacityDown ??= DefaultOpacityDown();
        SizeUp ??= DefaultSizeUp();
        SizeDown ??= DefaultSizeDown();
        ToggleMapOverlay ??= DefaultToggleMapOverlay();
        MapZoomIn ??= DefaultMapZoom(Keys.Add);
        MapZoomOut ??= DefaultMapZoom(Keys.Subtract);
        ToggleBattlePassOverlay ??= DefaultToggleBattlePassOverlay();
        ScanBattlePass ??= DefaultScanBattlePass();
        EditBattlePassOverlay ??= DefaultEditBattlePassOverlay();
        ToggleBattlePassDescriptions ??= DefaultToggleBattlePassDescriptions();
        CaptureTreasure ??= DefaultCaptureTreasure();
    }

    public HotkeyBindings Clone() => new()
    {
        ToggleOverlay = ToggleOverlay.Clone(),
        ToggleCompanionFocus = ToggleCompanionFocus.Clone(),
        PreviousProfile = PreviousProfile.Clone(),
        NextProfile = NextProfile.Clone(),
        OpacityUp = OpacityUp.Clone(),
        OpacityDown = OpacityDown.Clone(),
        SizeUp = SizeUp.Clone(),
        SizeDown = SizeDown.Clone(),
        ToggleMapOverlay = ToggleMapOverlay.Clone(),
        MapZoomIn = MapZoomIn.Clone(),
        MapZoomOut = MapZoomOut.Clone(),
        ToggleBattlePassOverlay = ToggleBattlePassOverlay.Clone(),
        ScanBattlePass = ScanBattlePass.Clone(),
        EditBattlePassOverlay = EditBattlePassOverlay.Clone(),
        ToggleBattlePassDescriptions = ToggleBattlePassDescriptions.Clone(),
        CaptureTreasure = CaptureTreasure.Clone()
    };
}

internal sealed class HotkeyBinding
{
    public bool Enabled { get; set; } = true;
    public string Key { get; set; } = Keys.None.ToString();
    public bool Control { get; set; } = true;
    public bool Alt { get; set; } = true;
    public bool Shift { get; set; }
    public bool Win { get; set; }

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(Keys key)
    {
        Key = key.ToString();
    }

    public HotkeyBinding Clone() => new()
    {
        Enabled = Enabled,
        Key = Key,
        Control = Control,
        Alt = Alt,
        Shift = Shift,
        Win = Win
    };

    public bool TryGetKeys(out Keys key)
    {
        return Enum.TryParse(Key, ignoreCase: true, out key) && key != Keys.None;
    }

    public HotkeyModifiers ToModifiers()
    {
        var modifiers = HotkeyModifiers.NoRepeat;
        if (Control)
        {
            modifiers |= HotkeyModifiers.Control;
        }
        if (Alt)
        {
            modifiers |= HotkeyModifiers.Alt;
        }
        if (Shift)
        {
            modifiers |= HotkeyModifiers.Shift;
        }
        if (Win)
        {
            modifiers |= HotkeyModifiers.Win;
        }
        return modifiers;
    }

    public string Signature => Enabled
        ? $"{Control}:{Alt}:{Shift}:{Win}:{Key.ToUpperInvariant()}"
        : string.Empty;

    public string DisplayText
    {
        get
        {
            if (!Enabled || !TryGetKeys(out var key))
            {
                return "Отключено";
            }

            var parts = new List<string>();
            if (Control)
            {
                parts.Add("Ctrl");
            }
            if (Alt)
            {
                parts.Add("Alt");
            }
            if (Shift)
            {
                parts.Add("Shift");
            }
            if (Win)
            {
                parts.Add("Win");
            }
            parts.Add(KeyName(key));
            return string.Join("+", parts);
        }
    }

    public static HotkeyBinding FromKeyEvent(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin)
        {
            return new HotkeyBinding { Enabled = false };
        }

        return new HotkeyBinding
        {
            Enabled = true,
            Key = e.KeyCode.ToString(),
            Control = e.Control,
            Alt = e.Alt,
            Shift = e.Shift,
            Win = (e.Modifiers & Keys.LWin) == Keys.LWin || (e.Modifiers & Keys.RWin) == Keys.RWin
        };
    }

    private static string KeyName(Keys key) => key switch
    {
        Keys.PageUp => "Стр. вверх",
        Keys.PageDown => "Стр. вниз",
        Keys.Left => "Влево",
        Keys.Right => "Вправо",
        Keys.Up => "Вверх",
        Keys.Down => "Вниз",
        Keys.Snapshot => "PrintScreen",
        Keys.Add => "Num +",
        Keys.Subtract => "Num −",
        _ => key.ToString()
    };
}
