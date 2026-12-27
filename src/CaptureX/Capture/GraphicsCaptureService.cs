using System;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using SharpDX.Direct3D11;
using WinRT;
using Device = SharpDX.Direct3D11.Device;

namespace CaptureX.Capture
{
    /// <summary>
    /// Thin wrapper around the OS-native Windows.Graphics.Capture API.
    /// This is the same API used by the built-in Xbox Game Bar / Snipping Tool
    /// recorder, which is why it can target a single window (e.g. Teams) instead
    /// of the whole desktop, and why floating windows can opt themselves out via
    /// SetWindowDisplayAffinity (see Widget/FloatingWidgetWindow.cs).
    /// </summary>
    public sealed class GraphicsCaptureService : IDisposable
    {
        public event Action<byte[] /*bgra*/, int /*width*/, int /*height*/, TimeSpan /*timestamp*/>? FrameArrived;

        private GraphicsCaptureItem? _item;
        private Direct3D11CaptureFramePool? _framePool;
        private GraphicsCaptureSession? _session;
        private Device? _d3dDevice;
        private IDirect3DDevice? _winrtDevice;
        private readonly object _sync = new();
        private bool _disposed;

        public int Width { get; private set; }
        public int Height { get; private set; }

        // ---- Interop needed to create a GraphicsCaptureItem from an HWND or HMONITOR.
        // IGraphicsCaptureItemInterop is an undocumented-but-stable Windows interface
        // with no WinRT projection. Casting a Marshal.GetObjectForIUnknown() RCW to a
        // [ComImport] interface (the "classic" approach) throws InvalidCastException
        // in modern .NET once a project also uses WinRT projections - the managed COM
        // interop layer and the WinRT/CsWinRT interop layer don't mix cleanly for this
        // case. So instead we call the interface's vtable slots directly via unmanaged
        // function pointers, which sidesteps managed COM interop entirely. ----
        private static readonly Guid IGraphicsCaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");

        // The riid CreateForWindow/CreateForMonitor is asked to return the new item as.
        // This is the actual, stable, documented native ABI interface ID for
        // Windows.Graphics.Capture.IGraphicsCaptureItem (from windows.graphics.capture.interop.h -
        // the same constant every C++ capture sample uses). Earlier attempts derived this via
        // typeof(GraphicsCaptureItem).GUID and WinRT.GuidGenerator.GetIID(...), both of which
        // resolve CsWinRT's own managed-projection GUID rather than the native ABI IID Windows
        // itself expects here - that mismatch is exactly what E_NOINTERFACE was reporting.
        private static readonly Guid IGraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        [DllImport("combase.dll", PreserveSig = false)]
        private static extern void RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", PreserveSig = false)]
        private static extern void WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);

        private static IntPtr GetInteropFactoryPointer()
        {
            const string runtimeClassName = "Windows.Graphics.Capture.GraphicsCaptureItem";
            WindowsCreateString(runtimeClassName, runtimeClassName.Length, out IntPtr hString);
            try
            {
                var iid = IGraphicsCaptureItemInteropIid;
                RoGetActivationFactory(hString, ref iid, out IntPtr factoryPtr);
                return factoryPtr; // caller owns this reference and must Release() it
            }
            finally
            {
                WindowsDeleteString(hString);
            }
        }

        // IUnknown: 0=QueryInterface, 1=AddRef, 2=Release
        // IGraphicsCaptureItemInterop: 3=CreateForWindow, 4=CreateForMonitor
        private unsafe delegate int CreateForMonitorDelegate(IntPtr self, IntPtr monitor, Guid* iid, IntPtr* result);

        private const int E_NOINTERFACE = unchecked((int)0x80004002);

        private static unsafe GraphicsCaptureItem CreateItemForMonitor(IntPtr hmonitor)
        {
            IntPtr factoryPtr = GetInteropFactoryPointer();
            try
            {
                IntPtr* vtbl = *(IntPtr**)factoryPtr;
                var createForMonitor = Marshal.GetDelegateForFunctionPointer<CreateForMonitorDelegate>(vtbl[4]);

                Guid iid = IGraphicsCaptureItemIid;
                IntPtr itemPtr;
                int hr = createForMonitor(factoryPtr, hmonitor, &iid, &itemPtr);
                if (hr == E_NOINTERFACE)
                {
                    // With the correct native IID now in use (see IGraphicsCaptureItemIid above),
                    // E_NOINTERFACE here should genuinely mean this display can't be captured
                    // (Remote Desktop, some VM display adapters, or an outdated graphics driver).
                    throw new InvalidOperationException(
                        "Windows refused to create a screen-capture item for this display. " +
                        "Make sure Windows and your " +
                        "graphics driver are fully up to date.");
                }
                Marshal.ThrowExceptionForHR(hr);

                return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(factoryPtr);
            }
        }

        /// <summary>Begin capturing an entire monitor ("Screen" mode).</summary>
        public void StartForMonitor(IntPtr hmonitor)
        {
            _targetHwnd = null; // minimize-freeze logic only applies to a specific captured window
            Start(CreateItemForMonitor(hmonitor));
        }

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        private IntPtr? _targetHwnd;
        private byte[]? _lastGoodFrame;
        private Windows.Graphics.SizeInt32 _poolSize;
        private long _framesSeen;
        private Exception? _lastError;

