using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed class BattlePassOverlayForm : Form
{
    private readonly OverlayWindowWatchdog watchdog;
    private readonly System.Windows.Forms.Timer visibilityTimer = new() { Interval = 100 };
    private readonly Func<GameWindowState?> getGameWindow;
    private readonly Func<IntPtr> getForegroundWindow;
    private const int WmNcHitTest = 0x0084;
    private const int WmMouseActivate = 0x0021;
    private const int CollapsedHeight = 52;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    // Match the editor's :root palette.
    private static readonly Color Canvas = Color.FromArgb(20, 24, 27);
    private static readonly Color Surface = Color.FromArgb(28, 33, 37);
    private static readonly Color Line = Color.FromArgb(60, 71, 78);
    private static readonly Color MainText = Color.FromArgb(242, 245, 246);
    private Color Accent { get; set; }
    private Color AccentText { get; set; }
    private Color ScanFill { get; set; }
    private Color ScanBorder { get; set; }

    private void ApplyAccent()
    {
        Accent = ColorTranslator.FromHtml(settings.AccentColor);
        // Keep dark selections legible against the dark panels.
        AccentText = (Accent.R * 299 + Accent.G * 587 + Accent.B * 114) < 125000
            ? Blend(Accent, Color.White, 55) : Accent;
        ScanFill = Blend(Canvas, Accent, 16);
        ScanBorder = Blend(Line, AccentText, 32);

        static Color Blend(Color from, Color to, int percent)
        {
            int Mix(int a, int b) => (a * (100 - percent) + b * percent) / 100;
            return Color.FromArgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
        }
    }

    private static readonly IntPtr MaNoActivate = new(3);
    private static readonly IntPtr HtClient = new(1);
    private BattlePassSettings settings = new();
    private BattlePassSnapshot snapshot = new();
    private List<ManualTask> manualTasks = [];
    private bool editing;
    private int visibilitySuspensions;
    private Rectangle placementArea;
    private Point dragOrigin;
    private bool dragging;
    private bool resizing;
    private ResizeEdges resizeEdges;
    private Rectangle resizeStartBounds;
    private Point resizeStartScreen;
    private readonly Dictionary<string, Rectangle> taskBounds = [];
    private readonly Dictionary<string, Rectangle> actionBounds = [];
    private ContextMenuStrip? scanPageMenu;
    private string? clickedAction;
    private int scrollOffset;
    private int contentHeight;
    private Rectangle scrollTrack;
    private Rectangle scrollThumb;
    private bool scrolling;
    private bool manualTasksCollapsed;
    private readonly Dictionary<string, ManualTaskEditors> manualEditors = [];
    private BattlePassTask? clickedTask;
    private Point mouseDownPoint;
    private string? interceptedAction;
    private bool actionInputArmed;

    [Flags]
    private enum ResizeEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    public event Action<BattlePassSettings>? SettingsChanged;
    public event Action<BattlePassSettings>? SettingsPersistRequested;
    public event Action<BattlePassSnapshot>? SnapshotChanged;
    public event Action<BattlePassPage>? ScanRequested;
    public event Action<IReadOnlyList<ManualTask>>? ManualTasksChanged;
    public bool Editing => editing;
    internal bool BoundToGame => settings.ShowOnlyInGame && !editing;

    public bool TryInterceptActionMouseDown(Point screenPoint)
    {
        if (!CanInterceptActionAt(screenPoint)) return false;
        var action = HitTestAction(PointToClient(screenPoint));
        if (action is null || (action != "manual:add" && !action.StartsWith("scan:", StringComparison.Ordinal))) return false;
        ArmActionInput();
        interceptedAction = action;
        AppRuntimeLog.Info($"Battle Pass mouse down intercepted for {action}.");
        return true;
    }

    public bool TryInterceptActionMouseUp(Point screenPoint)
    {
        var action = interceptedAction;
        if (action is null) return false;
        interceptedAction = null;
        if (!CanInterceptActionAt(screenPoint) || HitTestAction(PointToClient(screenPoint)) != action)
        {
            AppRuntimeLog.Info($"Battle Pass mouse up intercepted outside {action}.");
            return true;
        }
        AppRuntimeLog.Info($"Battle Pass mouse up intercepted for {action}.");
        BeginInvoke(() => ActivateAction(action));
        return true;
    }

    private bool CanInterceptActionAt(Point point) => Visible && scanPageMenu?.Visible != true &&
        (!BoundToGame || WindowFromPoint(point) == Handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    public BattlePassOverlayForm(Func<GameWindowState?>? getGameWindow = null, Func<IntPtr>? getForegroundWindow = null)
    {
        this.getGameWindow = getGameWindow ?? GameWindowActivity.GetVisibleDayZWindow;
        this.getForegroundWindow = getForegroundWindow ?? GetForegroundWindow;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Canvas;
        Opacity = .9;
        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        MouseWheel += (_, e) => ScrollBy(-Math.Sign(e.Delta) * 42);
        watchdog = new OverlayWindowWatchdog(this, () => Invalidate(true), () => !settings.ShowOnlyInGame);
        visibilityTimer.Tick += (_, _) => RefreshVisibility();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            visibilityTimer.Dispose();
            watchdog.Dispose();
            scanPageMenu?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override bool ShowWithoutActivation => !editing || settings.ShowOnlyInGame;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExToolWindow;
            if (!editing && !actionInputArmed) parameters.ExStyle |= WsExNoActivate;
            return parameters;
        }
    }

    public void Apply(BattlePassSettings next, BattlePassSnapshot nextSnapshot, IEnumerable<ManualTask>? nextManualTasks = null)
    {
        settings = next.Clone(); settings.Normalize(); snapshot = nextSnapshot;
        ApplyAccent();
        if (nextManualTasks is not null)
        {
            foreach (var editors in manualEditors.Values) editors.Dispose();
            manualEditors.Clear();
            manualTasks = nextManualTasks.ToList();
        }
        SetEditing(settings.OverlayEditingEnabled);
        Opacity = settings.Opacity / 255d;
        RefreshVisibilityPolicy();
        Invalidate(true);
    }

    private void SetEditing(bool value)
    {
        if (editing == value) return;
        // Recreating a visible WinForms handle can activate it over the game.
        if (Visible && settings.ShowOnlyInGame) Hide();
        editing = value;
        Cursor = Cursors.Default;
        if (IsHandleCreated) RecreateHandle();
        Invalidate();
    }

    public void SuspendVisibility()
    {
        visibilitySuspensions++;
        RefreshVisibilityPolicy();
    }

    public void ResumeVisibility()
    {
        visibilitySuspensions--;
        RefreshVisibilityPolicy();
    }

    private void RefreshVisibilityPolicy()
    {
        if (IsDisposed) return;
        visibilityTimer.Enabled = visibilitySuspensions == 0 && settings.OverlayVisible && settings.ShowOnlyInGame;
        RefreshVisibility();
    }

    private void RefreshVisibility()
    {
        if (visibilitySuspensions > 0 || !settings.OverlayVisible)
        {
            Hide();
            return;
        }

        var game = settings.ShowOnlyInGame ? getGameWindow() : null;
        if (settings.ShowOnlyInGame && (game is null || !HasGameFocus(game.Handle)))
        {
            dragging = resizing = scrolling = false;
            Hide();
            return;
        }

        if (editing && (dragging || resizing)) return;
        var topmost = game is null || GameWindowActivity.IsTopmost(game.Handle);
        if (TopMost != topmost) TopMost = topmost;
        placementArea = game?.ClientBounds ?? MonitorInfo.ResolveScreen(settings.MonitorDeviceName).Bounds;
        var width = settings.Width;
        var height = settings.OverlayCollapsed ? CollapsedHeight : settings.Height;
        var left = settings.Left;
        var top = settings.Top;
        if (BoundToGame)
        {
            width = Math.Min(width, placementArea.Width);
            height = Math.Min(height, placementArea.Height);
            left = Math.Min(left, placementArea.Width - width);
            top = Math.Min(top, placementArea.Height - height);
        }
        var bounds = new Rectangle(placementArea.Left + left, placementArea.Top + top, width, height);
        if (Bounds != bounds) Bounds = bounds;
        if (!BoundToGame) ConstrainToVirtualDesktop();
        if (!Visible) Show();
        if (game is not null && getForegroundWindow() == game.Handle && !GameWindowActivity.PlaceAboveGame(this, game)) Hide();
    }

    private bool HasGameFocus(IntPtr game)
    {
        var active = getForegroundWindow();
        // Keep the controls usable when a click transfers focus from DayZ.
        return active == game || (Visible && (active == Handle ||
            (scanPageMenu is { Visible: true } && active == scanPageMenu.Handle)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var g = e.Graphics;
        g.Clear(Canvas);
        using var panel = new SolidBrush(Surface);
        using var accent = new SolidBrush(AccentText);
        using var accentFill = new SolidBrush(Accent);
        using var muted = new SolidBrush(Color.FromArgb(183, 193, 198));
        using var success = new SolidBrush(Color.FromArgb(119, 214, 164));
        using var track = new SolidBrush(Line);
        using var outline = new Pen(editing ? accent.Color : track.Color, editing ? 2 : 1);
        g.FillRectangle(panel, 0, 0, Width, settings.OverlayCollapsed ? Height : 55);
        g.FillRectangle(accentFill, 0, 0, 4, settings.OverlayCollapsed ? Height : 55);
        g.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);

        taskBounds.Clear();
        actionBounds.Clear();
        var tasks = FilteredTasks().ToList();
        const string heading = "Отслеживание заданий";
        using var text = new SolidBrush(MainText);
        using var titleFont = new Font("Segoe UI", Math.Clamp((Width - 64) / 12f, 12f, 18f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var taskFont = new Font("Segoe UI", settings.FontSize, FontStyle.Regular);
        using var smallFont = new Font("Segoe UI", Math.Clamp(settings.FontSize - 2, 9, 12), GraphicsUnit.Point);
        using var groupFont = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
        using var syncFont = new Font("Segoe UI", 13, GraphicsUnit.Pixel);
        using var singleLine = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        using var right = new StringFormat(singleLine) { Alignment = StringAlignment.Far };
        var collapseButton = new Rectangle(Width - 46, settings.OverlayCollapsed ? 10 : 11, 32, 32);
        actionBounds["toggle:overlay"] = collapseButton;
        var titleArea = new Rectangle(14, settings.OverlayCollapsed ? 0 : 3, collapseButton.Left - 14,
            settings.OverlayCollapsed ? Height : 26);
        g.DrawString(heading, titleFont, text, titleArea, singleLine);
        var cx = collapseButton.Left + 16;
        var cy = collapseButton.Top + 16;
        using var arrow = new Pen(accent.Color, 2.2f) { LineJoin = LineJoin.Round };
        var dy = settings.OverlayCollapsed ? 3 : -3;
        g.DrawLines(arrow, new Point[] { new(cx - 6, cy - dy), new(cx, cy + dy), new(cx + 6, cy - dy) });
        if (settings.OverlayCollapsed)
        {
            scrollOffset = 0;
            contentHeight = Height;
            scrollTrack = scrollThumb = Rectangle.Empty;
            HideUnusedManualEditors(new HashSet<string>());
            return;
        }
        var sync = snapshot.UpdatedAt.HasValue ? $"обновлено {snapshot.UpdatedAt.Value.LocalDateTime:HH:mm}" : "нет синхронизации";
        g.DrawString(sync, syncFont, muted, 14, 29);
        if (Width >= 310)
            g.DrawString($"В списке: {tasks.Count + manualTasks.Count}", syncFont, accent,
                new Rectangle(156, 27, Width - 206, 22), right);

        // The title area is fixed.  Only the task list below it is scrollable;
        // without a clip, rows scrolled above the viewport are painted over
        // the title and update time.
        var contentClip = e.Graphics.Save();
        e.Graphics.SetClip(new Rectangle(0, 60, Width, Math.Max(0, Height - 60)));
        var y = 60 - scrollOffset;
        y = DrawGroup("daily", BattlePassSection.Daily, settings.DailyCollapsed);
        y = DrawGroup("weekly", BattlePassSection.Weekly, settings.WeeklyCollapsed);
        y = DrawGroup("seasonal", BattlePassSection.Seasonal, settings.SeasonalCollapsed);
        y = DrawManualTasksGroup();
        if (tasks.Count == 0 && manualTasks.Count == 0)
        {
            g.DrawString("Нет подходящих заданий", syncFont, muted, 14, y);
            y += 24;
        }
        contentHeight = y + scrollOffset + 10;
        e.Graphics.Restore(contentClip);
        DrawScrollBar(e.Graphics);

        int DrawGroup(string key, BattlePassSection section, bool collapsed)
        {
            const int inset = 14;
            const int gap = 6;
            var lineHeight = Math.Max(32, smallFont.Height + 12);
            var count = settings.PageCount(section);
            var label = (collapsed ? "▶ " : "▼ ") + BattlePassPage.SectionName(section);
            var numberedWidth = Math.Max(58, (int)Math.Ceiling(e.Graphics.MeasureString($"Скан {count}", smallFont).Width) + 10);
            var numberedRowWidth = count * numberedWidth + (count - 1) * gap;
            var inline = count > 1 && numberedRowWidth <= Width - 2 * inset;
            var buttonsWidth = inline ? numberedRowWidth : Math.Max(70, (int)Math.Ceiling(e.Graphics.MeasureString("Скан ▾", smallFont).Width) + 10);
            var buttonX = Width - inset - buttonsWidth;
            var labelWidth = (int)Math.Ceiling(e.Graphics.MeasureString(label, groupFont).Width);
            var ownRow = inset + labelWidth + gap > buttonX;
            var headerRight = ownRow ? Width - inset : buttonX - gap;
            var header = new Rectangle(inset, y, Math.Max(1, headerRight - inset), lineHeight);
            actionBounds["toggle:" + key] = header;
            g.FillRectangle(panel, 7, y, Width - 19, lineHeight * (ownRow ? 2 : 1));
            g.DrawString(label, groupFont, accent, header, singleLine);
            var buttonY = (ownRow ? y + lineHeight : y) + 2;
            if (inline)
            {
                for (var number = 1; number <= count; number++)
                {
                    var page = new BattlePassPage(section, number);
                    var button = new Rectangle(buttonX, buttonY, numberedWidth, lineHeight - 4);
                    DrawScanButton(e.Graphics, smallFont, button, $"Скан {number}", $"scan:{page}");
                    buttonX += numberedWidth + gap;
                }
            }
            else
            {
                var button = new Rectangle(buttonX, buttonY, buttonsWidth, lineHeight - 4);
                var action = count == 1 ? $"scan:{new BattlePassPage(section, 1)}" : $"scan:menu:{section}";
                DrawScanButton(e.Graphics, smallFont, button, count == 1 ? "Скан" : "Скан ▾", action);
            }
            y = buttonY + lineHeight + 4;
            if (collapsed) return y;
            foreach (var task in tasks.Where(task => task.Page.Section == section))
            {
                var start = y;
                y += DrawTaskLine(task.Title, task.ProgressText, task.Completed, Width - 14);
                var descriptionHeight = 0;
                if (settings.ShowTaskDescriptions && task.DescriptionExpanded && !string.IsNullOrWhiteSpace(task.Description))
                {
                    descriptionHeight = (int)Math.Ceiling(g.MeasureString(task.Description, smallFont, Width - 28).Height) + 3;
                    g.DrawString(task.Description, smallFont, muted, new RectangleF(14, y, Width - 28, descriptionHeight));
                }
                y += descriptionHeight + 5;
                DrawProgress(task.Current, task.Target, task.Completed, y);
                y += 15;
                taskBounds[task.Id] = new Rectangle(0, start, Width, y - start);
            }
            return y;
        }

        int DrawTaskLine(string title, string progress, bool completed, int end)
        {
            var width = Math.Max(1, end - 14);
            var valueWidth = (int)Math.Ceiling(g.MeasureString(progress, smallFont).Width) + 4;
            var stacked = width - valueWidth < Math.Max(90, taskFont.Height * 4);
            var textWidth = stacked ? width : width - valueWidth - 6;
            var height = Math.Max(taskFont.Height, (int)Math.Ceiling(g.MeasureString(title, taskFont, textWidth).Height));
            g.DrawString(title, taskFont, completed ? success : text, new Rectangle(14, y, textWidth, height));
            var value = new Rectangle(14, stacked ? y + height : y, width, stacked ? smallFont.Height : taskFont.Height);
            g.DrawString(progress, smallFont, completed ? success : accent, value, right);
            return height + (stacked ? smallFont.Height : 0);
        }

        void DrawProgress(int current, int target, bool completed, int top)
        {
            var ratio = target > 0 ? Math.Clamp(current / (double)target, 0, 1) : 0;
            g.FillRectangle(track, 14, top, Width - 28, 4);
            g.FillRectangle(completed ? success : accentFill, 14, top, (int)Math.Round((Width - 28) * ratio), 4);
        }

        int DrawManualTasksGroup()
        {
            var buttonWidth = (int)Math.Ceiling(g.MeasureString("Добавить", smallFont).Width) + 12;
            var lineHeight = Math.Max(32, smallFont.Height + 12);
            var button = new Rectangle(Width - 14 - buttonWidth, y + 2, buttonWidth, lineHeight - 4);
            var stacked = button.Left < 160;
            if (stacked) button.Y += lineHeight;
            var header = new Rectangle(14, y, stacked ? Width - 28 : button.Left - 18, lineHeight);
            actionBounds["toggle:manual"] = header;
            g.FillRectangle(panel, 7, y, Width - 19, stacked ? lineHeight * 2 : lineHeight);
            g.DrawString((manualTasksCollapsed ? "▶ " : "▼ ") + "Личные задачи", groupFont, accent, header, singleLine);
            DrawScanButton(g, smallFont, button, "Добавить", "manual:add");
            y = button.Bottom + 8;
            var visibleEditors = new HashSet<string>();
            if (!manualTasksCollapsed)
            {
                foreach (var task in manualTasks.ToList())
                {
                    var compact = Width < 290;
                    var done = task.Target > 0 && task.Current >= task.Target;
                    var textHeight = task.IsEditing ? 24 : DrawTaskLine(task.Title, $"{task.Current}/{task.Target}", done, compact ? Width - 14 : Width - 90);
                    var controlsY = compact ? y + textHeight + 4 : y;
                    var title = new Rectangle(14, y, compact ? Width - 28 : Width - 200, 23);
                    var current = new Rectangle(Width - 180, controlsY, 42, 23);
                    var target = new Rectangle(Width - 132, controlsY, 42, 23);
                    var save = new Rectangle(Width - 84, controlsY, 32, 23);
                    var delete = new Rectangle(Width - 46, controlsY, 32, 23);
                    var rowVisible = (task.IsEditing ? y : controlsY) >= 60 && controlsY + 23 <= Height;
                    EnsureManualEditors(task, title, current, target, save, delete, rowVisible);
                    visibleEditors.Add(task.Id);
                    y = Math.Max(controlsY + 24, y + textHeight);
                    DrawProgress(task.Current, task.Target, done, y + 5);
                    y += 20;
                }
            }
            HideUnusedManualEditors(visibleEditors);
            return y;
        }
    }

    private void DrawScanButton(Graphics graphics, Font font, Rectangle button, string caption, string action)
    {
        actionBounds[action] = button;
        using var fill = new SolidBrush(ScanFill);
        using var border = new Pen(ScanBorder);
        using var text = new SolidBrush(AccentText);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        graphics.FillRectangle(fill, button);
        graphics.DrawRectangle(border, button.X, button.Y, button.Width - 1, button.Height - 1);
        graphics.DrawString(caption, font, text, button, format);
    }

    private IEnumerable<BattlePassTask> FilteredTasks() => snapshot.Tasks
        .Where(settings.ContainsTask)
        .Where(task => task.Page.Section switch { BattlePassSection.Daily => settings.ShowDaily, BattlePassSection.Seasonal => settings.ShowSeasonal, _ => settings.ShowWeekly })
        .Where(task => settings.ShowCompleted || !task.Completed)
        .OrderBy(task => task.Page.Section).ThenBy(task => task.Page.Number).ThenBy(task => task.Slot);

    private void EnsureManualEditors(ManualTask task, Rectangle title, Rectangle current, Rectangle target, Rectangle save, Rectangle delete, bool visible)
    {
        if (!manualEditors.TryGetValue(task.Id, out var editors))
        {
            static TextBox Field(HorizontalAlignment align) => new()
            {
                BorderStyle = BorderStyle.FixedSingle, TextAlign = align,
                BackColor = Color.FromArgb(40, 48, 55), ForeColor = MainText
            };
            var titleBox = Field(HorizontalAlignment.Left);
            var currentBox = Field(HorizontalAlignment.Center);
            var targetBox = Field(HorizontalAlignment.Center);
            var saveButton = new OverlayIconButton(this) { FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            var deleteButton = new OverlayIconButton(this) { Kind = ManualTaskButtonKind.Delete, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            editors = new ManualTaskEditors(titleBox, currentBox, targetBox, saveButton, deleteButton);
            manualEditors[task.Id] = editors;
            Controls.AddRange([titleBox, currentBox, targetBox, saveButton, deleteButton]);
            titleBox.TextChanged += (_, _) => { task.Title = titleBox.Text; Invalidate(); };
            currentBox.TextChanged += (_, _) => { if (int.TryParse(currentBox.Text, out var value)) task.Current = Math.Max(0, value); Invalidate(); };
            targetBox.TextChanged += (_, _) => { if (int.TryParse(targetBox.Text, out var value)) task.Target = Math.Max(0, value); Invalidate(); };
            saveButton.Click += (_, _) => SaveManualTask(task, editors);
            deleteButton.Click += (_, _) => DeleteManualTask(task);
        }
        if (!editors.Title.Focused) editors.Title.Text = task.Title;
        if (!editors.Current.Focused) editors.Current.Text = task.Current.ToString();
        if (!editors.Target.Focused) editors.Target.Text = task.Target > 0 ? task.Target.ToString() : "";
        editors.Title.Bounds = title;
        editors.Current.Bounds = current;
        editors.Target.Bounds = target;
        editors.Save.Bounds = save;
        editors.Delete.Bounds = delete;
        editors.Save.Kind = task.IsEditing ? ManualTaskButtonKind.Save : ManualTaskButtonKind.Edit;
        editors.Title.Visible = editors.Current.Visible = editors.Target.Visible = visible && task.IsEditing;
        editors.Save.Visible = editors.Delete.Visible = visible;
    }

    private void HideUnusedManualEditors(ISet<string> visibleIds)
    {
        foreach (var (id, editors) in manualEditors)
        {
            if (visibleIds.Contains(id)) continue;
            editors.Title.Visible = editors.Current.Visible = editors.Target.Visible = editors.Save.Visible = editors.Delete.Visible = false;
        }
    }

    private void SaveManualTask(ManualTask task, ManualTaskEditors editors)
    {
        if (!task.IsEditing)
        {
            task.IsEditing = true;
            Invalidate();
            return;
        }
        if (string.IsNullOrWhiteSpace(editors.Title.Text) ||
            !int.TryParse(editors.Current.Text, out var current) || current < 0 ||
            !int.TryParse(editors.Target.Text, out var target) || target <= 0)
        {
            MessageBox.Show("Укажите название и корректный прогресс (текущее значение и цель).", "Личные задачи", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        task.Title = editors.Title.Text.Trim();
        task.Current = current;
        task.Target = target;
        task.IsEditing = false;
        ManualTasksChanged?.Invoke(manualTasks);
        Invalidate();
    }

    private void DeleteManualTask(ManualTask task)
    {
        manualTasks.Remove(task);
        if (manualEditors.Remove(task.Id, out var editors))
        {
            Controls.Remove(editors.Title); Controls.Remove(editors.Current); Controls.Remove(editors.Target); Controls.Remove(editors.Save); Controls.Remove(editors.Delete);
            editors.Dispose();
        }
        ManualTasksChanged?.Invoke(manualTasks);
        Invalidate();
    }

    private sealed class ManualTaskEditors(TextBox title, TextBox current, TextBox target, OverlayIconButton save, OverlayIconButton delete) : IDisposable
    {
        public TextBox Title { get; } = title;
        public TextBox Current { get; } = current;
        public TextBox Target { get; } = target;
        public OverlayIconButton Save { get; } = save;
        public OverlayIconButton Delete { get; } = delete;
        public void Dispose() { Title.Dispose(); Current.Dispose(); Target.Dispose(); Save.Dispose(); Delete.Dispose(); }
    }

    private enum ManualTaskButtonKind { Save, Edit, Delete }

    private sealed class OverlayIconButton(BattlePassOverlayForm overlay) : Button
    {
        public ManualTaskButtonKind Kind { get; set; } = ManualTaskButtonKind.Save;

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(overlay.ScanFill);
            using var border = new Pen(overlay.ScanBorder);
            using var icon = new Pen(overlay.AccentText, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            var area = new Rectangle(7, 4, Math.Max(1, Width - 14), Math.Max(1, Height - 8));
            switch (Kind)
            {
                case ManualTaskButtonKind.Save:
                    e.Graphics.DrawRectangle(icon, area);
                    e.Graphics.DrawLine(icon, area.Left + 3, area.Top, area.Left + 3, area.Top + 6);
                    e.Graphics.DrawRectangle(icon, area.Left + 3, area.Bottom - 5, Math.Max(2, area.Width - 6), 4);
                    break;
                case ManualTaskButtonKind.Edit:
                    e.Graphics.DrawLine(icon, area.Left + 2, area.Bottom - 2, area.Right - 2, area.Top + 2);
                    e.Graphics.DrawLine(icon, area.Left + 2, area.Bottom - 5, area.Left + 5, area.Bottom - 2);
                    break;
                default:
                    e.Graphics.DrawLine(icon, area.Left + 2, area.Top + 2, area.Right - 2, area.Bottom - 2);
                    e.Graphics.DrawLine(icon, area.Right - 2, area.Top + 2, area.Left + 2, area.Bottom - 2);
                    break;
            }
        }
    }

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        // A drag may only be armed from the dedicated title area below.
        // In particular, never reuse the coordinates of a preceding click on
        // a group header after that click changed the layout.
        dragging = false;
        resizing = false;
        resizeEdges = ResizeEdges.None;
        clickedAction = null;
        clickedTask = null;
        if (scrollTrack.Contains(e.Location))
        {
            scrolling = true;
            Capture = true;
            UpdateScrollFromPointer(e.Y);
            return;
        }
        clickedAction = HitTestAction(e.Location);
        if (clickedAction is not null)
        {
            Capture = true;
            mouseDownPoint = e.Location;
            clickedTask = null;
            return;
        }
        if (!editing)
        {
            Capture = true;
            resizing = false;
            mouseDownPoint = e.Location;
            clickedTask = HitTestTask(e.Location);
            return;
        }
        resizeEdges = settings.OverlayCollapsed ? ResizeEdges.None : HitTestResizeEdges(e.Location);
        resizing = resizeEdges != ResizeEdges.None;
        if (resizing)
        {
            resizeStartBounds = Bounds;
            resizeStartScreen = PointToScreen(e.Location);
            Capture = true;
            mouseDownPoint = e.Location;
            return;
        }
        if (e.Y >= 60)
        {
            // Content is reserved for task/group interactions. Do not turn a
            // missed first hit-test after repaint into a window drag.
            Capture = true;
            clickedTask = HitTestTask(e.Location);
            mouseDownPoint = e.Location;
            return;
        }
        dragOrigin = e.Location;
        mouseDownPoint = e.Location;
        dragging = !resizing;
        clickedTask = resizing ? null : HitTestTask(e.Location);
    }
    private void OnMouseUp(object? sender, MouseEventArgs e)
    {
        Capture = false;
        if (scrolling)
        {
            scrolling = false;
            dragging = false;
            return;
        }
        if (clickedAction is not null && Math.Abs(e.X - mouseDownPoint.X) < 4 && Math.Abs(e.Y - mouseDownPoint.Y) < 4)
        {
            dragging = false;
            resizing = false;
            ActivateAction(clickedAction);
            clickedAction = null;
            return;
        }
        clickedAction = null;
        var wasClick = clickedTask is not null && !resizing && Math.Abs(e.X - mouseDownPoint.X) < 4 && Math.Abs(e.Y - mouseDownPoint.Y) < 4;
        var shouldSaveLocation = dragging || resizing;
        resizing = false;
        resizeEdges = ResizeEdges.None;
        dragging = false;
        if (wasClick && settings.ShowTaskDescriptions)
        {
            clickedTask!.DescriptionExpanded = !clickedTask.DescriptionExpanded;
            SnapshotChanged?.Invoke(snapshot);
            Apply(settings, snapshot);
            return;
        }
        if (shouldSaveLocation) SaveLocation();
    }

    private BattlePassTask? HitTestTask(Point point) => point.Y < 60
        ? null
        : FilteredTasks().FirstOrDefault(task => taskBounds.TryGetValue(task.Id, out var bounds) && bounds.Contains(point));

    private string? HitTestAction(Point point) => actionBounds.FirstOrDefault(item =>
        (point.Y >= 60 || item.Key == "toggle:overlay") && item.Value.Contains(point)).Key;

    private ResizeEdges HitTestResizeEdges(Point point)
    {
        const int border = 8;
        const int rightBorder = 3;
        var result = ResizeEdges.None;
        if (point.X <= border) result |= ResizeEdges.Left;
        else if (point.X >= Width - rightBorder) result |= ResizeEdges.Right;
        if (point.Y <= border) result |= ResizeEdges.Top;
        else if (point.Y >= Height - border) result |= ResizeEdges.Bottom;
        return result;
    }

    private static Cursor ResizeCursor(ResizeEdges edges) => edges switch
    {
        ResizeEdges.Left or ResizeEdges.Right => Cursors.SizeWE,
        ResizeEdges.Top or ResizeEdges.Bottom => Cursors.SizeNS,
        ResizeEdges.Top | ResizeEdges.Left or ResizeEdges.Bottom | ResizeEdges.Right => Cursors.SizeNWSE,
        ResizeEdges.Top | ResizeEdges.Right or ResizeEdges.Bottom | ResizeEdges.Left => Cursors.SizeNESW,
        _ => Cursors.Default
    };

    private void DrawScrollBar(Graphics graphics)
    {
        var viewport = Math.Max(1, Height - 60);
        var maximum = Math.Max(0, contentHeight - Height + 10);
        if (maximum == 0) { if (scrollOffset != 0) Invalidate(); scrollOffset = 0; scrollTrack = scrollThumb = Rectangle.Empty; return; }
        if (scrollOffset > maximum) { scrollOffset = maximum; Invalidate(); }
        scrollTrack = new Rectangle(Width - 9, 60, 6, viewport - 8);
        var thumbHeight = Math.Max(24, (int)Math.Round(scrollTrack.Height * viewport / (double)Math.Max(viewport, contentHeight)));
        var range = Math.Max(1, scrollTrack.Height - thumbHeight);
        var thumbTop = scrollTrack.Top + (int)Math.Round(range * scrollOffset / (double)maximum);
        scrollThumb = new Rectangle(scrollTrack.Left, thumbTop, scrollTrack.Width, thumbHeight);
        using var trackBrush = new SolidBrush(Line);
        using var thumbBrush = new SolidBrush(Accent);
        graphics.FillRectangle(trackBrush, scrollTrack); graphics.FillRectangle(thumbBrush, scrollThumb);
    }

    private void UpdateScrollFromPointer(int y)
    {
        if (scrollTrack.IsEmpty || scrollThumb.IsEmpty) return;
        var maximum = Math.Max(0, contentHeight - Height + 10);
        var range = Math.Max(1, scrollTrack.Height - scrollThumb.Height);
        scrollOffset = Math.Clamp((int)Math.Round((y - scrollTrack.Top - scrollThumb.Height / 2d) * maximum / range), 0, maximum);
        Invalidate();
    }

    private void ScrollBy(int delta)
    {
        var maximum = Math.Max(0, contentHeight - Height + 10);
        var next = Math.Clamp(scrollOffset + delta, 0, maximum);
        if (next == scrollOffset) return;
        scrollOffset = next;
        Invalidate();
    }

    private void SelectScanPage(BattlePassSection section, Rectangle button)
    {
        var count = settings.PageCount(section);
        if (count == 1)
        {
            RequestScan(new(section, 1));
            return;
        }

        scanPageMenu?.Dispose();
        var menu = scanPageMenu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ForeColor = AccentText,
            BackColor = ScanMenuColors.Background,
            Renderer = new ToolStripProfessionalRenderer(new ScanMenuColors(this)) { RoundedEdges = false }
        };
        BattlePassPage? selectedPage = null;
        for (var number = 1; number <= count; number++)
        {
            menu.Items.Add(new ToolStripMenuItem($"Скан {number}")
            {
                Tag = new BattlePassPage(section, number),
                ForeColor = AccentText,
                Padding = new Padding(6, 3, 10, 3)
            });
        }
        menu.ItemClicked += (_, e) => selectedPage = e.ClickedItem?.Tag as BattlePassPage?;
        menu.Closed += (_, _) =>
        {
            scanPageMenu = null;
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                menu.Dispose();
                return;
            }
            BeginInvoke(() =>
            {
                menu.Dispose();
                if (selectedPage is { } page) RequestScan(page);
                else ResetActionInput();
            });
        };
        menu.Show(PointToScreen(new Point(button.Left, button.Bottom)));
    }

    private sealed class ScanMenuColors(BattlePassOverlayForm overlay) : ProfessionalColorTable
    {
        public static readonly Color Background = Surface;
        public override Color ToolStripDropDownBackground => Background;
        public override Color MenuBorder => overlay.ScanBorder;
        public override Color MenuItemSelected => overlay.ScanFill;
        public override Color MenuItemBorder => overlay.ScanBorder;
        public override Color MenuItemSelectedGradientBegin => overlay.ScanFill;
        public override Color MenuItemSelectedGradientEnd => overlay.ScanFill;
    }

    private void RequestScan(BattlePassPage page)
    {
        SyncCurrentBoundsToSettings();
        SettingsPersistRequested?.Invoke(settings.Clone());
        BeginInvoke(() =>
        {
            ResetActionInput();
            ScanRequested?.Invoke(page);
        });
    }

    private void ResetActionInput()
    {
        if (!actionInputArmed) return;
        actionInputArmed = false;
        RecreateHandle();
    }

    private void ActivateAction(string action)
    {
        if (action == "manual:add")
        {
            BeginInvoke(() =>
            {
                manualTasks.Add(new ManualTask { IsEditing = true });
                Invalidate();
            });
            return;
        }
        if (action.StartsWith("scan:menu:", StringComparison.Ordinal) &&
            Enum.TryParse<BattlePassSection>(action[10..], out var section) &&
            actionBounds.TryGetValue(action, out var scanButton))
        {
            SelectScanPage(section, scanButton);
            return;
        }
        if (action.StartsWith("scan:", StringComparison.Ordinal) &&
            BattlePassPage.TryParse(action[5..], out var page))
        {
            RequestScan(page);
            return;
        }
        switch (action)
        {
            case "toggle:overlay":
                // Keep the actual constrained position as the anchor while
                // changing height, otherwise Apply can restore stale bounds.
                SyncCurrentBoundsToSettings();
                settings.OverlayCollapsed = !settings.OverlayCollapsed;
                scrollOffset = 0;
                if (BoundToGame) RefreshVisibility();
                else Height = settings.OverlayCollapsed ? CollapsedHeight : settings.Height;
                Invalidate();
                SettingsPersistRequested?.Invoke(settings.Clone());
                return;
            case "toggle:daily": settings.DailyCollapsed = !settings.DailyCollapsed; break;
            case "toggle:weekly": settings.WeeklyCollapsed = !settings.WeeklyCollapsed; break;
            case "toggle:seasonal": settings.SeasonalCollapsed = !settings.SeasonalCollapsed; break;
            case "toggle:manual": manualTasksCollapsed = !manualTasksCollapsed; break;
            default: return;
        }
        // Persist without applying the settings back to this form.  This keeps
        // the current bounds intact while retaining the collapsed state.
        SettingsPersistRequested?.Invoke(settings.Clone());
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        if (!editing && !actionInputArmed && m.Msg == WmMouseActivate)
        {
            // Keep DayZ focused, but retain the mouse message in this overlay
            // rather than handing it to the window underneath.
            m.Result = MaNoActivate;
            return;
        }
        if (m.Msg == WmNcHitTest)
        {
            // The overlay owns every mouse hit in its bounds.  Passing empty
            // areas through to the game allowed a single physical click to be
            // handled by both windows, which could turn a section click into
            // an unintended drag after the layout changed.
            m.Result = HtClient;
            return;
        }
        base.WndProc(ref m);
    }
    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (!settings.ShowOnlyInGame) ArmActionInputIfNeeded(e.Location);
        if (scrolling && e.Button == MouseButtons.Left)
        {
            UpdateScrollFromPointer(e.Y);
            return;
        }
        if (!editing) return;
        if (resizing && e.Button == MouseButtons.Left)
        {
            ResizeFromPointer(PointToScreen(e.Location));
            return;
        }
        if (e.Button != MouseButtons.Left)
        {
            Cursor = settings.OverlayCollapsed ? Cursors.Default : ResizeCursor(HitTestResizeEdges(e.Location));
            return;
        }
        if (resizing) return;
        if (!dragging) return;
        Location = new Point(Left + e.X - dragOrigin.X, Top + e.Y - dragOrigin.Y);
        ConstrainToVirtualDesktop();
    }

    private void ArmActionInputIfNeeded(Point point)
    {
        if (editing || actionInputArmed || !Visible) return;
        var action = HitTestAction(point);
        if (action is null || (action != "manual:add" && !action.StartsWith("scan:", StringComparison.Ordinal))) return;
        ArmActionInput();
    }

    private void ArmActionInput()
    {
        if (editing || actionInputArmed || !Visible) return;
        actionInputArmed = true;
        RecreateHandle();
        Activate();
        AppRuntimeLog.Info("Battle Pass overlay activated for an action button.");
    }

    private void ResizeFromPointer(Point screenPoint)
    {
        var deltaX = screenPoint.X - resizeStartScreen.X;
        var deltaY = screenPoint.Y - resizeStartScreen.Y;
        var left = resizeStartBounds.Left;
        var top = resizeStartBounds.Top;
        var right = resizeStartBounds.Right;
        var bottom = resizeStartBounds.Bottom;
        if (resizeEdges.HasFlag(ResizeEdges.Left)) left = Math.Clamp(left + deltaX, right - 900, right - 220);
        if (resizeEdges.HasFlag(ResizeEdges.Right)) right = Math.Clamp(right + deltaX, left + 220, left + 900);
        if (resizeEdges.HasFlag(ResizeEdges.Top)) top = Math.Clamp(top + deltaY, bottom - 850, bottom - 92);
        if (resizeEdges.HasFlag(ResizeEdges.Bottom)) bottom = Math.Clamp(bottom + deltaY, top + 92, top + 850);
        if (placementArea.Contains(resizeStartBounds))
        {
            left = Math.Max(left, placementArea.Left);
            right = Math.Min(right, placementArea.Right);
            top = Math.Max(top, placementArea.Top);
            bottom = Math.Min(bottom, placementArea.Bottom);
        }
        Bounds = Rectangle.FromLTRB(left, top, right, bottom);
        ConstrainToVirtualDesktop();
        settings.Width = Width;
        settings.Height = Height;
        Invalidate();
    }
    private void SaveLocation()
    {
        if (!editing) return;
        SyncCurrentBoundsToSettings();
        SettingsChanged?.Invoke(settings.Clone());
    }

    private void SyncCurrentBoundsToSettings()
    {
        if (BoundToGame) return;
        settings.Left = Math.Max(0, Left - placementArea.Left); settings.Top = Math.Max(0, Top - placementArea.Top);
        settings.Width = Width;
        if (!settings.OverlayCollapsed) settings.Height = Height;
    }

    private void ConstrainToVirtualDesktop()
    {
        const int minimumVisible = 60;
        var desktop = Screen.AllScreens.Select(screen => screen.Bounds).Aggregate(Rectangle.Union);
        var minLeft = desktop.Left - Width + minimumVisible;
        var maxLeft = Math.Max(minLeft, desktop.Right - minimumVisible);
        var minTop = desktop.Top - Height + minimumVisible;
        var maxTop = Math.Max(minTop, desktop.Bottom - minimumVisible);
        Location = new Point(Math.Clamp(Left, minLeft, maxLeft), Math.Clamp(Top, minTop, maxTop));
    }
}
