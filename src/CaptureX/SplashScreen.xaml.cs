using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CaptureX.Models;

namespace CaptureX
{
    public partial class SplashScreen : Window
    {
        public SplashScreen()
        {
            InitializeComponent();
            Title = ProductEdition.DisplayName;
            SplashVersion.Text = "v" + ProductEdition.Version;
            SplashEdition.Text = ProductEdition.Badge;
            SplashIcon.Source = new BitmapImage(new Uri(
                $"pack://application:,,,/Assets/AppIcon_{ProductEdition.Name}.png",
                UriKind.Absolute));

            // Brand accent: cyan for Lite, magenta for Pro.
            var accent = ProductEdition.Name == "Pro" ? Color.FromRgb(0xFF, 0x2F, 0xD6) : Color.FromRgb(0x00, 0xF0, 0xFF);
            var brush = new SolidColorBrush(accent);
            brush.Freeze();
            SplashEditionPill.Background = brush;
            SplashDot.Fill = brush;
            SplashGlow.Color = accent;
        }
    }
}
