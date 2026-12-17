using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CrosshairMarker;

internal enum BattlePassSection
{
    Daily,
    Weekly,
    Seasonal
}

[JsonConverter(typeof(BattlePassPageConverter))]
internal readonly record struct BattlePassPage(BattlePassSection Section, int Number)
{
    public const int MaxPages = 99;

    public static string SectionName(BattlePassSection section) => section switch
    {
        BattlePassSection.Daily => "Ежедневные",
        BattlePassSection.Weekly => "Еженедельные",
        BattlePassSection.Seasonal => "Сезонные",
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public string DisplayName => $"{SectionName(Section)} · стр. {Number}";

    public override string ToString() => $"{Section}:{Number}";

    public static bool TryParse(string? value, out BattlePassPage page)
    {
        switch (value)
        {
            case "Daily": page = new(BattlePassSection.Daily, 1); return true;
            case "WeeklyPage1": page = new(BattlePassSection.Weekly, 1); return true;
            case "WeeklyPage2": page = new(BattlePassSection.Weekly, 2); return true;
            case "Seasonal": page = new(BattlePassSection.Seasonal, 1); return true;
        }

        page = default;
        if (value is null) return false;
        var separator = value.IndexOf(':');
        if (separator <= 0 ||
            !Enum.TryParse<BattlePassSection>(value.AsSpan(0, separator), out var section) ||
            !Enum.IsDefined(section) ||
            !int.TryParse(value.AsSpan(separator + 1), out var number) || number is < 1 or > MaxPages) return false;

        page = new(section, number);
        return true;
    }
}

internal sealed class BattlePassPageConverter : JsonConverter<BattlePassPage>
{
    public override BattlePassPage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && BattlePassPage.TryParse(reader.GetString(), out var page)) return page;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var legacyPage))
        {
            switch (legacyPage)
            {
                case 0: return new(BattlePassSection.Daily, 1);
                case 1: return new(BattlePassSection.Weekly, 1);
                case 2: return new(BattlePassSection.Weekly, 2);
                case 3: return new(BattlePassSection.Seasonal, 1);
            }
        }
        throw new JsonException("Invalid Battle Pass page.");
    }

    public override void Write(Utf8JsonWriter writer, BattlePassPage value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal sealed class BattlePassSnapshot
{
    public DateTimeOffset? UpdatedAt { get; set; }
    public int? Level { get; set; }
    public string? Experience { get; set; }
    public List<BattlePassTask> Tasks { get; set; } = [];

    public void ReplacePage(BattlePassPage page, IReadOnlyList<BattlePassTask> recognized, DateTimeOffset updatedAt)
    {
        var previous = Tasks.Where(task => task.Page == page).ToDictionary(task => task.Slot);
        foreach (var task in recognized)
        {
            if (!previous.TryGetValue(task.Slot, out var old)) continue;
            task.DescriptionExpanded = old.DescriptionExpanded;
            task.Pinned = old.Pinned;
        }
        Tasks.RemoveAll(task => task.Page == page);
        Tasks.AddRange(recognized);
        UpdatedAt = updatedAt;
    }
}

internal sealed class BattlePassTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public BattlePassPage Page { get; set; } = new(BattlePassSection.Daily, 1);
    [JsonIgnore] public string PageName => Page.DisplayName;
    public int Slot { get; set; }
    public string Title { get; set; } = "Задание не распознано";
    public string Description { get; set; } = "";
    public int? ExperienceReward { get; set; }
    public int Current { get; set; }
    public int Target { get; set; }
    public bool Completed { get; set; }
    public bool Pinned { get; set; }
    public bool DescriptionExpanded { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }

    public string ProgressText => Target > 0 ? $"{Current}/{Target}" : "—";
}

internal sealed class ManualTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int Current { get; set; }
    public int Target { get; set; }
    [JsonIgnore] public bool IsEditing { get; set; } = true;

    public void Normalize()
    {
        Title = (Title ?? "").Trim();
        Description ??= "";
        Current = Math.Max(0, Current);
        Target = Math.Max(0, Target);
    }
}

