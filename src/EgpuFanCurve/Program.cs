using EgpuFanCurve.Core;

namespace EgpuFanCurve;

internal static class Program
{
    internal const string ShowEventName = @"Local\egpu-fancurve.Show";
    internal const string ExitEventName = @"Local\egpu-fancurve.Exit";
    private const string MutexName = @"Local\egpu-fancurve.SingleInstance";

    [STAThread]
    private static void Main(string[] args)
    {
        bool exitRequest = args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
        using var mutex = new Mutex(initiallyOwned: !exitRequest, MutexName, out bool firstInstance);
        if (exitRequest || !firstInstance)
        {
            // Another instance is running: ask it to exit (--exit) or to show its window.
            if (EventWaitHandle.TryOpenExisting(exitRequest ? ExitEventName : ShowEventName, out var signal))
            {
                signal.Set();
                signal.Dispose();
            }
            return;
        }

        Log.FilePath = Path.Combine(AppSettings.DirectoryPath, "egpu-fancurve.log");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("Unhandled UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        Application.Run(new TrayContext(showWindow: !minimized));
    }
}
