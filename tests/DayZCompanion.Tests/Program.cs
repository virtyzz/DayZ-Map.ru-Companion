using System.Text.Json;
using System.Net;
using CrosshairMarker;

if (args.Length == 2 && args[0] == AppUpdater.ReadyArgument)
{
    if (int.TryParse(Environment.GetEnvironmentVariable("COMPANION_TEST_UPDATE_DELAY_MS"), out var restartDelay))
        Thread.Sleep(Math.Clamp(restartDelay, 0, 10000));
    AppUpdater.SignalRestartReady(args[1]);
    return 0;
}
if (args.Contains("/VERYSILENT"))
{
    if (int.TryParse(Environment.GetEnvironmentVariable("COMPANION_TEST_UPDATE_DELAY_MS"), out var installerDelay))
        Thread.Sleep(Math.Clamp(installerDelay, 0, 10000));
    return int.TryParse(Environment.GetEnvironmentVariable("COMPANION_TEST_INSTALL_EXIT"), out var updateFixtureExit) ? updateFixtureExit : 0;
}

if (args.Length > 0 && args[0] == PerformanceScheduledTask.SetupArgument)
    return PerformanceScheduledTask.Configure(args[1..]);
if (args.Length == 1 && args[0] == PerformanceScheduledTask.RemoveArgument)
    return PerformanceScheduledTask.RemoveForCurrentInstallation();
if (args.Length > 0 && args[0] == PerformanceWorker.Argument)
    return PerformanceWorker.Run(args[1..]);
if (args.Length == 2 && args[0] == "--diagnose-helper")
    return PerformanceHelperDiagnostics.Run(args[1]);
if (args.Length == 2 && args[0] == "--diagnose-helper-recovery")
    return PerformanceHelperDiagnostics.Run(args[1], verifyRecovery: true);
if (args.Length == 2 && args[0] == "--diagnose-performance")
    return PerformanceDiagnostics.RunAsync(args[1]).GetAwaiter().GetResult();
if (args.Length == 2 && args[0] == "--preview-performance")
    return PerformanceDiagnostics.Preview(args[1]);

var tests = new (string Name, Action Run)[]
{
    ("Windows startup registration and settings recovery", StartupTests.Run),
    ("OCR screenshot coordinates", OverlayWindowTests.OcrCoordinates),
    ("OCR screenshot under map overlay", OverlayWindowTests.OcrUnderMap),
    ("GPS optimization buffers and noise", GpsOptimizationTests.Buffers),
    ("GPS optimization live map delivery", () => GpsOptimizationTests.MapFeed().GetAwaiter().GetResult()),
    ("GPS optimization checkpoints", GpsOptimizationTests.Checkpoints),
    ("GPS optimization glyph cache", GpsOptimizationTests.Glyphs),
    ("GPS optimization persistent OCR", GpsOptimizationTests.Worker),
    ("GPS has no local HTTP endpoints", () => GpsOptimizationTests.NoLocalGps().GetAwaiter().GetResult()),
    ("Live layout anchors and layered window", OverlayWindowTests.LiveLayout),
    ("Radial wheel selection and persistence", OverlayWindowTests.WheelSettings),
    ("Radial wheel cloud delivery", WheelDeliveryTests.Run),
    ("GPS LBmaster clipboard and precise wheel marker", WheelDeliveryTests.ClipboardPosition),
    ("Radial wheel three preview modes", OverlayWindowTests.WheelPreview),
    ("Editor renders all tabs with and without a connected map", EditorRenderingTests.AllTabsRender),
    ("Editor maximization fits the monitor working area", EditorRenderingTests.MaximizedWindowFitsWorkingArea),
    ("Window capture region follows movement, resize and legacy migration", WindowCaptureTests.RegionGeometryAndMigration),
    ("Window capture rejects stale frames and respects cancellation", WindowCaptureTests.FreshnessAndCancellation),
    ("Window capture reads covered content and recovers after restore", WindowCaptureTests.CapturesCoveredWindowAndRecovers),
    ("Player position resolves server maps and preserves privacy", PlayerPositionSharingTests.MapResolutionAndPrivacy),
    ("Companion waits for a fresh sample before publishing a private position to others", PlayerPositionSharingTests.PrivateSamplesAreNotReusedWhenSwitchingToPublic),
    ("Companion remembers sharing profiles for each map", PlayerPositionSharingTests.SharedProfileSelectionsFollowTheMap),
    ("Player position requires a fresh confirmation for GPS jumps", PlayerPositionSharingTests.GpsJumpsRequireConfirmation),
    ("Player position acknowledgement releases bridge lock before notifying", PlayerPositionSharingTests.AcknowledgementReleasesBridgeLock),
    ("Updater cleanup removes completed attempts and preserves active handoff", UpdateTests.CleanupPreservesActiveAttempts),
    ("Updater verifies downloads and supports cancellation", UpdateTests.DownloadsAreVerified),
    ("Updater reads release digest and uses silent installation without reboot", UpdateTests.ReleaseMetadata),
    ("Updater window handles installation, failure and restart acknowledgement", UpdateTests.HostShowsUntilRestart),
    ("Quest and performance overlays recover topmost without changing focus or hidden state", OverlayWindowTests.RecoverTopmost),
    ("Performance overlay follows game window, occlusion and minimize state", OverlayWindowTests.PerformanceVisibilityFollowsGame),
    ("Crosshair and quest overlays follow the DayZ window", OverlayWindowTests.CrosshairAndQuestsFollowGame),
    ("Performance game-only preference defaults and round trips", PerformanceTests.GameOnlySettingRoundTrips),
    ("A2S rejects malformed and foreign responses", PerformanceTests.ParseRejectsWrongGameAndMalformedResponses),
    ("Steam query port matches game endpoint", PerformanceTests.SteamSelectsMatchingGamePort),
    ("UDP challenge exchange and timeout", PerformanceTests.UdpChallengeAndTimeout),
    ("UDP late reply resets the query socket", PerformanceTests.UdpLateReplyResetsSocket),
    ("UDP discards a duplicate after send and excludes challenge time", PerformanceTests.UdpDuplicateAfterSend),
    ("PresentMon v1 and v2 CSV both yield frames", PerformanceTests.PresentMonV1AndV2Csv),
    ("Network events match PID and bidirectional flow", PerformanceTests.ConnectionSelectionIsProcessSpecific),
    ("Overlay settings survive save and monitor changes", PerformanceTests.OverlaySettingsSurviveSaveAndMonitorChanges),
    ("Frame statistics retain stutters and isolate swap chains", PerformanceTests.FrameStatisticsHandleStuttersAndSwapChains),
    ("Jitter and graph expire missing or old samples", PerformanceTests.JitterAndGraphExpireOldSamples),
    ("Overlay alpha is independent and thresholds apply", PerformanceTests.OverlayAlphaAndThresholds),
    ("Helper IPC bounds messages and validates commands", PerformanceHelperTests.ProtocolIsBounded),
    ("Helper pipe authenticates both process endpoints", PerformanceHelperTests.PipeIdentifiesProcesses),
    ("Helper checkbox starts measurements and reverts after cancelled UAC", PerformanceHelperTests.CancelledElevationAllowsRetry),
    ("Persistent helper rejects writable installations", PerformanceHelperTests.TaskIdentityIsInstallationSpecific),
    ("merge удаляет дубликаты и обновляет UID", MergeDeduplicatesAndUpdates),
    ("replace сохраняет другие серверы", ReplacePreservesOtherServers),
    ("создаётся backup", CreatesBackup),
    ("очистка backup учитывает количество и возраст", BackupCleanupAppliesBothPolicies),
    ("проверка файла подтверждает чтение и запись", FileStatusChecksReadAndWrite),
    ("повреждённый JSON даёт понятную ошибку", CorruptJsonFailsClearly),
    ("некорректный импорт не меняет файл", InvalidImportLeavesFileUntouched),
    ("числовой uid принимается без преобразования", NumericUidIsAccepted),
    ("кириллица сохраняется в UTF-8 без unicode-экранирования", CyrillicIsWrittenAsUtf8),
    ("параллельные импорты не теряют метки", ConcurrentImportsPreserveMarkers),
    ("офлайн-выгрузка включает все серверы, а пакетная загрузка объединяет их", OfflineMarkerTransferPreservesServerBlocks),
    ("локальная загрузка блокируется при подключении или неизвестном состоянии", OfflineMarkerImportRequiresDisconnectedGame),
    ("некорректный ручной порт отклоняется", InvalidManualPortIsRejected),
    ("положение окна нормализуется для доступного экрана", WindowBoundsAreNormalized),
    ("CORS разрешает только точные Origin", CorsPolicyUsesExactOrigins),
    ("рестарт API требуется только при смене порта", SettingsRestartOnlyForPortChanges),
    ("размер окна хранится в настройках Companion", CompanionSettingsKeepWindowBounds),
    ("настройки Companion сохраняются и восстанавливаются", CompanionSettingsStoreRoundTrips),
    ("старые настройки событий не сбрасывают настройки Companion", LegacyEventSettingsAreIgnored),
    ("выбор портов соблюдает auto и manual режимы", PortSelectionHonorsModes),
    ("ошибка записи в каталог файла диагностируется", FileAccessProbeReportsWriteFailure),
    ("старая позиция окна переносится в настройки Companion", LegacyWindowBoundsAreMigrated),
    ("API проверяет Origin и PNA preflight", ApiChecksOriginAndPreflight),
    ("Battle Pass overlay accent persists and validates HEX", BattlePassAccentColor),
    ("Battle Pass settings normalise OCR layout", BattlePassSettingsNormalize),
    ("Battle Pass loads the calibrated defaults on a fresh install", BattlePassDefaultCardLayout),
    ("Battle Pass replaces legacy OCR zones once and keeps later customization", BattlePassLegacyPresetUpgrade),
    ("Battle Pass scan settings share or separate pages and zones by tab", BattlePassSectionSettingsRoundTrip),
    ("Battle Pass pages keep separate task counts and OCR zones", BattlePassPageLayoutsRoundTrip),
    ("Battle Pass snapshots preserve legacy pages and update each page independently", BattlePassSnapshotPagesAreIndependent),
    ("Battle Pass lays out repeated zones in a horizontal or vertical line", BattlePassArrangesTaskZones),
    ("Battle Pass OCR task zones migrate and retain independent positions", BattlePassOcrTaskZonesRoundTrip),
    ("Battle Pass scan hotkey is reset once", BattlePassScanHotkeyIsResetOnce),
    ("update reminder observes the 12-hour interval", UpdateReminderObservesInterval),
    ("Treasure OCR recognizes labeled coordinates", TreasureOcrRecognizesCoordinates),
    ("Treasure bridge sends coordinates", TreasureBridgeQueuesCoordinates),
    ("Player position OCR requires exactly X Y Z", PlayerPositionOcrIsStrict),
    ("Player position HUD keeps the first frame of the newest reading and confirms stops", PlayerPositionHudKeepsFirstFrame),
    ("Player position bridge keeps one pending update", PlayerPositionBridgeUpserts),
    ("Player position display settings survive storage and normalize", PlayerPositionDisplaySettings),
    ("Player position display changes refresh an acknowledged marker", PlayerPositionDisplayUpdates)
};