internal sealed class BattlePassPageSettings
{
    public bool UseSection { get; set; } = true;
    public BattlePassOcrLayout? OcrLayout { get; set; }

    public void Normalize(BattlePassOcrLayout sectionLayout)
    {
        if (!UseSection) OcrLayout ??= sectionLayout.Clone();
        OcrLayout?.Normalize();
    }

    public BattlePassPageSettings Clone() => new()
    {
        UseSection = UseSection,
        OcrLayout = OcrLayout?.Clone()
    };
}

internal sealed class BattlePassSectionSettings
{
    public bool UseShared { get; set; } = true;
    public int PageCount { get; set; } = 1;
    public BattlePassOcrLayout? OcrLayout { get; set; }
    public Dictionary<int, BattlePassPageSettings> Pages { get; set; } = [];

    public void Normalize(BattlePassOcrLayout shared)
    {
        PageCount = Math.Clamp(PageCount, 1, BattlePassPage.MaxPages);
        if (!UseShared) OcrLayout ??= shared.Clone();
        OcrLayout?.Normalize();
        Pages ??= [];
        foreach (var (number, page) in Pages.ToArray())
        {
            if (number is < 1 or > BattlePassPage.MaxPages || page is null)
                Pages.Remove(number);
            else
                page.Normalize(UseShared ? shared : OcrLayout!);
        }
    }

    public BattlePassSectionSettings Clone() => new()
    {
        UseShared = UseShared,
        PageCount = PageCount,
        OcrLayout = OcrLayout?.Clone(),
        Pages = Pages?.Where(entry => entry.Value is not null)
            .ToDictionary(entry => entry.Key, entry => entry.Value.Clone()) ?? []
    };
}

internal sealed class BattlePassSettings
{
    private const double LegacyTitleX = .135;
    private const double LegacyTitleWidth = .43;
    private const double LegacyProgressX = .885;
    private const double LegacyFirstRowY = .245;
    private const double LegacyRowStep = .137;

    public bool OverlayVisible { get; set; } = true;
    public bool ShowOnlyInGame { get; set; }
    public string? MonitorDeviceName { get; set; }
    public int Left { get; set; } = 24;
    public int Top { get; set; } = 160;
    public int Width { get; set; } = 360;
    public int Height { get; set; } = 470;
    public const string DefaultAccentColor = "#00E2ED";
    public string AccentColor { get; set; } = DefaultAccentColor;
    public int Opacity { get; set; } = 230;
    public int FontSize { get; set; } = 14;
    public bool OverlayCollapsed { get; set; }
    public bool ShowCompleted { get; set; }
    public bool ShowDaily { get; set; } = true;
    public bool ShowWeekly { get; set; } = true;
    public bool ShowSeasonal { get; set; } = true;
    public bool DailyCollapsed { get; set; }
    public bool WeeklyCollapsed { get; set; }
    public bool SeasonalCollapsed { get; set; }
    public BattlePassPage CapturePage { get; set; } = new(BattlePassSection.Daily, 1);
    public int SharedPageCount { get; set; } = 1;
    public BattlePassSectionSettings DailyScan { get; set; } = new();
    public BattlePassSectionSettings WeeklyScan { get; set; } = new() { UseShared = false, PageCount = 2 };
    public BattlePassSectionSettings SeasonalScan { get; set; } = new();
    public bool CardLayoutMigrationApplied { get; set; }
    public bool SaveDebugScreenshot { get; set; }
    public bool ShowTaskDescriptions { get; set; } = true;
    public bool OverlayEditingEnabled { get; set; }
    public double TitleX { get; set; } = LegacyTitleX;
    public double TitleWidth { get; set; } = LegacyTitleWidth;
    public double ProgressX { get; set; } = LegacyProgressX;
    public double FirstRowY { get; set; } = LegacyFirstRowY;
    public double RowStep { get; set; } = LegacyRowStep;
    public BattlePassOcrLayout? OcrLayout { get; set; }

