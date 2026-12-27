using System;
using System.Windows;
using System.Windows.Threading;
using CaptureX.Helpers;

namespace CaptureX
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Windows starts with one pool thread per processor and adds more only slowly.
            // Keep enough ready that no single slow call can hold up a recording.
            System.Threading.ThreadPool.SetMinThreads(Math.Max(16, Environment.ProcessorCount), 16);

            // Fixes the "app doesn't close, lingers in the background" bug: WPF's
            // default ShutdownMode (OnLastWindowClose) waits for every Window that was
            // ever shown to be Closed - not just Hidden. The floating recording widget is
            // only ever Hide()-d, never Close()-d, so once you'd recorded at least once,
            // closing the main window left that hidden widget "open" as far as WPF was
            // concerned, and the process never actually exited. Being explicit here ties
            // shutdown directly to the main window instead.
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            // Anything that throws on the UI thread (button clicks, data binding, etc.)
            // lands here. We log it and show the real error instead of letting WPF's
            // default behavior silently tear down the whole process.
            DispatcherUnhandledException += (_, args) =>
            {
                CrashLogger.Log("UI thread unhandled exception", args.Exception);
                MessageBox.Show(
                    $"Something went wrong:\n\n{args.Exception.Message}\n\nDetails were saved to:\n{CrashLogger.LogFilePath}",
                    "CaptureX - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true; // keep the app alive instead of crashing
            };

            // Capture/audio callbacks run on background threads (WASAPI, Direct3D
            // capture) - exceptions there can't be "handled" the same way, but we can
            // still log them before the process goes down so the cause is diagnosable.
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                    CrashLogger.Log("Background thread unhandled exception (fatal)", ex);
            };

            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                CrashLogger.Log("Unobserved task exception", args.Exception);
                args.SetObserved();
            };

            // Splash screen for a couple of seconds, then hand off to the main window.
            var splash = new SplashScreen();
            splash.Show();

            // "--solid" (or CAPTUREX_SOLID=1) starts with the see-through look turned off,
            // in case a glass window is ever unreadable on someone's PC.
            bool forceSolid = Array.Exists(e.Args, a => a.Equals("--solid", StringComparison.OrdinalIgnoreCase))
                              || Environment.GetEnvironmentVariable("CAPTUREX_SOLID") == "1";

            var splashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            splashTimer.Tick += (_, _) =>
            {
                splashTimer.Stop();
                var main = new MainWindow(forceSolid);
                MainWindow = main; // explicit, since StartupUri no longer sets this for us -
                                   // required for ShutdownMode.OnMainWindowClose to bind to
                                   // the right window rather than the splash.
                main.Show();
                splash.Close();
            };
            splashTimer.Start();
        }
    }
}
