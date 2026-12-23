using Microsoft.Win32;
using CrosshairMarker;

internal static class StartupTests
{
    internal static void Run()
    {
        const string exe = @"D:\Игры и утилиты\DayZ-Map.ru Companion\DayZMapCompanion.exe";
        var id = Guid.NewGuid().ToString("N");
        var path = @"Software\DayZMapCompanion.Tests." + id;
        var file = Path.Combine(Path.GetTempPath(), id + ".json");
        using var root = Registry.CurrentUser;
        using var created = root.CreateSubKey(path, true, RegistryOptions.Volatile);
        try
        {
            created.SetValue(AppIdentity.LegacyStartupValueName, "old");
            created.SetValue("Other", "untouched");
            StartupManager.WriteRegistration(created, true, exe);
            using var read = root.OpenSubKey(path)!;
            string? Command() => read.GetValue(AppIdentity.StartupValueName) as string;
            bool Registered() => StartupManager.MatchesExecutable(Command(), exe);
            if (!Registered() || Command() != $"\"{exe}\" --startup" ||
                read.GetValue(AppIdentity.LegacyStartupValueName) != null ||
                !StartupManager.MatchesExecutable($"\"{exe}\"", exe) ||
                StartupManager.MatchesExecutable(Command(), exe + ".old"))
                throw new Exception("Incorrect Windows startup command or migration");

            var store = new ConfigStore(file);
            foreach (var json in new string?[] { null, "{", "null" })
            {
                if (json != null) File.WriteAllText(file, json);
                var fallback = store.Load(Registered);
                if (!store.UsedDefaults || !fallback.StartWithWindows || !fallback.StartMinimizedToTray)
                    throw new Exception("Lost startup preference when configuration was unavailable");
            }
            store.SaveAtomic(new AppConfig { StartWithWindows = true, StartMinimizedToTray = false });
            var loaded = store.Load(() => throw new Exception("Unexpected fallback"));
            if (store.UsedDefaults || !loaded.StartWithWindows || loaded.StartMinimizedToTray)
                throw new Exception("Windows startup and tray settings were conflated");
            StartupManager.WriteRegistration(created, false, exe);
            if (Command() != null || (string?)read.GetValue("Other") != "untouched")
                throw new Exception("Disabling startup affected another application");
        }
        finally
        {
            root.DeleteSubKey(path);
            File.Delete(file);
        }
    }
}