        private void Start(GraphicsCaptureItem item)
        {
            _item = item;
            Width = item.Size.Width;
            Height = item.Size.Height;

            _d3dDevice = new Device(SharpDX.Direct3D.DriverType.Hardware,
                DeviceCreationFlags.BgraSupport);
            _winrtDevice = Direct3D11Helpers.CreateDirect3DDeviceFromSharpDXDevice(_d3dDevice);

            // Free-threaded: with plain Create, Windows delivers every frame on the thread that
            // started the recording, which is the one that also draws the recording pill.
            // Copying a large screen many times a second there made the pill ignore clicks.
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2, // double buffer
                item.Size);
            _poolSize = item.Size;

            _framePool.FrameArrived += OnFrameArrived;

            _session = _framePool.CreateCaptureSession(item);
            // Exclude our own overlay/floating widget automatically: since the widget
            // sets WDA_EXCLUDEFROMCAPTURE on itself, it never appears in these frames
            // even when the capture region happens to overlap it.
            _session.IsCursorCaptureEnabled = false; // recorder should show the real cursor via OS compositing, not double it
            item.Closed += (_, _) => Stop();
            _session.StartCapture();
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            // Windows swallows whatever is thrown here, so keep it for the error message.
            try { HandleFrame(sender); }
            catch (Exception ex)
            {
                if (_lastError == null) CaptureX.Helpers.CrashLogger.Log("GraphicsCaptureService: frame lost", ex);
                _lastError = ex;
            }
        }

        /// <summary>What Windows delivered so far, for error messages.</summary>
        public string Describe() =>
            $"{Width}x{Height}, {_framesSeen} pictures" +
            (_targetHwnd is { } h && IsIconic(h) ? ", minimized" : "") +
            (_lastError == null ? "" : $", {_lastError.GetType().Name}: {_lastError.Message}");

        private void HandleFrame(Direct3D11CaptureFramePool sender)
        {
            lock (_sync)
            {
                if (_disposed || _framePool == null) return; // a late frame after Stop
                using var frame = sender.TryGetNextFrame();
                if (frame == null) return;
                _framesSeen++;

                // When the specific window being captured is minimized,
                // Windows stops compositing it normally and Windows.Graphics.Capture starts
                // handing back stale/garbled frame data instead of erroring out - this is
                // what showed up as "the recording becomes weird, cropped in" while the
                // captured window was minimized. There's no clean signal for this from the
                // capture API itself, so we check the window's own minimized state directly
                // via IsIconic() and, while minimized, freeze on the last known-good frame
                // instead of forwarding whatever Windows just gave us. The recording simply
                // holds a still image during that period rather than showing corrupted video,
                // and resumes live capture automatically once the window is restored.
                bool windowMinimized = _targetHwnd.HasValue && IsIconic(_targetHwnd.Value);

                if (windowMinimized)
                {
                    if (_lastGoodFrame != null) FrameArrived?.Invoke(_lastGoodFrame, Width, Height, frame.SystemRelativeTime);
                    return;
                }

                // The window was resized. Ask for pictures of its new size from now on;
                // Windows sends the next one right away.
                var size = frame.ContentSize;
                if (size.Width > 0 && size.Height > 0 && (size.Width != _poolSize.Width || size.Height != _poolSize.Height))
                {
                    _poolSize = size;
                    _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                    return;
                }

                using var bitmap = Direct3D11Helpers.CopyFrameToCpuBitmap(frame, _d3dDevice!);

                // The video keeps the size it started with, so fit a resized window into it.
                _lastGoodFrame = FitInto(bitmap, Width, Height);
                FrameArrived?.Invoke(_lastGoodFrame, Width, Height, frame.SystemRelativeTime);
            }
        }

        /// <summary>Centres a picture on black, made smaller if it doesn't fit.</summary>
        private static byte[] FitInto(CpuBitmap source, int width, int height)
        {
            if (source.Width == width && source.Height == height) return source.PixelData;

            double scale = Math.Min(1, Math.Min((double)width / source.Width, (double)height / source.Height));
            int w = Math.Clamp((int)Math.Round(source.Width * scale), 1, width);
            int h = Math.Clamp((int)Math.Round(source.Height * scale), 1, height);
            int left = (width - w) / 2, top = (height - h) / 2;
            var from = source.PixelData;
            var to = new byte[width * height * 4];
            for (int i = 3; i < to.Length; i += 4) to[i] = 255;

            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                int target = ((top + y) * width + left) * 4;
                if (scale == 1)
                {
                    System.Buffer.BlockCopy(from, y * source.Width * 4, to, target, w * 4);
                    return;
                }
                // Average the source pixels behind each target pixel, so text stays readable.
                int y0 = (int)((long)y * source.Height / h), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * source.Height / h));
                for (int x = 0; x < w; x++, target += 4)
                {
                    int x0 = (int)((long)x * source.Width / w), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * source.Width / w));
                    int blue = 0, green = 0, red = 0, n = (x1 - x0) * (y1 - y0);
                    for (int sy = y0; sy < y1; sy++)
                        for (int i = (sy * source.Width + x0) * 4, end = i + (x1 - x0) * 4; i < end; i += 4)
                        {
                            blue += from[i]; green += from[i + 1]; red += from[i + 2];
                        }
                    to[target] = (byte)(blue / n); to[target + 1] = (byte)(green / n); to[target + 2] = (byte)(red / n);
                }
            });
            return to;
        }

        public void Stop()
        {
            lock (_sync)
            {
                _session?.Dispose();
                _framePool?.Dispose();
                _session = null;
                _framePool = null;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            _d3dDevice?.Dispose();
        }
    }
}
