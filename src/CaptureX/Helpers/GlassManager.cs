using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CaptureX.Helpers
{
    /// <summary>
    /// See-through main window, three ways (same choices as JobHunter 1.9):
    ///
    ///   Frosted  The desktop shows through the window, blurred by Windows, or unblurred if the
    ///            graphics card can't do that. The cards turn into translucent "iOS style"
    ///            glass panels on top of it. The slider thins the tint, so more of the
    ///            desktop shows. Text stays solid.
    ///   Fade     The whole window, text included, fades so the desktop shows through
    ///            (layered-window opacity). The slider stops at MinFadeAlpha so text stays
    ///            readable.
    ///   Solid    A normal window.
    ///
    /// Recording safety: the main window is hidden before capture starts and only shown
    /// again after the recording is finalized (see MainWindow.StartButton_Click), so a
    /// see-through window can never appear in a recording. The floating widget keeps its
    /// own WDA_EXCLUDEFROMCAPTURE and is not touched by this class.
    ///
    /// Every Win32/DWM call is best-effort: if Windows refuses frosted glass, the window
    /// fades instead and <see cref="Notice"/> says why.
    /// </summary>
    public sealed class GlassManager
    {
        public const double MinFadeAlpha = 0.45;

        private readonly Window _window;
        private IntPtr _hwnd;
        private bool _layered;
        private bool _blurOn;

        public GlassMode RequestedMode { get; private set; } = GlassMode.Solid;
        public GlassMode EffectiveMode { get; private set; } = GlassMode.Solid;
        public int Opacity { get; private set; } = 60;
        public bool Dark { get; private set; } = true;

        /// <summary>Plain-language note when the requested look could not be used (else empty).</summary>
        public string Notice { get; private set; } = string.Empty;

        public GlassManager(Window window)
        {
            _window = window;
        }

        // ------------------------------------------------------------------ capability checks

        public static int WindowsBuild => Environment.OSVersion.Version.Build;

        /// <summary>Windows 10 1803+ supports the acrylic accent that blurs what is behind.</summary>
        public static bool HasAcrylicAccent => WindowsBuild >= 17134;

        /// <summary>Settings > Personalisation > Colours > Transparency effects.</summary>
        public static bool TransparencyEffectsOn()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var v = key?.GetValue("EnableTransparency");
                return v is not int i || i != 0;
            }
            catch { return true; }
        }

        /// <summary>The best first-run default for this PC.</summary>
        public static GlassMode DefaultMode() =>
            HasAcrylicAccent && TransparencyEffectsOn() ? GlassMode.Frosted : GlassMode.Solid;

        // ------------------------------------------------------------------ public API

        /// <summary>Call once the window has a handle (SourceInitialized or later).</summary>
        public void Attach()
        {
            _hwnd = new WindowInteropHelper(_window).Handle;
            if (_hwnd != IntPtr.Zero) HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        }

        public void Apply(GlassMode mode, int opacity, bool dark)
        {
            RequestedMode = mode;
            Opacity = Math.Clamp(opacity, 0, 100);
            Dark = dark;
            Notice = string.Empty;

            if (_hwnd == IntPtr.Zero) Attach();
            if (_hwnd == IntPtr.Zero) return;

            SetDarkTitleBar(dark);

            switch (mode)
            {
                case GlassMode.Frosted:
                    if (!TransparencyEffectsOn())
                    {
                        Notice = "Frosted glass needs Windows' Transparency effects turned on " +
                                 "(Settings > Personalisation > Colours), so the window fades instead.";
                        ClearFrosted();
                        ApplyFade();
                        EffectiveMode = GlassMode.Fade;
                    }
                    else if (TryFrosted())
                    {
                        SetLayeredAlpha(1.0);
                        EffectiveMode = GlassMode.Frosted;
                    }
                    else
                    {
                        Notice = "Windows didn't allow frosted glass on this PC, so the window fades instead.";
                        ClearFrosted();
                        ApplyFade();
                        EffectiveMode = GlassMode.Fade;
                    }
                    break;

                case GlassMode.Fade:
                    ClearFrosted();
                    ApplyFade();
                    EffectiveMode = GlassMode.Fade;
                    break;

                default:
                    ClearFrosted();
                    SetLayeredAlpha(1.0);
                    EffectiveMode = GlassMode.Solid;
                    break;
            }

            ApplyBrushOverrides();
        }

        /// <summary>Fade alpha for a slider value (0 = most see-through, 100 = solid).</summary>
        public static double FadeAlpha(int opacity) => MinFadeAlpha + (1 - MinFadeAlpha) * (Math.Clamp(opacity, 0, 100) / 100.0);

        // ------------------------------------------------------------------ fade

        private void ApplyFade() => SetLayeredAlpha(FadeAlpha(Opacity));

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // WPF removes WS_EX_LAYERED from ordinary windows whenever their style changes
            // (HwndTarget's own WM_STYLECHANGING handler), which silently turns Fade off.
            // Hooks run before that handler, so keep the style as this class set it.
            if (msg == WM_STYLECHANGING && wParam.ToInt64() == GWL_EXSTYLE && _layered)
            {
                // STYLESTRUCT { int styleOld; int styleNew; }
                Marshal.WriteInt32(lParam, 4, Marshal.ReadInt32(lParam, 4) | (int)WS_EX_LAYERED);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void SetLayeredAlpha(double alpha)
        {
            try
            {
                _layered = alpha < 0.999;
                long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
                if (alpha >= 0.999)
                {
                    if ((ex & WS_EX_LAYERED) != 0)
                        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex & ~WS_EX_LAYERED));
                    return;
                }
                if ((ex & WS_EX_LAYERED) == 0)
                    SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_LAYERED));
                SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Round(alpha * 255), LWA_ALPHA);
            }
            catch (Exception e)
            {
                CrashLogger.Log("GlassManager: fade failed", e);
            }
        }

        // ------------------------------------------------------------------ frosted

        private bool TryFrosted()
        {
            try
            {
                // WPF paints an opaque background into the swap chain unless both the
                // window brush and the composition target are transparent.
                _window.Background = Brushes.Transparent;
                if (HwndSource.FromHwnd(_hwnd) is HwndSource src && src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;

                // The desktop shows through because of this call; the accent only blurs it.
                // DWMWA_SYSTEMBACKDROP_TYPE is not used: its acrylic is nearly opaque in dark
                // mode and turns solid grey whenever the window is not the active one.
                if (!SetClientTransparency(true)) return false;
                SetBlur(HasGraphicsCard.Value);
                return true;
            }
            catch (Exception e)
            {
                CrashLogger.Log("GlassManager: frosted glass failed", e);
                return false;
            }
        }

        private void SetBlur(bool on)
        {
            if (on)
            {
                SetAccent(ACCENT_ENABLE_ACRYLICBLURBEHIND, TintColorForAccent());
            }
            else if (_blurOn)
            {
                SetAccent(ACCENT_DISABLED, 0);
                SetClientTransparency(true); // turning the accent off also resets this
            }
            _blurOn = on;
        }

        /// <summary>
        /// Without a graphics card (some virtual machines) Windows draws a solid block instead
        /// of a blur, and reports success all the same. Those PCs get clear glass.
        /// </summary>
        private static readonly Lazy<bool> HasGraphicsCard = new(() =>
        {
            try
            {
                using var factory = new SharpDX.DXGI.Factory1();
                using var adapter = factory.GetAdapter1(0);
                const int Microsoft = 0x1414; // vendor of Windows' own software renderer
                return adapter.Description1.VendorId != Microsoft;
            }
            catch (Exception e)
            {
                CrashLogger.Log("GlassManager: could not ask for the graphics card", e);
                return true;
            }
        });

        private void ClearFrosted()
        {
            try
            {
                SetBlur(false);
                SetClientTransparency(false);
                if (HwndSource.FromHwnd(_hwnd) is HwndSource src && src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = SystemColors.WindowColor;
            }
            catch (Exception e)
            {
                CrashLogger.Log("GlassManager: clearing frosted glass failed", e);
            }
            _window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
        }

        /// <summary>
        /// Makes DWM respect the alpha WPF draws with, so the desktop shows through the
        /// client area. An empty blur region means "transparent, but not blurred by this call".
        /// </summary>
        private bool SetClientTransparency(bool on)
        {
            IntPtr region = CreateRectRgn(0, 0, -1, -1);
            try
            {
                var bb = new DWM_BLURBEHIND
                {
                    Flags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                    Enable = on ? 1 : 0,
                    Region = region
                };
                return DwmEnableBlurBehindWindow(_hwnd, ref bb) == 0;
            }
            finally
            {
                DeleteObject(region);
            }
        }

        private uint TintColorForAccent()
        {
            // AccentPolicy.GradientColor is AABBGGRR. A light tint keeps the blur visible;
            // the WPF tint layer on top does the rest.
            byte a = 0x10;
            return Dark ? (uint)(a << 24) | 0x140C0A : (uint)(a << 24) | 0xFBF2F1;
        }

        private bool SetAccent(int state, uint gradient)
        {
            var accent = new ACCENTPOLICY { AccentState = state, AccentFlags = 2, GradientColor = gradient };
            int size = Marshal.SizeOf<ACCENTPOLICY>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WINCOMPATTRDATA { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
                return SetWindowCompositionAttribute(_hwnd, ref data);
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private void SetDarkTitleBar(bool dark)
        {
            try
            {
                int v = dark ? 1 : 0;
                DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, sizeof(int));
            }
            catch { /* older Windows: title bar stays as is */ }
        }

        // ------------------------------------------------------------------ brushes

        /// <summary>
        /// In Frosted mode, the theme's solid surfaces are replaced (at the Application
        /// level, which wins over the merged theme dictionary) by translucent glass brushes
        /// built from the current theme's colours. Solid and Fade remove the overrides so
        /// the theme's own brushes show again.
        /// </summary>
        private void ApplyBrushOverrides()
        {
            var res = Application.Current.Resources;
            string[] keys = { "BackgroundBrush", "SurfaceBrush", "SurfaceRaisedBrush", "BorderBrush2" };
            foreach (var k in keys) res.Remove(k);

            if (EffectiveMode != GlassMode.Frosted)
            {
                _window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
                return;
            }

            Color bg = ThemeColor("BackgroundColor");
            Color surface = ThemeColor("SurfaceColor");
            Color raised = ThemeColor("SurfaceRaisedColor");
            Color border = ThemeColor("BorderColor");

            // Window tint: 0 -> barely tinted glass, 100 -> nearly solid.
            res["BackgroundBrush"] = Frozen(WithAlpha(bg, 0.08 + 0.82 * TintStrength));
            // Cards: frosted panels that stay readable even at the thinnest tint.
            res["SurfaceBrush"] = Frozen(WithAlpha(surface, 0.15 + 0.70 * TintStrength));
            res["SurfaceRaisedBrush"] = Frozen(WithAlpha(raised, 0.30 + 0.60 * TintStrength));
            res["BorderBrush2"] = Frozen(Dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : WithAlpha(border, 0.9));

            // The window brush itself must stay transparent so DWM's glass shows; the tint is
            // drawn by the root grid, which uses BackgroundBrush.
            _window.Background = Brushes.Transparent;
        }

        // Squared, so the lower half of the slider stays clearly see-through.
        private double TintStrength => Opacity / 100.0 * (Opacity / 100.0);

        private static Color ThemeColor(string key) =>
            Application.Current.TryFindResource(key) is Color c ? c : Colors.Gray;

        private static Color WithAlpha(Color c, double a) =>
            Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // ------------------------------------------------------------------ interop

        private const int GWL_EXSTYLE = -20;
        private const int WM_STYLECHANGING = 0x007C;
        private const long WS_EX_LAYERED = 0x00080000;
        private const uint LWA_ALPHA = 0x2;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_DISABLED = 0;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        private const int DWM_BB_ENABLE = 1;
        private const int DWM_BB_BLURREGION = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_BLURBEHIND
        {
            public int Flags;
            public int Enable;
            public IntPtr Region;
            public int TransitionOnMaximized;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND blur);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [StructLayout(LayoutKind.Sequential)]
        private struct ACCENTPOLICY
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINCOMPATTRDATA
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    }
}
