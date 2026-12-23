using System.Text.Json;

namespace CrosshairMarker;

internal sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string configPath;

    public ConfigStore()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var directory = Path.Combine(appData, AppIdentity.DataDirectoryName);
        Directory.CreateDirectory(directory);
        configPath = Path.Combine(directory, "config.json");
        var legacyPath = Path.Combine(appData, AppIdentity.LegacyDataDirectoryName, "config.json");
        try
        {
            if (!File.Exists(configPath) && File.Exists(legacyPath))
            {
                File.Copy(legacyPath, configPath);
            }
        }
        catch (Exception ex)
        {
            AppRuntimeLog.Error("Could not migrate legacy Crosslay configuration", ex);
        }
    }

    internal ConfigStore(string path) => configPath = path;

    public bool UsedDefaults { get; private set; }

    public AppConfig Load() => Load(StartupManager.IsRegistered);

    internal AppConfig Load(Func<bool> isRegistered)
    {
        UsedDefaults = false;
        try
        {
            var json = File.ReadAllText(configPath);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? throw new JsonException("Empty configuration");
            var resetScanBattlePassHotkey = !config.ScanBattlePassHotkeyResetApplied;
            config.Normalize();
            if (resetScanBattlePassHotkey)
            {
                try { SaveAtomic(config); }
                catch (Exception ex) { AppRuntimeLog.Error("Could not save migrated settings", ex); }
            }
            return config;
        }
        catch (Exception ex)
        {
            UsedDefaults = true;
            if (ex is not FileNotFoundException) AppRuntimeLog.Error("Could not read Companion settings", ex);
            var config = new AppConfig { StartWithWindows = isRegistered() };
            config.Normalize();
            return config;
        }
    }

    public void SaveAtomic(AppConfig config)
    {
        config.Normalize();
        var tempPath = configPath + ".tmp";
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, configPath, overwrite: true);
    }
}