    public void Normalize()
    {
        Left = Math.Max(0, Left);
        Top = Math.Max(0, Top);
        Width = Math.Clamp(Width, 220, 900);
        Height = Math.Clamp(Height, 92, 850);
        var hex = AccentColor?.Trim();
        if (hex?.StartsWith('#') == true) hex = hex[1..];
        AccentColor = hex is { Length: 6 } && hex.All(Uri.IsHexDigit)
            ? "#" + hex.ToUpperInvariant() : DefaultAccentColor;
        Opacity = Math.Clamp(Opacity, 40, 255);
        FontSize = Math.Clamp(FontSize, 9, 28);
        if (!ShowDaily && !ShowWeekly && !ShowSeasonal) ShowDaily = true;
        TitleX = Math.Clamp(TitleX, 0, .8);
        TitleWidth = Math.Clamp(TitleWidth, .1, 1 - TitleX);
        ProgressX = Math.Clamp(ProgressX, 0, .95);
        FirstRowY = Math.Clamp(FirstRowY, .05, .8);
        RowStep = Math.Clamp(RowStep, .05, .2);
        OcrLayout ??= CreateInitialOcrLayout();
        OcrLayout.Normalize();
        SharedPageCount = Math.Clamp(SharedPageCount, 1, BattlePassPage.MaxPages);
        DailyScan ??= new();
        WeeklyScan ??= new() { UseShared = false, PageCount = 2 };
        SeasonalScan ??= new();
        DailyScan.Normalize(OcrLayout);
        WeeklyScan.Normalize(OcrLayout);
        SeasonalScan.Normalize(OcrLayout);
        CapturePage = Enum.IsDefined(CapturePage.Section)
            ? new(CapturePage.Section, Math.Clamp(CapturePage.Number, 1, PageCount(CapturePage.Section)))
            : new(BattlePassSection.Daily, 1);
    }

    public BattlePassSectionSettings SectionSettings(BattlePassSection section) => section switch
    {
        BattlePassSection.Daily => DailyScan,
        BattlePassSection.Weekly => WeeklyScan,
        BattlePassSection.Seasonal => SeasonalScan,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public int PageCount(BattlePassSection section)
    {
        var scan = SectionSettings(section);
        return scan.UseShared ? SharedPageCount : scan.PageCount;
    }

    public bool ContainsPage(BattlePassPage page) =>
        Enum.IsDefined(page.Section) && page.Number >= 1 && page.Number <= PageCount(page.Section);

    public BattlePassOcrLayout GetOcrLayout(BattlePassSection? section)
    {
        var shared = OcrLayout ?? CreateInitialOcrLayout();
        var scan = section.HasValue ? SectionSettings(section.Value) : null;
        return scan is { UseShared: false, OcrLayout: not null } ? scan.OcrLayout : shared;
    }

    public BattlePassOcrLayout GetOcrLayout(BattlePassPage page) =>
        OwnPageLayout(page) ?? GetOcrLayout(page.Section);

    public BattlePassOcrLayout? OwnPageLayout(BattlePassPage page) =>
        SectionSettings(page.Section).Pages.TryGetValue(page.Number, out var settings) &&
        settings is { UseSection: false } ? settings.OcrLayout : null;

    public bool ContainsTask(BattlePassTask task) =>
        ContainsPage(task.Page) && (GetOcrLayout(task.Page).Tasks?.Any(zones => zones.Slot == task.Slot) ?? true);

    public BattlePassOcrLayout CreateInitialOcrLayout()
    {
        var hasLegacyCalibration = TitleX != LegacyTitleX || TitleWidth != LegacyTitleWidth ||
            ProgressX != LegacyProgressX || FirstRowY != LegacyFirstRowY ||
            Math.Abs(RowStep - LegacyRowStep) > 1e-9;
        return hasLegacyCalibration ? BattlePassOcrLayout.FromLegacy(this) : BattlePassDefaults.CreateSharedLayout();
    }

    public void ResetOverlayBounds()
    {
        Left = 24;
        Top = 160;
        Width = 360;
        Height = 470;
        OverlayCollapsed = false;
    }

    public BattlePassSettings Clone()
    {
        var copy = (BattlePassSettings)MemberwiseClone();
        copy.OcrLayout = OcrLayout?.Clone();
        copy.DailyScan = DailyScan?.Clone() ?? new();
        copy.WeeklyScan = WeeklyScan?.Clone() ?? new() { UseShared = false, PageCount = 2 };
        copy.SeasonalScan = SeasonalScan?.Clone() ?? new();
        return copy;
    }
}

internal sealed class BattlePassOcrZone
{
    public const double MinSize = .002;

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public BattlePassOcrZone() { }
    public BattlePassOcrZone(double x, double y, double width, double height) { X = x; Y = y; Width = width; Height = height; Normalize(); }
    public BattlePassOcrZone Clone() => new(X, Y, Width, Height);
    public void Normalize()
    {
        X = Math.Clamp(X, 0, 1 - MinSize);
        Y = Math.Clamp(Y, 0, 1 - MinSize);
        Width = Math.Clamp(Width, MinSize, Math.Max(MinSize, 1 - X));
        Height = Math.Clamp(Height, MinSize, Math.Max(MinSize, 1 - Y));
    }

