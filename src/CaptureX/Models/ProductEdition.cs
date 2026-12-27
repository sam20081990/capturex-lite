namespace CaptureX.Models
{
    /// <summary>
    /// This repository is CaptureX Lite, the free, open-source edition.
    /// CaptureX Pro (Specific Window and Audio Only recording) is a separate paid app:
    /// see Licensing/StoreConfig.ProUrl.
    /// </summary>
    public static class ProductEdition
    {
        public const string Name = "Lite";
        public const string Badge = "LITE";
        public const string DisplayName = "CaptureX " + Name;
        public const string Version = "1.2.0";
        public const string VersionLabel = "v" + Version + " • " + Badge;
    }
}
