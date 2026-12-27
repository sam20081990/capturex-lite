using System;
using CaptureX.Helpers;

namespace CaptureX.Licensing
{
    /// <summary>Where the "Get Pro" button and the Pro cards send people.</summary>
    public static class StoreConfig
    {
        public const string ProUrl = "https://soumyadeep826.gumroad.com/l/capturex-pro";

        /// <summary>Opens the CaptureX Pro page in the default browser.</summary>
        public static void OpenProPage()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                CrashLogger.Log("StoreConfig.OpenProPage", ex);
            }
        }
    }
}