    public Rectangle ToPixels(Rectangle image)
    {
        var bounds = new Rectangle(image.X + (int)(image.Width * X), image.Y + (int)(image.Height * Y),
            Math.Max(1, (int)(image.Width * Width)), Math.Max(1, (int)(image.Height * Height)));
        return Rectangle.Intersect(bounds, image);
    }
}

internal sealed class BattlePassOcrTaskZones
{
    public int Slot { get; set; }
    public BattlePassOcrZone Title { get; set; } = new();
    public BattlePassOcrZone Description { get; set; } = new();
    public BattlePassOcrZone Progress { get; set; } = new();
    public BattlePassOcrZone Experience { get; set; } = new();
    public BattlePassOcrZone Status { get; set; } = new();

    public (BattlePassOcrZone Zone, string Name, Color Color)[] Fields() =>
    [
        (Title, "Название", Color.Lime),
        (Description, "Описание", Color.Cyan),
        (Progress, "Прогресс", Color.Orange),
        (Experience, "XP", Color.MediumPurple),
        (Status, "Статус", Color.Red)
    ];

    public void Normalize()
    {
        Title ??= new();
        Description ??= new();
        Progress ??= new();
        Experience ??= new();
        Status ??= new();
        foreach (var (zone, _, _) in Fields()) zone.Normalize();
    }

    public BattlePassOcrTaskZones Clone() => new()
    {
        Slot = Slot,
        Title = Title.Clone(),
        Description = Description.Clone(),
        Progress = Progress.Clone(),
        Experience = Experience.Clone(),
        Status = Status.Clone()
    };
}

internal sealed class BattlePassOcrLayout
{
    // The base zones and row step are used to migrate existing settings.
    public BattlePassOcrZone Title { get; set; } = new(.1318354430379747, .2352370990237099, .43, .047);
    public BattlePassOcrZone Description { get; set; } = new(.135, .297, .46401898734177216, .06557880055788005);
    public BattlePassOcrZone Progress { get; set; } = new(.885, .29231520223152024, .06784810126582279, .03942119944211995);
    public BattlePassOcrZone Experience { get; set; } = new(.6344620253164557, .2619470013947001, .09, .035);
    public BattlePassOcrZone Status { get; set; } = new(.7820886075949367, .2605523012552301, .15, .035);
    public double RowStep { get; set; } = .137;
    public List<BattlePassOcrTaskZones>? Tasks { get; set; }

