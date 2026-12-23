using System.Windows.Forms;

namespace CrosshairMarker;

internal static class Program
{
    private const string AppMutexName = @"Local\DayZMapRuCompanion.7E8F9DF7-7C0A-4D93-9DA8-4B4C6D40F23F";

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [GpsOcrWorker.Argument])
        {
            Environment.ExitCode = GpsOcrWorker.Run();
            return;
        }
        if (args.Length == 2 && args[0] == AppUpdater.HostArgument)
        {
            Environment.ExitCode = AppUpdater.RunHost(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] is LegacyInstallMigration.PrepareArgument or LegacyInstallMigration.FinishArgument)
        {
            Environment.ExitCode = args[0] == LegacyInstallMigration.PrepareArgument ? LegacyInstallMigration.Prepare() : LegacyInstallMigration.Finish();
            return;
        }
        if (args.Length > 0 && args[0] == PerformanceScheduledTask.SetupArgument)
        {
            Environment.ExitCode = PerformanceScheduledTask.Configure(args[1..]);
            return;
        }
        if (args.Length == 1 && args[0] == PerformanceScheduledTask.RemoveArgument)
        {
            Environment.ExitCode = PerformanceScheduledTask.RemoveForCurrentInstallation();
            return;
        }
        if (args.Length > 0 && args[0] == PerformanceWorker.Argument)
        {
            Environment.ExitCode = PerformanceWorker.Run(args[1..]);
            return;
        }
        using var mutex = new Mutex(initiallyOwned: true, AppMutexName, out var ownsMutex);
        if (!ownsMutex)
        {
            AppRuntimeLog.Info("Second app instance was started and exited.");
            return;
        }

        Application.ThreadException += (_, e) => AppRuntimeLog.Error("UI thread exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppRuntimeLog.Error("Unhandled exception", e.ExceptionObject as Exception);
        };

        try
        {
            var atSignIn = args is ["--startup"];
            if (atSignIn)
            {
                Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                AppRuntimeLog.Info("Started at Windows sign-in.");
            }
            AppUpdater.CleanupCompletedAttempts();
            ApplicationConfiguration.Initialize();
            using var appContext = new CrosshairApplicationContext(atSignIn);
            if (atSignIn)
            {
                Application.Idle += OnStartupReady;
                static void OnStartupReady(object? sender, EventArgs e)
                {
                    Application.Idle -= OnStartupReady;
                    AppRuntimeLog.Info("Windows sign-in: Companion initialized, tray message loop ready.");
                }
            }
            if (args.Length == 2 && args[0] == AppUpdater.ReadyArgument)
            {
                appContext.OpenUpdates();
                AppUpdater.SignalRestartReady(args[1]);
            }
            Application.Run(appContext);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