var failures = new List<string>();
var skipped = new List<string>();
if (args.Length == 2 && args[0] == "--filter")
    tests = tests.Where(test => test.Name.Contains(args[1], StringComparison.OrdinalIgnoreCase)).ToArray();
if (tests.Length == 0) throw new ArgumentException("No tests match the requested filter.");
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS: {test.Name}");
    }
    catch (TestSkippedException ex)
    {
        skipped.Add($"SKIP: {test.Name}: {ex.Message}");
    }
    catch (Exception ex)
    {
        failures.Add($"FAIL: {test.Name}: {ex.Message}");
    }
}

foreach (var failure in failures) Console.Error.WriteLine(failure);
foreach (var skip in skipped) Console.WriteLine(skip);
return failures.Count == 0 ? 0 : 1;

static void MergeDeduplicatesAndUpdates()
{
    using var fixture = new MarkersFixture("""
        [
          {"param1":"203.0.113.10:2302","param2":[{"uid":"a","value":"old"},{"uid":"a","value":"duplicate"},{"uid":"keep"}]},
          {"param1":"203.0.113.10:2302","param2":[{"uid":"discard"}]}
        ]
        """);

    var result = fixture.Service.Import(Request("203.0.113.10:2302", "merge", """[{"uid":"a","value":"new"},{"uid":"added"}]"""));
    var blocks = fixture.Service.ReadBlocks();
    Equal(1, blocks.Count, "дублирующий серверный блок не удалён");
    var markers = blocks[0].GetProperty("param2").EnumerateArray().ToList();
    Equal(3, markers.Count, "неверное число меток после merge");
    Equal("new", markers.Single(marker => marker.GetProperty("uid").GetString() == "a").GetProperty("value").GetString(), "метка не обновлена");
    Equal(2, result.Imported, "неверно посчитаны импортированные метки");
    Equal(1, result.Updated, "неверно посчитаны обновлённые метки");
}

static void LegacyEventSettingsAreIgnored()
{
    using var fixture = new MarkersFixture("[]");
    var store = new DayZCompanionSettingsStore(fixture.DirectoryPath);
    File.WriteAllText(store.SettingsPath, JsonSerializer.Serialize(new
    {
        PrivateMarkersPath = fixture.Path,
        AutoPort = false,
        Port = 49965,
        BackupLimit = 7,
        BackupMaxAgeDays = 120,
        EventNotifications = new { Enabled = true, DeviceTokenProtected = "legacy-token", TopLeftZone = new { X = .04 } }
    }));
    var settings = store.Load();
    Equal(fixture.Path, settings.PrivateMarkersPath, "путь к меткам сброшен");
    True(!settings.AutoPort, "режим порта сброшен");
    Equal(49965, settings.Port, "порт сброшен");
    Equal(7, settings.BackupLimit, "число резервных копий сброшено");
    Equal(120, settings.BackupMaxAgeDays, "срок хранения сброшен");
    store.Save(settings);
    using var saved = JsonDocument.Parse(File.ReadAllText(store.SettingsPath));
    True(!saved.RootElement.TryGetProperty("EventNotifications", out _), "настройки событий сохранены повторно");
    Equal(fixture.Path, store.Load().PrivateMarkersPath, "повторная загрузка потеряла путь");
}

static void ReplacePreservesOtherServers()
{
    using var fixture = new MarkersFixture("""
        [
          {"param1":"one.example:2302","param2":[{"uid":"old"}]},
          {"param1":"two.example:2302","param2":[{"uid":"other"}]}
        ]
        """);

    fixture.Service.Import(Request("one.example:2302", "replace", """[{"uid":"replacement"}]"""));
    var blocks = fixture.Service.ReadBlocks();
    Equal("replacement", blocks.Single(block => block.GetProperty("param1").GetString() == "one.example:2302").GetProperty("param2")[0].GetProperty("uid").GetString(), "replace не заменил метки сервера");
    Equal("other", blocks.Single(block => block.GetProperty("param1").GetString() == "two.example:2302").GetProperty("param2")[0].GetProperty("uid").GetString(), "replace затронул другой сервер");
}

static void CreatesBackup()
{
    using var fixture = new MarkersFixture("[]");
    var result = fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":"one"}]"""));
    True(File.Exists(result.Backup), "backup не создан");
    True(File.ReadAllText(result.Backup).Trim() == "[]", "backup не содержит исходный файл");
    var checkedBeforeWrite = false;
    fixture.Service.Restore(result.Backup, () => checkedBeforeWrite = true);
    True(checkedBeforeWrite && fixture.Service.ReadBlocks().Count == 0, "backup не восстановлен");
    True(fixture.Service.GetBackups().Count == 2, "нет копии перед восстановлением");
}

