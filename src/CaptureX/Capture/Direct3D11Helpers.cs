using System;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Direct3D11;
using WinRT;
using Device = SharpDX.Direct3D11.Device;

namespace CaptureX.Capture
{
    /// <summary>A CPU-side snapshot of one captured frame, ready to hand to the ffmpeg pipe.</summary>
    public readonly struct CpuBitmap : IDisposable
    {
        public byte[] PixelData { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public void Dispose() { /* PixelData is a managed array; nothing to release */ }
    }

    internal static class Direct3D11Helpers
    {
        [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            IntPtr GetInterface([In] ref Guid iid);
        }

        [DllImport("d3d11.dll", PreserveSig = false)]
        private static extern void CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        /// <summary>Wraps a SharpDX Device so the WinRT capture API can render into it.</summary>
        public static IDirect3DDevice CreateDirect3DDeviceFromSharpDXDevice(Device device)
        {
            using var dxgiDevice = device.QueryInterface<SharpDX.DXGI.Device3>();
            CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr winrtPtr);
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(winrtPtr);
        }

        /// <summary>
        /// Copies the GPU surface behind a capture frame into a staging texture and reads it
        /// back to managed memory as tightly-packed BGRA8, which is what ffmpeg's rawvideo
        /// demuxer expects on stdin.
        /// </summary>
        public static CpuBitmap CopyFrameToCpuBitmap(Direct3D11CaptureFrame frame, Device device)
        {
            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var iid = typeof(Texture2D).GUID;
            IntPtr texPtr = access.GetInterface(ref iid);
            using var sourceTexture = new Texture2D(texPtr);

            var desc = sourceTexture.Description;
            desc.Usage = ResourceUsage.Staging;
            desc.BindFlags = BindFlags.None;
            desc.CpuAccessFlags = CpuAccessFlags.Read;
            desc.OptionFlags = ResourceOptionFlags.None;

            using var staging = new Texture2D(device, desc);
            device.ImmediateContext.CopyResource(sourceTexture, staging);

            var dataBox = device.ImmediateContext.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                int width = desc.Width;
                int height = desc.Height;
                var buffer = new byte[width * height * 4];
                int rowBytes = width * 4;
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(dataBox.DataPointer + y * dataBox.RowPitch, buffer, y * rowBytes, rowBytes);
                }
                return new CpuBitmap { PixelData = buffer, Width = width, Height = height };
            }
            finally
            {
                device.ImmediateContext.UnmapSubresource(staging, 0);
            }
        }
    }
}