    public bool TryArrangeInLine(double lastTitleX, double lastTitleY)
    {
        if (Tasks is not { Count: > 1 } tasks) return false;

        var first = tasks[0];
        var dx = lastTitleX - first.Title.X;
        var dy = lastTitleY - first.Title.Y;
        if (Math.Abs(dx) >= Math.Abs(dy)) dy = 0;
        else dx = 0;

        var intervals = tasks.Count - 1;
        if (Math.Abs(dx) / intervals < first.Title.Width && Math.Abs(dy) / intervals < first.Title.Height)
            return false;

        foreach (var (zone, _, _) in first.Fields())
        {
            if (zone.X + dx < 0 || zone.X + dx + zone.Width > 1 ||
                zone.Y + dy < 0 || zone.Y + dy + zone.Height > 1)
                return false;
        }

        for (var index = 1; index < tasks.Count; index++)
        {
            var copy = first.Clone();
            copy.Slot = tasks[index].Slot;
            var fraction = index / (double)intervals;
            foreach (var (zone, _, _) in copy.Fields())
            {
                zone.X += dx * fraction;
                zone.Y += dy * fraction;
            }
            tasks[index] = copy;
        }
        return true;
    }

    public void Normalize()
    {
        Tasks = Tasks?.Where(task => task is not null && task.Slot >= 0)
            .DistinctBy(task => task.Slot).ToList();
        if (Tasks is not { Count: > 0 })
        {
            RowStep = Math.Clamp(RowStep, .05, .2);
            Tasks = Enumerable.Range(0, 5).Select(slot => new BattlePassOcrTaskZones
            {
                Slot = slot,
                Title = MigrateZone(Title, slot),
                Description = MigrateZone(Description, slot),
                Progress = MigrateZone(Progress, slot),
                Experience = MigrateZone(Experience, slot),
                Status = MigrateZone(Status, slot)
            }).ToList();
        }
        foreach (var task in Tasks) task.Normalize();
    }

    private BattlePassOcrZone MigrateZone(BattlePassOcrZone? zone, int slot)
    {
        zone ??= new();
        // Match the bounds used by the old scanner, including its bottom-edge clamp.
        var x = Math.Clamp(zone.X, 0, .95);
        var firstY = Math.Clamp(zone.Y, 0, .95);
        var y = Math.Clamp(firstY + slot * RowStep, 0, .95);
        var width = Math.Clamp(zone.Width, .02, 1 - x);
        var height = Math.Clamp(zone.Height, .02, 1 - firstY);
        return new(x, y, width, Math.Clamp(height, .02, 1 - y));
    }

    public BattlePassOcrLayout Clone() => new()
    {
        Title = Title?.Clone() ?? new(),
        Description = Description?.Clone() ?? new(),
        Progress = Progress?.Clone() ?? new(),
        Experience = Experience?.Clone() ?? new(),
        Status = Status?.Clone() ?? new(),
        RowStep = RowStep,
        Tasks = Tasks?.Where(task => task is not null).Select(task => task.Clone()).ToList()
    };

    public static BattlePassOcrLayout FromLegacy(BattlePassSettings settings) => new() { Title = new(settings.TitleX, settings.FirstRowY, settings.TitleWidth, .047), Description = new(settings.TitleX, settings.FirstRowY + .052, settings.TitleWidth, .06), Progress = new(settings.ProgressX, settings.FirstRowY + .025, .09, .045), Experience = new(.64, settings.FirstRowY + .003, .09, .035), Status = new(.79, settings.FirstRowY + .003, .15, .035), RowStep = settings.RowStep };
}

internal static class BattlePassDefaults
{
    private static readonly BattlePassSettings Template = LoadTemplate();

    public static BattlePassSettings CreateSettings() => Template.Clone();

    public static BattlePassOcrLayout CreateSharedLayout() => Template.OcrLayout!.Clone();

