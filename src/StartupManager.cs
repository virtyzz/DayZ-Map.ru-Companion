using Microsoft.Win32;
using System.Windows.Forms;

namespace CrosshairMarker;

internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string? Warning { get; private set; }

    private static string Executable => Environment.ProcessPath ?? Application.ExecutablePath;

    internal static bool IsRegistered()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return MatchesExecutable(run?.GetValue(AppIdentity.StartupValueName) as string, Executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppRuntimeLog.Error("Could not read Windows startup registration", ex);
            return false;
        }
    }

    internal static bool MatchesExecutable(string? command, string executable) =>
        string.Equals(command, $"\"{executable}\"", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(command, $"\"{executable}\" --startup", StringComparison.OrdinalIgnoreCase);

    public static void SetEnabled(bool enabled)
    {
        Warning = null;
        try
        {
            WriteRegistration(enabled);
            if (!enabled) return;
            using var approval = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            if (approval?.GetValue(AppIdentity.StartupValueName) is byte[] { Length: > 0 } status && status[0] is 3 or 7)
                Warning = "Windows отключила запуск Companion. Откройте Диспетчер задач → Автозагрузка и включите Companion.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Warning = "Не удалось проверить или изменить автозагрузку Windows. Подробности в журнале Companion.";
            AppRuntimeLog.Error("Windows startup registration", ex);
        }
    }

    private static void WriteRegistration(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        WriteRegistration(key, enabled, Executable);
    }

    internal static void WriteRegistration(RegistryKey key, bool enabled, string executable)
    {
        if (enabled)
        {
            var command = $"\"{executable}\" --startup";
            if (command.Length > 260) throw new IOException("Windows Run command exceeds 260 characters.");
            if (!string.Equals(key.GetValue(AppIdentity.StartupValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                key.SetValue(AppIdentity.StartupValueName, command, RegistryValueKind.String);
            if (!string.Equals(key.GetValue(AppIdentity.StartupValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Windows Run entry could not be verified.");
            key.DeleteValue(AppIdentity.LegacyStartupValueName, throwOnMissingValue: false);
        }
        else
        {
            key.DeleteValue(AppIdentity.StartupValueName, throwOnMissingValue: false);
            key.DeleteValue(AppIdentity.LegacyStartupValueName, throwOnMissingValue: false);
        }
    }
}
