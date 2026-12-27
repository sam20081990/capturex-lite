using System;
using System.IO;

namespace CaptureX.Helpers
{
    /// <summary>
    /// Appends exception details to %LocalAppData%\CaptureX\logs\crash.log.
    /// Used by the global handlers in App.xaml.cs and by try/catch blocks around the
    /// recording pipeline so a failure leaves a readable trail instead of just vanishing.
    /// </summary>
    public static class CrashLogger
    {
        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CaptureX", "logs", "crash.log");

        public static void Log(string context, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{new string('-', 80)}{Environment.NewLine}");
            }
            catch { /* logging must never itself throw */ }
        }

        public static string LogFilePath => LogPath;
    }
}
