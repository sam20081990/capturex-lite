using System;
using System.IO;
using System.Text.Json;

namespace CaptureX.Helpers
{
    /// <summary>How the main window's background is drawn. See GlassManager.</summary>
    public enum GlassMode
    {
        Solid,
        Fade,
        Frosted
    }

    /// <summary>
    /// Small per-user settings file: %APPDATA%\CaptureX\settings.json.
    /// Never throws: a missing or damaged file just means defaults.
    /// </summary>
    public sealed class AppSettings
    {
        public GlassMode Glass { get; set; } = GlassMode.Frosted;

        /// <summary>0 = most see-through, 100 = solid.</summary>
        public int Opacity { get; set; } = 60;

        public bool DarkTheme { get; set; } = true;

        /// <summary>True once the user (or a fallback) has chosen a glass mode, so the
        /// first-run default is only picked once.</summary>
        public bool GlassChosen { get; set; }

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CaptureX");

        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        s.Opacity = Math.Clamp(s.Opacity, 0, 100);
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                CrashLogger.Log("AppSettings.Load: settings file could not be read, using defaults", ex);
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                CrashLogger.Log("AppSettings.Save failed", ex);
            }
        }
    }
}
