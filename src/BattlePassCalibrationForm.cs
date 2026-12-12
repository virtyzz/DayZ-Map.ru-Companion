using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CrosshairMarker;

internal sealed class BattlePassCalibrationForm : Form
{
    private const string EditingHint = "Левой кнопкой выберите и перетащите рамку. Потяните за угол, чтобы изменить размер. Правой кнопкой нарисуйте выбранную зону заново.";
    private const string ArrangingHint = "Щёлкните по левому верхнему углу названия последней карточки. Зоны первой карточки заполнят ряд по горизонтали или вертикали.";
    private readonly CalibrationCanvas canvas;
    private readonly BattlePassSettings settings;
    private readonly BattlePassOcrLayout ocrLayout;
    private readonly List<BattlePassOcrTaskZones> tasks;
    private readonly ComboBox taskPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly ComboBox fieldPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly Button remove = new() { Text = "Удалить задание", AutoSize = true };
    private readonly Button arrange = new() { Text = "Разложить в ряд", AutoSize = true };
    private readonly NumericUpDown taskCount = new() { Minimum = 1, Width = 58, AccessibleName = "Заданий на странице" };
    private readonly Label hint = new()
    {
        Text = EditingHint,
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = new Padding(12, 0, 12, 8)
    };
    private int nextSlot;

    public event Action<BattlePassSettings>? Saved;

    public BattlePassCalibrationForm(Bitmap screenshot, BattlePassSettings source, BattlePassSection? section = null, BattlePassPage? page = null)
    {
        settings = source.Clone();
        settings.Normalize();
        ocrLayout = page.HasValue
            ? settings.OwnPageLayout(page.Value) ?? throw new InvalidOperationException("У страницы нет отдельной раскладки.")
            : settings.GetOcrLayout(section);
        tasks = ocrLayout.Tasks!;
        nextSlot = tasks.Max(task => task.Slot) + 1;
        taskCount.Maximum = Math.Max(99, tasks.Count);

        var title = page?.DisplayName ?? (section.HasValue ? BattlePassPage.SectionName(section.Value) : "Общие настройки");
        Text = $"Зоны сканирования Battle Pass · {title}";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1280, 800);
        MinimumSize = new Size(740, 420);
        canvas = new CalibrationCanvas(screenshot, tasks) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        canvas.ZonePicked += (task, field) =>
        {
            taskPicker.SelectedIndex = task;
            fieldPicker.SelectedIndex = field;
        };
        canvas.AnchorPicked += ArrangeInLine;

        var add = new Button { Text = "Добавить задание", AutoSize = true };
        add.Click += (_, _) =>
        {
            SetArranging(false);
            AddTask(tasks[taskPicker.SelectedIndex]);
            RefreshTasks(tasks.Count - 1);
            hint.Text = "Разместите зоны нового задания или воспользуйтесь кнопкой «Разложить в ряд».";
        };
        remove.Click += (_, _) =>
        {
            SetArranging(false);
            var index = taskPicker.SelectedIndex;
            tasks.RemoveAt(index);
            RefreshTasks(Math.Min(index, tasks.Count - 1));
        };
        taskCount.ValueChanged += (_, _) =>
        {
            var count = (int)taskCount.Value;
            if (count == tasks.Count) return;
            SetArranging(false);
            var adding = count > tasks.Count;
            if (count < tasks.Count) tasks.RemoveRange(count, tasks.Count - count);
            while (count > tasks.Count) AddTask(tasks[0]);
            RefreshTasks(Math.Min(taskPicker.SelectedIndex, tasks.Count - 1));
            if (adding) hint.Text = "Разместите зоны новых заданий или воспользуйтесь кнопкой «Разложить в ряд».";
        };
        taskPicker.SelectedIndexChanged += (_, _) => SelectZone();
        fieldPicker.SelectedIndexChanged += (_, _) => SelectZone();
        arrange.Click += (_, _) =>
        {
            if (!canvas.PickingAnchor)
            {
                taskPicker.SelectedIndex = 0;
                fieldPicker.SelectedIndex = 0;
            }
            SetArranging(!canvas.PickingAnchor);
        };
        fieldPicker.Items.AddRange(tasks[0].Fields().Select(field => field.Name).ToArray());
        fieldPicker.SelectedIndex = 0;
        RefreshTasks(0);