static void BackupCleanupAppliesBothPolicies()
{
    using var fixture = new MarkersFixture("[]", backupLimit: 2, backupMaxAgeDays: 1);
    var oldBackup = System.IO.Path.Combine(fixture.DirectoryPath, "PrivateMarkers.json.20000101000000000.bak");
    File.WriteAllText(oldBackup, "[]");
    File.SetLastWriteTimeUtc(oldBackup, DateTime.UtcNow.AddDays(-2));

    fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":"one"}]"""));
    fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":"two"}]"""));
    fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":"three"}]"""));

    var backups = fixture.Service.GetBackups();
    Equal(2, backups.Count, "очистка по количеству backup не сработала");
    True(backups.All(backup => backup.LastWriteTime.ToUniversalTime() >= DateTime.UtcNow.AddDays(-1)), "очистка backup по возрасту не сработала");
}

static void FileStatusChecksReadAndWrite()
{
    using var fixture = new MarkersFixture("[]");
    var status = fixture.Service.GetFileStatus(out _);
    Equal(fixture.Path, status.Path, "проверка вернула другой файл");
    True(status.Writable, "доступный тестовый файл не отмечен доступным для записи");
    True(status.Error is null, "для доступного файла вернулась ошибка");
}

static void CorruptJsonFailsClearly()
{
    using var fixture = new MarkersFixture("{ not json");
    var error = Throws<DayZCompanionException>(() => fixture.Service.ReadBlocks());
    True(error.Message.Contains("некорректный JSON", StringComparison.OrdinalIgnoreCase), "ошибка повреждённого файла непонятна");
}

static void InvalidImportLeavesFileUntouched()
{
    const string initial = """[{"param1":"server.example:2302","param2":[]}]""";
    using var fixture = new MarkersFixture(initial);
    var request = Request("server.example:2302", "merge", """[{"uid":"same"},{"uid":"same"}]""");
    _ = Throws<DayZCompanionException>(() => fixture.Service.Import(request));
    Equal(initial, File.ReadAllText(fixture.Path), "некорректный импорт изменил исходный файл");
}

static void NumericUidIsAccepted()
{
    using var fixture = new MarkersFixture("[]");
    fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":42,"title":"numeric"}]"""));
    var marker = fixture.Service.ReadBlocks().Single().GetProperty("param2")[0];
    Equal(42, marker.GetProperty("uid").GetInt32(), "числовой uid был изменён");
}

static void CyrillicIsWrittenAsUtf8()
{
    using var fixture = new MarkersFixture("[]");
    fixture.Service.Import(Request("server.example:2302", "replace", """[{"uid":"cyrillic","name":"Зенит (хелик)"}]"""));
    var json = File.ReadAllText(fixture.Path);
    True(json.Contains("Зенит (хелик)", StringComparison.Ordinal), "кириллица не записана в UTF-8");
    True(!json.Contains("\\u0417", StringComparison.Ordinal), "кириллица записана как unicode escape");
}

static void ConcurrentImportsPreserveMarkers()
{
    using var fixture = new MarkersFixture("[]");
    Parallel.For(0, 12, index =>
    {
        fixture.Service.Import(Request("server.example:2302", "merge", $$"""[{"uid":"parallel-{{index}}"}]"""));
    });
    var markers = fixture.Service.ReadBlocks().Single().GetProperty("param2").EnumerateArray().ToList();
    Equal(12, markers.Count, "часть параллельных импортов потеряна");
}

static void OfflineMarkerTransferPreservesServerBlocks()
{
    using var source = new MarkersFixture("""
        [
          {"param1":"one.example:2302","param2":[{"uid":"same","name":"Новая метка"}]},
          {"param1":"two.example:2302","param2":[{"uid":"same","name":"Другой сервер"}]},
          {"param1":"empty.example:2302","param2":[]}
        ]
        """);
    using var target = new MarkersFixture("""
        [
          {"param1":"one.example:2302","param2":[{"uid":"same","name":"Old"},{"uid":"keep"}]},
          {"param1":"untouched.example:2302","param2":[{"uid":"other"}]}
        ]
        """);
    using var connected = JsonDocument.Parse(source.Service.BuildExport("two.example:2302"));
    Equal(1, connected.RootElement.GetArrayLength(), "выгрузка подключённого сервера включает другие серверы");

    var exportPath = System.IO.Path.Combine(source.DirectoryPath, "DayZ-Markers.json");
    File.WriteAllText(exportPath, source.Service.BuildExport(null));
    var requests = DayZMarkersService.ReadImportRequests(exportPath);
    Equal(2, requests.Count, "пакет включает пустые серверы или теряет метки");

    var before = File.ReadAllText(target.Path);
    _ = Throws<DayZCompanionException>(() =>
        target.Service.ImportBatch(requests, () => throw new DayZCompanionException("Подключение восстановлено.")));
    Equal(before, File.ReadAllText(target.Path), "блокировка перед записью оставила частичный импорт");
    Equal(0, target.Service.GetBackups().Count, "отменённая загрузка оставила резервную копию");

    var result = target.Service.ImportBatch(requests);
    Equal(2, result.Imported, "пакет загрузил не все метки");
    Equal(1, result.Updated, "совпадающий UID не обновлён");
    Equal(1, target.Service.GetBackups().Count, "создано больше одной резервной копии");
    var blocks = target.Service.ReadBlocks();
    Equal(3, blocks.Count, "серверы потерялись или добавился пустой сервер");
    var first = DayZMarkersService.GetMarkers(blocks.Single(block => DayZMarkersService.IsServerBlock(block, "one.example:2302")));
    Equal(2, first.Count, "исчезла метка, которой не было в импорте");
    Equal("Новая метка", first[0].GetProperty("name").GetString(), "метка с совпадающим UID не заменена");
}

static void OfflineMarkerImportRequiresDisconnectedGame()
{
    var now = DateTimeOffset.UtcNow;
    var disconnected = new PerformanceSnapshot(Running: true, ConnectionMeasuredAt: now.AddSeconds(-1));
    var connected = disconnected with { Server = "one.example:2302" };
    True(DayZMarkersService.GetOfflineImportBlockReason(true, false, connected, now) is not null, "разрешена запись на сервере");
    True(DayZMarkersService.GetOfflineImportBlockReason(true, false, disconnected, now) is null, "запись в меню заблокирована");
    True(DayZMarkersService.GetOfflineImportBlockReason(true, true, disconnected, now) is not null, "проигнорирован запрет при запущенной игре");
    True(DayZMarkersService.GetOfflineImportBlockReason(true, false, new(), now) is not null, "нет измерений, но запись доступна");
    True(DayZMarkersService.GetOfflineImportBlockReason(true, false, disconnected with { ConnectionMeasuredAt = now.AddSeconds(-20) }, now) is not null, "устаревшая проверка разрешила запись");
    True(DayZMarkersService.GetOfflineImportBlockReason(false, true, connected, now) is null, "закрытая игра не позволяет загрузить метки");
}

static void InvalidManualPortIsRejected()
{
    using var server = new DayZCompanionServer(new DayZCompanionSettings { AutoPort = false, Port = 70000 });
    server.Start();
    True(!server.Port.HasValue, "некорректный ручной порт был использован");
    True(server.Status.Contains("1–65535", StringComparison.Ordinal), "ошибка ручного порта непонятна");
}

static void WindowBoundsAreNormalized()
{
    var first = new System.Drawing.Rectangle(0, 0, 1920, 1080);
    var second = new System.Drawing.Rectangle(1920, 0, 1280, 1024);
    var normalized = EditorWindowPlacement.Normalize(
        new EditorWindowBounds { Left = 9000, Top = -500, Width = 20000, Height = 10 },
        first,
        [first, second]);
    True(first.Contains(normalized), "окно вне доступной рабочей области");
    Equal(1920, normalized.Width, "ширина окна не ограничена экраном");
    Equal(700, normalized.Height, "минимальная высота окна не восстановлена");
}

static void CorsPolicyUsesExactOrigins()
{
    True(DayZCorsPolicy.TryCreate("https://dayz-map.ru", false, true, out var production), "основной Origin отклонён");
    Equal("https://dayz-map.ru", production!.Origin, "Origin не отражён точно");
    Equal("GET, POST, OPTIONS", production.Methods, "неверные разрешённые методы");
    True(production.AllowPrivateNetwork, "PNA не отражён в политике");
    True(!DayZCorsPolicy.TryCreate("https://evil.dayz-map.ru", false, false, out _), "частично совпадающий Origin разрешён");
    True(!DayZCorsPolicy.TryCreate("http://localhost:8000", false, false, out _), "dev Origin разрешён без режима разработки");
    True(DayZCorsPolicy.TryCreate("http://localhost:8000", true, false, out var development) && !development!.AllowPrivateNetwork, "dev Origin не обрабатывается корректно");
}

