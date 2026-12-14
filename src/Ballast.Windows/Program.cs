// Ballast for Windows — GPL-3.0.
// A Windows port of Ballast (https://github.com/bryanmanio/ballast) by Bryan Manio.

namespace Ballast.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var demo = args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));

        // One copy per user: a second launch just opens the first one's popup.
        using var mutex = new Mutex(true, demo ? @"Local\Ballast.Demo" : @"Local\Ballast", out var first);
        if (!first)
        {
            SingleInstance.SignalFirst(demo);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI error", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal error", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("Background error", e.Exception); e.SetObserved(); };

        Application.Run(new TrayApp(demo));
    }
}

/// <summary>Lets a second launch wake the first through a named event.</summary>
internal static class SingleInstance
{
    public static string EventName(bool demo) => demo ? @"Local\Ballast.Demo.Show" : @"Local\Ballast.Show";

    public static void SignalFirst(bool demo)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(EventName(demo));
            handle.Set();
        }
        catch
        {
            // The first copy is still starting; nothing to wake yet.
        }
    }
}

internal static class Log
{
    public static void Write(string what, Exception? e)
    {
        try
        {
            var dir = AppSettings.DefaultDirectory();
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "ballast.log"), $"{DateTimeOffset.Now:u} {what}: {e}\r\n");
        }
        catch
        {
        }
    }
}