        var toolbar = FlowRow();
        toolbar.Controls.AddRange([
            new Label { Text = "Задание", AutoSize = true, Anchor = AnchorStyles.Left }, taskPicker,
            new Label { Text = "Поле", AutoSize = true, Anchor = AnchorStyles.Left }, fieldPicker, arrange
        ]);
        var save = new Button { Text = "Сохранить зоны", AutoSize = true };
        save.Click += (_, _) => { Saved?.Invoke(settings); Close(); };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        var footer = FlowRow();
        footer.Controls.AddRange([save, cancel, new Label { Text = "Заданий на странице", AutoSize = true, Anchor = AnchorStyles.Left }, taskCount, add, remove]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(hint, 0, 1);
        layout.Controls.Add(canvas, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
    }

    private static FlowLayoutPanel FlowRow() => new()
    {
        Dock = DockStyle.Fill,
        AutoSize = true,
        Padding = new Padding(8, 4, 8, 4),
        Margin = Padding.Empty
    };

    private void RefreshTasks(int selected)
    {
        taskPicker.Items.Clear();
        foreach (var task in tasks) taskPicker.Items.Add($"Задание {task.Slot + 1}");
        taskPicker.SelectedIndex = selected;
        taskCount.Value = tasks.Count;
        remove.Enabled = tasks.Count > 1;
        arrange.Enabled = tasks.Count > 1;
    }

    private void AddTask(BattlePassOcrTaskZones template)
    {
        var task = template.Clone();
        task.Slot = nextSlot++;
        tasks.Add(task);
        taskCount.Maximum = Math.Max(taskCount.Maximum, tasks.Count);
    }

    private void SelectZone()
    {
        if (taskPicker.SelectedIndex >= 0 && fieldPicker.SelectedIndex >= 0)
        {
            if (canvas.PickingAnchor) SetArranging(false);
            canvas.SelectZone(tasks[taskPicker.SelectedIndex], fieldPicker.SelectedIndex);
        }
    }

    private void SetArranging(bool active)
    {
        canvas.PickingAnchor = active;
        canvas.Cursor = active ? Cursors.Cross : Cursors.Default;
        arrange.Text = active ? "Отменить раскладку" : "Разложить в ряд";
        hint.Text = active ? ArrangingHint : EditingHint;
    }

    private void ArrangeInLine(double x, double y)
    {
        if (!ocrLayout.TryArrangeInLine(x, y))
        {
            hint.Text = "Ряд не помещается или карточки слишком близко. Укажите другой угол последнего названия.";
            return;
        }

        SetArranging(false);
        SelectZone();
    }
}

internal sealed class CalibrationCanvas : Control
{
    private readonly Bitmap image;
    private readonly IReadOnlyList<BattlePassOcrTaskZones> tasks;
    private BattlePassOcrTaskZones? selectedTask;
    private BattlePassOcrZone? selectedZone;
    private BattlePassOcrZone? beforeDrag;
    private Point start;
    private MouseButtons dragButton;
    private bool resizing;
    private bool drawing;

    public bool PickingAnchor { get; set; }
    public event Action<int, int>? ZonePicked;
    public event Action<double, double>? AnchorPicked;