    private static BattlePassSettings LoadTemplate()
    {
        using var stream = typeof(BattlePassDefaults).Assembly.GetManifestResourceStream("DayZMapCompanion.BattlePassDefaults")
            ?? throw new InvalidOperationException("The default Battle Pass layout is missing.");
        var template = JsonSerializer.Deserialize<BattlePassSettings>(stream);
        if (template?.OcrLayout?.Tasks is not { Count: > 0 })
            throw new InvalidOperationException("The default Battle Pass layout has no task zones.");
        template.CardLayoutMigrationApplied = true;
        template.Normalize();
        return template;
    }
}

internal sealed class BattlePassStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly string snapshotPath;
    private readonly string settingsPath;
    private readonly string manualTasksPath;
    private readonly string debugPath;

    public BattlePassStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppIdentity.DataDirectoryName))
    {
    }

    internal BattlePassStore(string directory)
    {
        Directory.CreateDirectory(directory);
        snapshotPath = Path.Combine(directory, "battle-pass.json");
        settingsPath = Path.Combine(directory, "battle-pass-settings.json");
        manualTasksPath = Path.Combine(directory, "manual-tasks.json");
        debugPath = Path.Combine(directory, "battle-pass-debug.png");
    }

    public BattlePassSnapshot LoadSnapshot() => Load(snapshotPath, new BattlePassSnapshot());
    public BattlePassSettings LoadSettings()
    {
        var defaults = BattlePassDefaults.CreateSettings();
        var settings = Load(settingsPath, defaults);
        settings.Normalize();
        if (settings.CardLayoutMigrationApplied) return settings;

        // v0.9.2 replaces the old OCR zones once. The marker is saved with the new layout.
        var migrated = settings.Clone();
        migrated.OcrLayout = defaults.OcrLayout;
        migrated.SharedPageCount = defaults.SharedPageCount;
        migrated.DailyScan = defaults.DailyScan;
        migrated.WeeklyScan = defaults.WeeklyScan;
        migrated.SeasonalScan = defaults.SeasonalScan;
        migrated.CardLayoutMigrationApplied = true;
        migrated.Normalize();

        var backupPath = Path.ChangeExtension(settingsPath, "before-v0.9.2.json");
        if (File.Exists(backupPath))
            backupPath = Path.ChangeExtension(settingsPath, $"before-v0.9.2-{Guid.NewGuid():N}.json");
        try
        {
            Save(settingsPath, migrated, backupPath);
            return migrated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppRuntimeLog.Error("Could not migrate Battle Pass OCR settings", ex);
            return settings;
        }
    }

    public void SaveSnapshot(BattlePassSnapshot snapshot) => Save(snapshotPath, snapshot);
    public void SaveSettings(BattlePassSettings settings) { settings.Normalize(); Save(settingsPath, settings); }
    public List<ManualTask> LoadManualTasks()
    {
        var tasks = Load(manualTasksPath, new List<ManualTask>());
        foreach (var task in tasks) { task.Normalize(); task.IsEditing = false; }
        return tasks;
    }
    public void SaveManualTasks(IEnumerable<ManualTask> tasks)
    {
        var result = tasks.Select(task => { task.Normalize(); return task; }).ToList();
        Save(manualTasksPath, result);
    }
    public string? DebugScreenshotPath => File.Exists(debugPath) ? debugPath : null;
    public void SaveDebugScreenshot(System.Drawing.Bitmap bitmap)
    {
        bitmap.Save(debugPath, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static T Load<T>(string path, T fallback) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? fallback : fallback; }
        catch (Exception ex) { AppRuntimeLog.Error($"Could not load {Path.GetFileName(path)}", ex); return fallback; }
    }

    private static void Save<T>(string path, T value, string? backupPath = null)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        if (backupPath is null)
            File.Move(temp, path, true);
        else
            File.Replace(temp, path, backupPath);
    }
}
