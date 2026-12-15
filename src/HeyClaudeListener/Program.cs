using HeyClaudeListener.Settings;
using Serilog;

namespace HeyClaudeListener;

internal static class Program
{
    private const string MutexName = @"Local\HeyClaudeListener.SingleInstance";
    internal const string ShowEventName = @"Local\HeyClaudeListener.Show";

    [STAThread]
    private static void Main()
    {
        // Only one copy in the tray. A second launch pokes the first, which shows a balloon.
        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
            return;
        }

        var store = new SettingsStore();
        Directory.CreateDirectory(store.LogFolder);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(Path.Combine(store.LogFolder, "listener-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        Application.ThreadException += (_, e) => Log.Error(e.Exception, "UI thread exception");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception");

        try
        {
            Log.Information("Hey Claude Listener {Version} starting", typeof(Program).Assembly.GetName().Version);
            ApplicationConfiguration.Initialize();
            Application.Run(new TrayApp(store));
        }
        finally
        {
            Log.Information("Exiting");
            Log.CloseAndFlush();
        }
    }
}