static void SettingsRestartOnlyForPortChanges()
{
    var current = new DayZCompanionSettings { AutoPort = true, Port = 49950, BackupLimit = 20 };
    var backupChanged = new DayZCompanionSettings { AutoPort = true, Port = 49950, BackupLimit = 5 };
    var portChanged = new DayZCompanionSettings { AutoPort = false, Port = 49960, BackupLimit = 20 };
    True(!current.RequiresHttpRestart(backupChanged), "изменение политики backup перезапускает API");
    True(current.RequiresHttpRestart(portChanged), "смена режима/порта не перезапускает API");
    current.CopyFrom(backupChanged);
    Equal(5, current.BackupLimit, "настройка backup не применена без рестарта");
}

static void CompanionSettingsKeepWindowBounds()
{
    var source = new DayZCompanionSettings
    {
        EditorWindowBounds = new EditorWindowBounds { Left = 10, Top = 20, Width = 1240, Height = 780 }
    };
    var target = new DayZCompanionSettings();
    target.CopyFrom(source);
    True(target.EditorWindowBounds is not null, "координаты окна не скопированы в настройки Companion");
    Equal(1240, target.EditorWindowBounds!.Width, "ширина окна потеряна при сохранении настроек");
}

static void CompanionSettingsStoreRoundTrips()
{
    var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Crosslay-DayZSettings-" + Guid.NewGuid().ToString("N"));
    try
    {
        var store = new DayZCompanionSettingsStore(directory);
        store.Save(new DayZCompanionSettings
        {
            PrivateMarkersPath = System.IO.Path.Combine(directory, "PrivateMarkers.json"),
            AutoPort = false,
            Port = 49980,
            AllowDevelopmentOrigin = true,
            BackupLimit = 7,
            Performance = new PerformanceSettings { Enabled = true, ShowOverlay = false, QueryPort = 2207 },
            EditorWindowBounds = new EditorWindowBounds { Left = 1, Top = 2, Width = 1200, Height = 800 }
        });
        var loaded = store.Load();
        Equal(49980, loaded.Port, "ручной порт не восстановлен");
        True(loaded.AllowDevelopmentOrigin, "dev Origin не восстановлен");
        Equal(7, loaded.BackupLimit, "лимит backup не восстановлен");
        True(loaded.Performance.Enabled && !loaded.Performance.ShowOverlay, "переключатели Пинг и FPS не восстановлены");
        Equal(2207, loaded.Performance.QueryPort, "query-порт не восстановлен");
        Equal(1200, loaded.EditorWindowBounds!.Width, "размер окна не восстановлен");

        File.WriteAllText(store.SettingsPath, "{ broken");
        var fallback = store.Load();
        True(fallback.AutoPort, "повреждённые настройки не заменены безопасными значениями");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}

static void PortSelectionHonorsModes()
{
    var automatic = new DayZCompanionSettings { AutoPort = true };
    Equal(49952, DayZPortSelection.FirstAvailable(automatic, port => port == 49952), "auto режим не выбрал первый свободный порт");
    Equal(49950, DayZPortSelection.Candidates(automatic).First(), "auto режим начинается не с 49950");
    Equal(49999, DayZPortSelection.Candidates(automatic).Last(), "auto режим заканчивается не на 49999");

    var manual = new DayZCompanionSettings { AutoPort = false, Port = 2302 };
    Equal(2302, DayZPortSelection.FirstAvailable(manual, port => port == 2302), "ручной порт не выбран");
    True(DayZPortSelection.FirstAvailable(manual, _ => false) is null, "занятый ручной порт заменён автоматически");
    Equal(1, DayZPortSelection.Candidates(manual).Count(), "ручной режим пробует больше одного порта");
}

static void FileAccessProbeReportsWriteFailure()
{
    var result = DayZFileAccessProbe.Probe(
        System.IO.Path.GetTempPath(),
        _ => throw new UnauthorizedAccessException("access denied"),
        _ => { });
    True(!result.Writable, "ошибка записи не обнаружена");
    True(result.Error?.Contains("Нет доступа для записи", StringComparison.Ordinal) == true, "ошибка записи сформулирована непонятно");
}

static void LegacyWindowBoundsAreMigrated()
{
    var config = new AppConfig { EditorWindowBounds = new EditorWindowBounds { Left = 100, Top = 200, Width = 1200, Height = 800 } };
    var settings = new DayZCompanionSettings();
    True(DayZSettingsMigration.ApplyLegacyWindowBounds(config, settings), "старая позиция окна не перенесена");
    Equal(100, settings.EditorWindowBounds!.Left, "координата окна перенесена неверно");
    True(!DayZSettingsMigration.ApplyLegacyWindowBounds(config, settings), "миграция повторно перезаписала отдельные настройки Companion");
}

static void ApiChecksOriginAndPreflight()
{
    using var server = new DayZCompanionServer(new DayZCompanionSettings { AutoPort = true });
    server.Start();
    if (!server.Port.HasValue) throw new TestSkippedException("среда не разрешает привязку к 127.0.0.1: " + server.Status);
    var port = server.Port.GetValueOrDefault();

    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    var url = $"http://127.0.0.1:{port}/api/v1/health";
    var blocked = client.GetAsync(url).GetAwaiter().GetResult();
    Equal(HttpStatusCode.Forbidden, blocked.StatusCode, "запрос без Origin не был запрещён");

    using var healthRequest = new HttpRequestMessage(HttpMethod.Get, url);
    healthRequest.Headers.Add("Origin", "https://dayz-map.ru");
    var health = client.Send(healthRequest);
    Equal(HttpStatusCode.OK, health.StatusCode, "разрешённый Origin не получил health");
    Equal("https://dayz-map.ru", health.Headers.GetValues("Access-Control-Allow-Origin").Single(), "CORS вернул неверный Origin");

    using var optionsRequest = new HttpRequestMessage(HttpMethod.Options, url);
    optionsRequest.Headers.Add("Origin", "https://www.dayz-map.ru");
    optionsRequest.Headers.Add("Access-Control-Request-Private-Network", "true");
    var options = client.Send(optionsRequest);
    Equal(HttpStatusCode.NoContent, options.StatusCode, "PNA preflight не вернул 204");
    Equal("true", options.Headers.GetValues("Access-Control-Allow-Private-Network").Single(), "PNA заголовок не выдан");
}

static ImportRequest Request(string server, string mode, string markers)
{
    using var document = JsonDocument.Parse(markers);
    return new ImportRequest(server, mode, document.RootElement.EnumerateArray().Select(marker => marker.Clone()).ToList());
}

static void BattlePassAccentColor()
{
    var directory = Path.Combine(Path.GetTempPath(), "companion-accent-" + Guid.NewGuid().ToString("N"));
    try
    {
        var store = new BattlePassStore(directory);
        var settings = store.LoadSettings();
        Equal("#00E2ED", settings.AccentColor, "Default accent");
        settings.AccentColor = " 9a41Ff ";
        store.SaveSettings(settings);
        Equal("#9A41FF", store.LoadSettings().Clone().AccentColor, "Custom accent lost");
        foreach (var invalid in new[] { "#ZZZZZZ", "#123", "##123456", "", "#12345678" })
        {
            settings.AccentColor = invalid;
            settings.Normalize();
            Equal("#00E2ED", settings.AccentColor, "Invalid accent accepted");
        }
    }
    finally { Directory.Delete(directory, true); }
}

static void BattlePassSettingsNormalize()
{
    var settings = new BattlePassSettings { TitleX = -1, TitleWidth = 5, ProgressX = 8, FirstRowY = -4, RowStep = 2, Width = 1, ShowDaily = false, ShowWeekly = false };
    settings.Normalize();
    Equal(0d, settings.TitleX, "TitleX должен быть ограничен");
    True(settings.TitleWidth <= 1, "ширина OCR-зоны не должна выходить за экран");
    True(settings.ProgressX <= .95, "ProgressX должен быть ограничен");
    True(settings.ShowDaily || settings.ShowWeekly || settings.ShowSeasonal, "должен остаться хотя бы один тип задач");
}

static void BattlePassDefaultCardLayout()
{
    var directory = Path.Combine(Path.GetTempPath(), "companion-battle-pass-" + Guid.NewGuid().ToString("N"));
    var settingsFile = Path.Combine(directory, "battle-pass-settings.json");
    try
    {
        var store = new BattlePassStore(directory);
        var settings = store.LoadSettings();
        Equal(1, settings.PageCount(BattlePassSection.Daily), "the daily tab must have one page");
        Equal(2, settings.PageCount(BattlePassSection.Weekly), "the weekly tab must have two pages");
        Equal(2, settings.PageCount(BattlePassSection.Seasonal), "the seasonal tab must have two pages");
        var daily = settings.GetOcrLayout(new BattlePassPage(BattlePassSection.Daily, 1));
        var weekly1 = settings.GetOcrLayout(new BattlePassPage(BattlePassSection.Weekly, 1));
        var weekly2 = settings.GetOcrLayout(new BattlePassPage(BattlePassSection.Weekly, 2));
        var seasonal1 = settings.GetOcrLayout(new BattlePassPage(BattlePassSection.Seasonal, 1));
        var seasonal2 = settings.GetOcrLayout(new BattlePassPage(BattlePassSection.Seasonal, 2));
        Equal(5, daily.Tasks!.Count, "the daily page must have five cards");
        Equal(5, weekly1.Tasks!.Count, "weekly page one must have five cards");
        Equal(5, weekly2.Tasks!.Count, "weekly page two must have five cards");
        Equal(4, seasonal1.Tasks!.Count, "seasonal page one must have four cards");
        Equal(2, seasonal2.Tasks!.Count, "seasonal page two must have two cards");
        Equal(daily.Tasks[4].Title.X, weekly2.Tasks[4].Title.X, "weekly titles must match the calibrated daily positions");

        var screenshot = new System.Drawing.Rectangle(0, 0, 2559, 1439);
        foreach (var task in daily.Tasks)
        {
            var card = new System.Drawing.Rectangle(74 + task.Slot * 487, 387, 464, 853);
            foreach (var (zone, name, _) in task.Fields())
                True(card.Contains(zone.ToPixels(screenshot)), $"zone {name} extends outside daily card {task.Slot + 1}");
            Equal(daily.Tasks[0].Title.Y, task.Title.Y, "titles must be aligned horizontally");
        }
        True(daily.Tasks[2].Title.ToPixels(screenshot).Bottom > 464, "the title crop must include its second line");
        Equal(323, seasonal1.Tasks[0].Title.ToPixels(screenshot).X, "the first seasonal card lost its calibrated position");
        Equal(809, seasonal2.Tasks[0].Title.ToPixels(screenshot).X, "seasonal page two must start near the center");
        Equal(1298, seasonal2.Tasks[1].Title.ToPixels(screenshot).X, "the second card on seasonal page two moved");

        seasonal2.Tasks.RemoveAt(1);
        Equal(2, store.LoadSettings().GetOcrLayout(new BattlePassPage(BattlePassSection.Seasonal, 2)).Tasks!.Count,
            "editing a new profile changed the built-in layout");
        store.SaveSettings(settings);
        Equal(1, store.LoadSettings().GetOcrLayout(new BattlePassPage(BattlePassSection.Seasonal, 2)).Tasks!.Count,
            "the migration reset edits made to a fresh profile");
        Equal(1, Directory.GetFiles(directory).Length, "a fresh profile triggered the migration backup");
    }
    finally
    {
        File.Delete(settingsFile);
        Directory.Delete(directory);
    }
}

static void BattlePassLegacyPresetUpgrade()
{
    foreach (var converted in new[] { false, true })
    {
        var directory = Path.Combine(Path.GetTempPath(), "companion-battle-pass-" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(directory, "battle-pass-settings.json");
        var backupFile = Path.Combine(directory, "battle-pass-settings.before-v0.9.2.json");
        try
        {
            var store = new BattlePassStore(directory);
            var saved = new BattlePassSettings
            {
                Left = 120, Top = 204, Width = 480, Height = 395, Opacity = 161, FontSize = 19,
                FirstRowY = .3, RowStep = .125, CapturePage = new(BattlePassSection.Weekly, 2)
            };
            var expected = store.LoadSettings();
            saved.OcrLayout = BattlePassOcrLayout.FromLegacy(saved);
            // Cover both an older save and a preview build with independent zones.
            if (converted)
            {
                saved.SharedPageCount = 3;
                saved.SeasonalScan.Pages[2] = new() { UseSection = false };
                saved.Normalize();
                saved.OcrLayout.Tasks![0].Title.X = .28;
                saved.WeeklyScan.OcrLayout!.Tasks![0].Title.Y = .33;
            }
            var originalJson = JsonSerializer.Serialize(saved);
            File.WriteAllText(settingsFile, originalJson);
            var upgraded = store.LoadSettings();
            foreach (var section in Enum.GetValues<BattlePassSection>())
            {
                Equal(expected.PageCount(section), upgraded.PageCount(section), "the preset page count did not migrate");
                for (var number = 1; number <= expected.PageCount(section); number++)
                {
                    var page = new BattlePassPage(section, number);
                    Equal(JsonSerializer.Serialize(expected.GetOcrLayout(page)), JsonSerializer.Serialize(upgraded.GetOcrLayout(page)),
                        $"the calibrated preset was not applied to {page}");
                }
            }
            Equal((120, 204, 480, 395, 161, 19), (upgraded.Left, upgraded.Top, upgraded.Width, upgraded.Height, upgraded.Opacity, upgraded.FontSize),
                "the OCR migration changed overlay appearance");
            Equal(saved.CapturePage, upgraded.CapturePage, "the migration changed a valid hotkey target");
            Equal(originalJson, File.ReadAllText(backupFile), "the original calibration was not backed up");
            True(JsonSerializer.Deserialize<BattlePassSettings>(File.ReadAllText(settingsFile))!.CardLayoutMigrationApplied,
                "the migration marker was not written on the first load");

            upgraded.OcrLayout!.Tasks![0].Title.X = .28;
            upgraded.WeeklyScan.PageCount = 3;
            upgraded.SeasonalScan.Pages[2].OcrLayout!.Tasks![0].Title.X = .3;
            store.SaveSettings(upgraded);
            var reloaded = new BattlePassStore(directory).LoadSettings();
            Equal(.28, reloaded.OcrLayout!.Tasks![0].Title.X, "the migration reset shared zone edits");
            Equal(3, reloaded.PageCount(BattlePassSection.Weekly), "the migration reset section edits");
            Equal(.3, reloaded.GetOcrLayout(new BattlePassPage(BattlePassSection.Seasonal, 2)).Tasks![0].Title.X,
                "the migration reset page-specific edits");
            Equal(originalJson, File.ReadAllText(backupFile), "a later load replaced the backup");
            Equal(2, Directory.GetFiles(directory).Length, "the migration ran again");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

static void BattlePassSectionSettingsRoundTrip()
{
    var settings = JsonSerializer.Deserialize<BattlePassSettings>("""{ "CapturePage": "WeeklyPage2" }""")!;
    settings.Normalize();
    Equal(new BattlePassPage(BattlePassSection.Weekly, 2), settings.CapturePage, "the legacy capture target was lost");
    Equal(1, settings.PageCount(BattlePassSection.Daily), "daily page default changed");
    Equal(2, settings.PageCount(BattlePassSection.Weekly), "weekly page default changed");
    Equal(1, settings.PageCount(BattlePassSection.Seasonal), "seasonal page default changed");

    settings.SharedPageCount = 3;
    settings.WeeklyScan.PageCount = 4;
    settings.WeeklyScan.OcrLayout!.Tasks!.RemoveAt(4);
    settings.SeasonalScan.UseShared = false;
    settings.SeasonalScan.PageCount = 1;
    settings.Normalize();
    settings.SeasonalScan.OcrLayout!.Tasks!.RemoveRange(1, 4);

    var copy = settings.Clone();
    copy.WeeklyScan.OcrLayout!.Tasks![0].Title.X = .5;
    True(settings.WeeklyScan.OcrLayout!.Tasks![0].Title.X < .1, "cloning shared mutable category zones");
    var restored = JsonSerializer.Deserialize<BattlePassSettings>(JsonSerializer.Serialize(settings))!;
    restored.Normalize();
    Equal(3, restored.PageCount(BattlePassSection.Daily), "shared page count did not persist");
    Equal(4, restored.PageCount(BattlePassSection.Weekly), "separate page count did not persist");
    Equal(5, restored.GetOcrLayout(BattlePassSection.Daily).Tasks!.Count, "separate task changes affected shared zones");
    Equal(4, restored.GetOcrLayout(BattlePassSection.Weekly).Tasks!.Count, "weekly task count did not persist");
    Equal(1, restored.GetOcrLayout(BattlePassSection.Seasonal).Tasks!.Count, "seasonal task count did not persist");
    True(!restored.ContainsPage(new(BattlePassSection.Seasonal, 2)), "a disabled seasonal page stayed scannable");

    restored.CapturePage = new(BattlePassSection.Weekly, 4);
    restored.WeeklyScan.UseShared = restored.SeasonalScan.UseShared = true;
    restored.Normalize();
    foreach (var section in Enum.GetValues<BattlePassSection>())
    {
        Equal(3, restored.PageCount(section), "the shared count was not applied");
        True(ReferenceEquals(restored.OcrLayout, restored.GetOcrLayout(section)), "the shared layout was not applied");
    }
    Equal(new BattlePassPage(BattlePassSection.Weekly, 3), restored.CapturePage, "the hotkey still targeted a disabled page");
    restored.WeeklyScan.UseShared = false;
    restored.Normalize();
    Equal(4, restored.GetOcrLayout(BattlePassSection.Weekly).Tasks!.Count, "re-enabling separate settings lost the layout");
}

static void BattlePassPageLayoutsRoundTrip()
{
    var settings = new BattlePassSettings();
    settings.SeasonalScan.UseShared = false;
    settings.SeasonalScan.PageCount = 2;
    settings.SeasonalScan.Pages[1] = new() { UseSection = false };
    settings.SeasonalScan.Pages[2] = new() { UseSection = false };
    settings.Normalize();

    var page1 = new BattlePassPage(BattlePassSection.Seasonal, 1);
    var page2 = new BattlePassPage(BattlePassSection.Seasonal, 2);
    settings.GetOcrLayout(page1).Tasks!.RemoveAt(4);
    settings.GetOcrLayout(page2).Tasks!.RemoveRange(2, 3);
    settings.GetOcrLayout(page2).Tasks![0].Title.X = .25;
    var task1 = new BattlePassTask { Page = page1, Slot = 3 };
    var task2 = new BattlePassTask { Page = page2, Slot = 3 };
    True(settings.ContainsTask(task1) && !settings.ContainsTask(task2), "task visibility ignored the individual page layout");

    var copy = settings.Clone();
    copy.GetOcrLayout(page2).Tasks![0].Title.X = .5;
    var restored = JsonSerializer.Deserialize<BattlePassSettings>(JsonSerializer.Serialize(settings))!;
    restored.Normalize();
    Equal(4, restored.GetOcrLayout(page1).Tasks!.Count, "the first seasonal page lost its count");
    Equal(2, restored.GetOcrLayout(page2).Tasks!.Count, "the second seasonal page lost its count");
    Equal(.25, restored.GetOcrLayout(page2).Tasks![0].Title.X, "the second seasonal page lost its independent zones");
    Equal(5, restored.GetOcrLayout(BattlePassSection.Seasonal).Tasks!.Count, "page changes modified the tab's defaults");
    Equal(5, restored.GetOcrLayout(new BattlePassPage(BattlePassSection.Daily, 1)).Tasks!.Count, "page changes affected another tab");

    restored.SeasonalScan.Pages[2].UseSection = true;
    restored.Normalize();
    True(ReferenceEquals(restored.GetOcrLayout(BattlePassSection.Seasonal), restored.GetOcrLayout(page2)),
        "inheritance did not restore the tab layout");
    restored.SeasonalScan.PageCount = 1;
    restored.Normalize();
    True(!restored.ContainsPage(page2), "the removed page remains scannable");
    restored.SeasonalScan.PageCount = 2;
    restored.SeasonalScan.Pages[2].UseSection = false;
    restored.Normalize();
    Equal(2, restored.GetOcrLayout(page2).Tasks!.Count, "returning to separate settings lost the old layout");
}

static void BattlePassSnapshotPagesAreIndependent()
{
    var snapshot = JsonSerializer.Deserialize<BattlePassSnapshot>("""
        { "Tasks": [
          { "Page": "Daily", "Title": "daily 1" },
          { "Page": "WeeklyPage2", "Title": "weekly 2", "Pinned": true },
          { "Page": 3, "Title": "seasonal 1" }
        ] }
        """)!;
    var daily2 = new BattlePassPage(BattlePassSection.Daily, 2);
    var weekly2 = new BattlePassPage(BattlePassSection.Weekly, 2);
    var seasonal1 = new BattlePassPage(BattlePassSection.Seasonal, 1);
    Equal(weekly2, snapshot.Tasks[1].Page, "the legacy weekly page was changed");
    Equal(seasonal1, snapshot.Tasks[2].Page, "the legacy numeric page was changed");
    snapshot.ReplacePage(daily2, [new() { Page = daily2, Title = "daily 2" }], DateTimeOffset.UtcNow);
    snapshot.ReplacePage(weekly2, [new() { Page = weekly2, Title = "weekly 2 refreshed" }], DateTimeOffset.UtcNow);
    var restored = JsonSerializer.Deserialize<BattlePassSnapshot>(JsonSerializer.Serialize(snapshot))!;
    Equal(4, restored.Tasks.Count, "scanning one page removed another page's tasks");
    Equal("daily 1", restored.Tasks.Single(task => task.Page == new BattlePassPage(BattlePassSection.Daily, 1)).Title,
        "daily page one was overwritten");
    Equal("daily 2", restored.Tasks.Single(task => task.Page == daily2).Title, "the new page was lost");
    True(restored.Tasks.Single(task => task.Page == weekly2).Pinned, "rescanning a legacy page lost its pin");
}

static void BattlePassArrangesTaskZones()
{
    var first = new BattlePassOcrTaskZones
    {
        Title = new(.125, .125, .125, .0625),
        Progress = new(.25, .1875, .0625, .0625)
    };
    var tasks = new List<BattlePassOcrTaskZones> { first, new() { Slot = 2 }, new() { Slot = 7 } };
    var layout = new BattlePassOcrLayout { Tasks = tasks };
    layout.Normalize();
    tasks = layout.Tasks!;

    True(layout.TryArrangeInLine(.625, .13), "a horizontal layout failed");
    Equal(.375, tasks[1].Title.X, "the middle title was not evenly spaced");
    Equal(.125, tasks[1].Title.Y, "nearby clicks should keep the row horizontal");
    Equal(.75, tasks[2].Progress.X, "copying lost the progress zone's offset");
    Equal(.0625, tasks[2].Progress.Width, "copying changed the progress zone's width");
    Equal(.125, first.Title.X, "arranging changed the first task");
    True(tasks.Select(task => task.Slot).SequenceEqual([0, 2, 7]), "arranging changed task IDs");

    var last = tasks[2];
    True(!layout.TryArrangeInLine(.875, .125), "an off-screen progress zone was accepted");
    True(!layout.TryArrangeInLine(.25, .125), "overlapping titles were accepted");
    True(ReferenceEquals(last, tasks[2]), "a rejected click changed the draft");

    True(layout.TryArrangeInLine(.13, .625), "a vertical layout failed");
    Equal(.375, tasks[1].Title.Y, "the middle title was not evenly spaced vertically");
    Equal(.125, tasks[1].Title.X, "nearby clicks should keep the column vertical");
    tasks[2].Progress.X = .5;
    Equal(.25, first.Progress.X, "a copied zone shares state with the template");
}

static void BattlePassOcrTaskZonesRoundTrip()
{
    var legacy = JsonSerializer.Deserialize<BattlePassSettings>("""
        { "OcrLayout": {
            "Title": { "X": 0.125, "Y": 0.25, "Width": 0.375, "Height": 0.05 },
            "RowStep": 0.125
        } }
        """)!;
    legacy.Normalize();
    var original = legacy.OcrLayout!.Tasks!;
    Equal(5, original.Count, "the previous five-slot layout did not migrate");
    Equal(.75, original[4].Title.Y, "migration lost the configured row spacing");
    Equal(.125, original[4].Title.X, "migration moved the title horizontally");
    Equal(4, original[4].Slot, "migration changed OCR slot IDs");

    var edited = legacy.Clone();
    var tasks = edited.OcrLayout!.Tasks!;
    tasks[1].Title = new(.625, .25, .25, .0625);
    tasks[1].Progress = new(.996, .994, .002, .004);
    tasks.RemoveAt(2);
    Equal(.125, original[1].Title.X, "editing a slot mutated its source settings");
    Equal(.125, tasks[0].Title.X, "editing the second title moved the first title");

    var restored = JsonSerializer.Deserialize<BattlePassSettings>(JsonSerializer.Serialize(edited))!;
    restored.Normalize();
    var savedTasks = restored.OcrLayout!.Tasks!;
    True(savedTasks.Select(task => task.Slot).SequenceEqual([0, 1, 3, 4]), "saved task IDs or count were lost");
    var image = new System.Drawing.Rectangle(0, 0, 1920, 1080);
    Equal(new System.Drawing.Rectangle(1200, 270, 480, 67), savedTasks[1].Title.ToPixels(image),
        "the second title did not retain its position beside the first");
    var progress = savedTasks[1].Progress.ToPixels(image);
    True(image.Contains(progress) && progress.X > 1900 && progress.Y > 1060 && progress.Width == 3,
        "the small progress zone did not retain its position near the bottom-right corner");
}

static void BattlePassScanHotkeyIsResetOnce()
{
    var config = new AppConfig { Hotkeys = new HotkeyBindings { ScanBattlePass = new HotkeyBinding { Enabled = true, Key = "F9" } } };
    config.Normalize();
    True(!config.Hotkeys.ScanBattlePass.Enabled, "старый хоткей сканирования не отключён");
    True(config.ScanBattlePassHotkeyResetApplied, "миграция хоткея не помечена как выполненная");

    config.Hotkeys.ScanBattlePass = new HotkeyBinding { Enabled = true, Key = "F8" };
    config.Normalize();
    True(config.Hotkeys.ScanBattlePass.Enabled, "назначенный пользователем хоткей был повторно сброшен");
}

static void UpdateReminderObservesInterval()
{
    var info = new UpdateInfo("0.1.0", "0.2.0", "v0.2.0", true, "https://example.test/release", null, "", null, null);
    var now = new DateTimeOffset(2026, 9, 17, 12, 0, 0, TimeSpan.Zero);
    True(UpdateService.ShouldShowReminder(info, null, null, now), "новое обновление не показывается");
    True(!UpdateService.ShouldShowReminder(info, "0.2.0", now.AddHours(-11), now), "напоминание показывается раньше 12 часов");
    True(UpdateService.ShouldShowReminder(info, "0.2.0", now.AddHours(-12), now), "напоминание не возобновляется через 12 часов");
    var newer = info with { LatestVersion = "0.3.0" };
    True(UpdateService.ShouldShowReminder(newer, "0.2.0", now, now), "новая версия не показывается сразу");
}

static void TreasureOcrRecognizesCoordinates()
{
    var recognized = TreasureCaptureService.Parse("Coordinates X=8320 Z=6896");
    Equal(8320, recognized.X, "X is not recognized");
    Equal(6896, recognized.Z, "Z is not recognized");
    True(recognized.Status == TreasureRecognitionStatus.Recognized, "labeled coordinates require review");

    var ambiguous = TreasureCaptureService.Parse("8320 6896");
    True(ambiguous.Status == TreasureRecognitionStatus.Recognized, "unlabeled coordinate pair was not accepted");
}

static void TreasureBridgeQueuesCoordinates()
{
    var bridge = new TreasureMapBridge();
    bridge.SetSession(new TreasureDestinationSession("12345678901234567890", DateTimeOffset.UtcNow, [new TreasureMapOption("cherno", "Chernarus")], [new TreasureProfileOption("cherno", "p1", "Main", true, "Treasure", "default", "#f5a623")]));
    bridge.Queue("cherno", "p1", "Treasure", "default", "#f5a623", [
        new TreasureCapture { Id = "first", X = 8320, Z = 6896 },
        new TreasureCapture { Id = "second", X = 1, Z = 2 }
    ]);
    var batch = bridge.GetPending("12345678901234567890");
    Equal(2, batch!.Coordinates.Count, "coordinates were not queued");
    Equal("first", batch.Coordinates[0].CaptureId, "wrong capture was queued");
    True(!JsonSerializer.SerializeToElement(batch.Coordinates[0]).TryGetProperty("height", out _), "Treasure without GPS should omit height");
    Equal("Treasure", batch.Template.Name, "marker template was not queued");
    Equal(2, batch.Markers.Count, "DayZ markers were not queued");
    var marker = batch.Markers[0].Marker;
    Equal("first", batch.Markers[0].CaptureId, "marker capture id was not preserved");
    Equal(5, marker.Type, "DayZ marker type is invalid");
    True(marker.Uid is >= 1_000_000_000 and <= 1_999_999_999, "DayZ marker UID is invalid");
    Equal("LBmaster_Groups\\gui\\icons\\marker.paa", marker.Icon, "DayZ marker icon is invalid");
    Equal(3, marker.Position.Count, "DayZ marker position is invalid");
    Equal(8320d, marker.Position[0], "DayZ marker X is invalid");
    Equal(0d, marker.Position[1], "DayZ marker height is invalid");
    Equal(6896d, marker.Position[2], "DayZ marker Z is invalid");
    Equal(255, marker.CircleColorA, "DayZ marker circle defaults are missing");
    using var markerJson = JsonDocument.Parse(JsonSerializer.Serialize(marker, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    True(markerJson.RootElement.TryGetProperty("creatorSteamID", out _), "DayZ marker uses an invalid JSON field name");
    True(markerJson.RootElement.TryGetProperty("showAllPlayerNametags", out _), "DayZ marker is missing a required JSON field");
}

static void PlayerPositionOcrIsStrict()
{
    var map = new TreasureMapOption("cherno", "Chernarus", 15360, 15360);
    var valid = PlayerPositionCaptureService.Parse("8320 120 6896", map);
    True(PlayerPositionCaptureService.Parse("8320 -12 6896", map).Position?.Y == -12, "Negative GPS altitude lost");
    True(valid.Position is not null, "three coordinates were not accepted");
    Equal(120, valid.Position!.Y, "height was not preserved");
    True(PlayerPositionCaptureService.Parse("8320 120 6896.", map).Position is not null, "trailing OCR punctuation was not accepted");
    foreach (var text in new[] { "[3668 314 9001", "[3668 314 9001 _", "[ 3668 314 9001 ]" })
    {
        var position = PlayerPositionCaptureService.Parse(text, map).Position;
        True(position is { X: 3668, Y: 314, Z: 9001 }, "HUD border artifacts invalidated a valid coordinate triple");
    }
    True(PlayerPositionCaptureService.Parse("[3668 314_ 9001 _", map).Position is null, "punctuation inside the coordinate triple was accepted");
    True(PlayerPositionCaptureService.Parse("[3668 314 9001 42 _", map).Position is null, "four coordinates were accepted");
    True(PlayerPositionCaptureService.Parse("8320 6896", map).Position is null, "two coordinates were accepted");
    True(PlayerPositionCaptureService.Parse("[8320 120 20000 _", map).Position is null, "coordinates outside map were accepted");
}

static void PlayerPositionHudKeepsFirstFrame()
{
    using var frames = new PlayerPositionHudFrames();
    using var image = new System.Drawing.Bitmap(8, 4);
    var start = DateTimeOffset.UnixEpoch;
    var stationaryInterval = TimeSpan.FromSeconds(1);

    void Observe(int milliseconds, DateTimeOffset? confirmAfter = null) =>
        frames.Observe(new CapturedWindowImage(image, new System.Drawing.Rectangle(0, 0, 8, 4),
            start.AddMilliseconds(milliseconds)), stationaryInterval, confirmAfter);

    image.SetPixel(1, 1, System.Drawing.Color.White);
    Observe(0);
    using var first = frames.TakePending()!;
    Equal(start, first.MeasuredAt, "initial frame was skipped");

    image.SetPixel(0, 0, System.Drawing.Color.DarkGreen);
    Observe(125);
    True(frames.TakePending() is null, "a change in dark terrain triggered OCR");

    image.SetPixel(2, 1, System.Drawing.Color.White);
    Observe(375);
    image.SetPixel(2, 1, System.Drawing.Color.Black);
    image.SetPixel(3, 1, System.Drawing.Color.White);
    Observe(750);
    Observe(875);
    Observe(1125);
    using var moved = frames.TakePending()!;
    Equal(start.AddMilliseconds(750), moved.MeasuredAt, "duplicates overwrote the first frame of the newest reading");
    Equal(System.Drawing.Color.White.ToArgb(), moved.Image.GetPixel(3, 1).ToArgb(), "the pending frame lost the new digit");

    Observe(1625);
    True(frames.TakePending() is null, "stationary OCR ran before its interval");
    Observe(1750);
    using var stationary = frames.TakePending()!;
    Equal(start.AddMilliseconds(1750), stationary.MeasuredAt, "stationary coordinates did not get a new capture time");

    Observe(1875, stationary.MeasuredAt);
    using var confirmation = frames.TakePending()!;
    Equal(start.AddMilliseconds(1875), confirmation.MeasuredAt, "a jump did not get a fresh confirmation frame");
}

static void PlayerPositionBridgeUpserts()
{
    var bridge = new PlayerPositionMapBridge();
    bridge.SetSession(new TreasureDestinationSession("12345678901234567890", DateTimeOffset.UtcNow, [new TreasureMapOption("cherno", "Chernarus", 15360, 15360)], [new TreasureProfileOption("cherno", "p1", "Main", true, "Me", "player", "#3498db")]));
    var settings = new PlayerPositionTrackingSettings { MapId = "cherno", ProfileId = "p1", TrackingId = "tracking", MarkerUid = "marker" };
    bridge.SetTrackingEnabled(true);
    var notifiedPositions = new List<double>();
    bridge.PositionQueued += () => notifiedPositions.Add(bridge.GetLatestPosition()!.X);
    bridge.Queue(settings, new PlayerPosition(1, 2, 3, DateTimeOffset.UtcNow));
    Equal(1d, bridge.GetLatestPosition()!.IntervalSeconds, "the one-second default was not preserved through normalization and delivery");
    settings.IntervalSeconds = 0.5;
    var restored = JsonSerializer.Deserialize<PlayerPositionTrackingSettings>(JsonSerializer.Serialize(settings))!;
    bridge.Queue(restored, new PlayerPosition(4, 5, 6, DateTimeOffset.UtcNow));
    True(notifiedPositions.SequenceEqual([1, 4]), "the sender was not notified after each new position became available");
    var update = bridge.GetPending("12345678901234567890");
    Equal(4, update!.X, "latest position did not replace pending update");
    Equal("marker", update.MarkerUid, "stable marker uid was not preserved");
    Equal(0.5, update.IntervalSeconds, "the half-second interval was not preserved through storage and delivery");
}

static void PlayerPositionDisplaySettings()
{
    var legacy = JsonSerializer.Deserialize<PlayerPositionTrackingSettings>("{}")!;
    True(!legacy.CenterOnPlayer && legacy.KeepZoom && legacy.ShowLabel, "legacy display defaults changed");
    Equal(32, legacy.MarkerSize, "default marker size changed");
    Equal("name", legacy.LabelContent, "legacy label content changed");
    var settings = new PlayerPositionTrackingSettings
    {
        CenterOnPlayer = true, KeepZoom = false, CenteringZoom = 10, ShowLabel = false, MarkerSize = 40, LabelContent = "position", AutoSelectMap = false
    };
    var restored = JsonSerializer.Deserialize<PlayerPositionTrackingSettings>(JsonSerializer.Serialize(settings))!;
    restored.Normalize();
    True(restored.CenterOnPlayer && !restored.KeepZoom && restored.ShowLabel && restored.AutoSelectMap, "display flags did not round trip");
    Equal(10, restored.CenteringZoom, "centering zoom did not round trip");
    Equal(40, restored.MarkerSize, "marker size did not round trip");
    Equal("name", restored.LabelContent, "label content did not round trip");
    restored.LabelContent = "invalid"; restored.Normalize();
    Equal("name", restored.LabelContent, "invalid label content was accepted");
    restored.CenteringZoom = 99; restored.MarkerSize = -1; restored.Normalize();
    Equal(12, restored.CenteringZoom, "zoom upper bound failed");
    Equal(16, restored.MarkerSize, "size lower bound failed");
    restored.CenteringZoom = -1; restored.MarkerSize = 999; restored.Normalize();
    Equal(2, restored.CenteringZoom, "zoom lower bound failed");
    Equal(48, restored.MarkerSize, "size upper bound failed");
}

static void PlayerPositionDisplayUpdates()
{
    const string session = "12345678901234567890";
    var bridge = new PlayerPositionMapBridge();
    bridge.SetSession(new TreasureDestinationSession(session, DateTimeOffset.UtcNow, [new TreasureMapOption("cherno", "Chernarus", 15360, 15360)], []));
    bridge.SetTrackingEnabled(true);
    var settings = new PlayerPositionTrackingSettings { MapId = "cherno" };
    bridge.Queue(settings, new PlayerPosition(100, 200, 300, DateTimeOffset.UtcNow));
    bridge.Acknowledge(session, settings.TrackingId, true, "ok");
    True(bridge.GetPending(session) is null, "ack did not clear pending position");
    settings.CenterOnPlayer = true; settings.KeepZoom = false; settings.CenteringZoom = 10;
    settings.ShowLabel = false; settings.MarkerSize = 40; settings.LabelContent = "position";
    bridge.UpdateSettings(settings);
    var update = bridge.GetPending(session)!;
    True(update.CenterOnPlayer && !update.KeepZoom && update.ShowLabel && update.AutoSelectMap, "display flags were not delivered");
    Equal(10, update.CenteringZoom, "zoom was not delivered");
    Equal(40, update.MarkerSize, "size was not delivered");
    Equal("name", update.LabelContent, "label content was not delivered");
    Equal(100, update.X, "display update moved the marker");
    bridge.Acknowledge(session, settings.TrackingId, true, "ok");
    bridge.UpdateSettings(settings);
    True(bridge.GetPending(session) is null, "unchanged settings requeued a position");
    settings.MarkerName = "Updated name";
    bridge.UpdateSettings(settings);
    Equal("Updated name", bridge.GetPending(session)!.Template.Name, "name change did not refresh marker");
    bridge.SetTrackingEnabled(false);
    settings.MarkerSize = 32;
    bridge.UpdateSettings(settings);
    True(bridge.GetPending(session) is null, "disabled tracking requeued a position");
}

static void Equal<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{message}: ожидалось {expected}, получено {actual}");
}

static void True(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

static T Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T exception) { return exception; }
    throw new InvalidOperationException($"Ожидалось исключение {typeof(T).Name}.");
}

sealed class MarkersFixture : IDisposable
{
    private readonly string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Crosslay-DayZTests-" + Guid.NewGuid().ToString("N"));
    public DayZMarkersService Service { get; }
    public string Path { get; }
    public string DirectoryPath => directory;

    public MarkersFixture(string json, int backupLimit = 10, int backupMaxAgeDays = 30)
    {
        Directory.CreateDirectory(directory);
        Path = System.IO.Path.Combine(directory, "PrivateMarkers.json");
        File.WriteAllText(Path, json);
        Service = new DayZMarkersService(new DayZCompanionSettings { PrivateMarkersPath = Path, BackupLimit = backupLimit, BackupMaxAgeDays = backupMaxAgeDays });
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}

sealed class TestSkippedException(string message) : Exception(message);