    public CalibrationCanvas(Bitmap image, IReadOnlyList<BattlePassOcrTaskZones> tasks)
    {
        this.image = image;
        this.tasks = tasks;
        BackColor = Color.Black;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    public void SelectZone(BattlePassOcrTaskZones task, int field)
    {
        Capture = false;
        selectedTask = task;
        selectedZone = task.Fields()[field].Zone;
        Invalidate();
    }

    private Rectangle ImageBounds
    {
        get
        {
            var scale = Math.Min(Width / (double)image.Width, Height / (double)image.Height);
            var size = new Size((int)Math.Round(image.Width * scale), (int)Math.Round(image.Height * scale));
            return new Rectangle((Width - size.Width) / 2, (Height - size.Height) / 2, size.Width, size.Height);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var bounds = ImageBounds;
        if (bounds.Width == 0 || bounds.Height == 0) return;

        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(image, bounds);
        foreach (var task in tasks)
        {
            if (task != selectedTask) DrawTask(e.Graphics, task, bounds);
        }
        if (selectedTask is not null) DrawTask(e.Graphics, selectedTask, bounds);
    }

    private void DrawTask(Graphics graphics, BattlePassOcrTaskZones task, Rectangle bounds)
    {
        foreach (var (zone, _, color) in task.Fields())
        {
            var rect = zone.ToPixels(bounds);
            rect.Width--;
            rect.Height--;
            var selected = zone == selectedZone;
            using var pen = new Pen(task == selectedTask ? color : Color.FromArgb(95, color), selected ? 3 : 1);
            graphics.DrawRectangle(pen, rect);
            if (selected) graphics.FillRectangle(Brushes.White, ResizeHandle(zone.ToPixels(bounds)));
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var bounds = ImageBounds;
        if (beforeDrag is not null || selectedZone is null || !bounds.Contains(e.Location)) return;
        if (PickingAnchor)
        {
            if (e.Button == MouseButtons.Left)
                AnchorPicked?.Invoke((e.X - bounds.Left) / (double)bounds.Width, (e.Y - bounds.Top) / (double)bounds.Height);
            return;
        }

        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        if (e.Button == MouseButtons.Left && !selectedZone.ToPixels(bounds).Contains(e.Location))
            PickZone(e.Location, bounds);
        var rect = selectedZone.ToPixels(bounds);
        drawing = e.Button == MouseButtons.Right;
        if (!drawing && !rect.Contains(e.Location)) return;
        resizing = !drawing && ResizeHandle(rect).Contains(e.Location);
        start = e.Location;
        beforeDrag = selectedZone.Clone();
        dragButton = e.Button;
        Capture = true;
    }

    private void PickZone(Point point, Rectangle bounds)
    {
        var topFirst = Enumerable.Range(0, tasks.Count).Reverse().OrderByDescending(index => tasks[index] == selectedTask);
        foreach (var task in topFirst)
        {
            var fields = tasks[task].Fields();
            for (var field = fields.Length - 1; field >= 0; field--)
            {
                if (!fields[field].Zone.ToPixels(bounds).Contains(point)) continue;
                ZonePicked?.Invoke(task, field);
                return;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateDrag(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (beforeDrag is null || dragButton != e.Button) return;
        UpdateDrag(e.Location);
        Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) beforeDrag = null;
        base.OnMouseCaptureChanged(e);
    }

    private void UpdateDrag(Point point)
    {
        if (selectedZone is not { } zone || beforeDrag is not { } original) return;
        var bounds = ImageBounds;
        if (bounds.Width == 0 || bounds.Height == 0) return;
        var dx = (point.X - start.X) / (double)bounds.Width;
        var dy = (point.Y - start.Y) / (double)bounds.Height;

        if (drawing)
        {
            point.X = Math.Clamp(point.X, bounds.Left, bounds.Right);
            point.Y = Math.Clamp(point.Y, bounds.Top, bounds.Bottom);
            var width = Math.Abs(point.X - start.X);
            var height = Math.Abs(point.Y - start.Y);
            if (width < 3 || height < 3) return;
            zone.X = (Math.Min(start.X, point.X) - bounds.Left) / (double)bounds.Width;
            zone.Y = (Math.Min(start.Y, point.Y) - bounds.Top) / (double)bounds.Height;
            zone.Width = width / (double)bounds.Width;
            zone.Height = height / (double)bounds.Height;
        }
        else if (resizing)
        {
            zone.Width = original.Width + dx;
            zone.Height = original.Height + dy;
        }
        else
        {
            zone.X = Math.Clamp(original.X + dx, 0, 1 - original.Width);
            zone.Y = Math.Clamp(original.Y + dy, 0, 1 - original.Height);
        }
        zone.Normalize();
        Invalidate();
    }

    private static Rectangle ResizeHandle(Rectangle rect)
    {
        var width = Math.Min(8, rect.Width);
        var height = Math.Min(8, rect.Height);
        return new Rectangle(rect.Right - width, rect.Bottom - height, width, height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) image.Dispose();
        base.Dispose(disposing);
    }
}
