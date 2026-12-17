using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace AlongDesk;

internal static class WindowCapture
{
    private static readonly object Gate = new();
    private static IntPtr _nativeDevice, _context, _dxgi, _inspectable;
    private static IDirect3DDevice? _winRtDevice;

    public static object Support()
    {
        try
        {
            bool available = GraphicsCaptureSession.IsSupported();
            return new { available, reason = available ? "per_window_capture_still_required" : "graphics_capture_session_not_supported" };
        }
        catch (Exception error) { return new { available = false, reason = error.GetBaseException().Message }; }
    }

    internal static IDirect3DDevice EnsureDevice()
    {
        lock (Gate)
        {
            if (_winRtDevice is not null) return _winRtDevice;
            IntPtr native = IntPtr.Zero, ctx = IntPtr.Zero, dxgi = IntPtr.Zero, insp = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out native, out _, out ctx));
                Guid dxgiId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, in dxgiId, out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out insp));
                _winRtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(insp);
                (_nativeDevice, _context, _dxgi, _inspectable) = (native, ctx, dxgi, insp);
                return _winRtDevice;
            }
            catch
            {
                foreach (IntPtr p in new[] { insp, dxgi, ctx, native }) if (p != IntPtr.Zero) Marshal.Release(p);
                throw;
            }
        }
    }

    internal static void ResetDevice(IDirect3DDevice faulted)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_winRtDevice, faulted)) return;
            try { _winRtDevice?.Dispose(); } catch { }
            _winRtDevice = null;
            foreach (IntPtr p in new[] { _inspectable, _dxgi, _context, _nativeDevice }) if (p != IntPtr.Zero) Marshal.Release(p);
            _inspectable = _dxgi = _context = _nativeDevice = IntPtr.Zero;
        }
    }

    internal static GraphicsCaptureItem CreateItem(IntPtr window)
    {
        IntPtr className = IntPtr.Zero, factoryPtr = IntPtr.Zero, itemPtr = IntPtr.Zero;
        try
        {
            const string runtimeClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass, runtimeClass.Length, out className));
            Guid interopId = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, ref interopId, out factoryPtr));
            var factory = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            try { Guid itemId = new("79c3f95b-31f7-4ec2-a464-632ef5d30760"); factory.CreateForWindow(window, ref itemId, out itemPtr); }
            finally { Marshal.ReleaseComObject(factory); }
            return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            if (className != IntPtr.Zero) WindowsDeleteString(className);
        }
    }

    public static async Task<Bitmap> CaptureAsync(IntPtr window, CancellationToken cancellation)
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new ApiException("capture_unsupported", "Windows Graphics Capture is unavailable in this session.");
        IDirect3DDevice device = EnsureDevice();
        try
        {
            GraphicsCaptureItem item = CreateItem(window);
            if (item.Size.Width <= 0 || item.Size.Height <= 0 || (long)item.Size.Width * item.Size.Height > 16777216)
                throw new ApiException("capture_unavailable", "Invalid or oversized capture surface.");
            using Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            TaskCompletionSource<bool> arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pool.FrameArrived += (_, _) => arrived.TrySetResult(true);
            using GraphicsCaptureSession session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            session.StartCapture();

            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            Direct3D11CaptureFrame? frame;
            while ((frame = pool.TryGetNextFrame()) is null)
            {
                await arrived.Task.WaitAsync(limit.Token);
                if ((frame = pool.TryGetNextFrame()) is not null) break;
                arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            using (frame)
            {
                if (frame.ContentSize.Width != item.Size.Width || frame.ContentSize.Height != item.Size.Height)
                    throw new ApiException("window_changed", "Window resized during capture. Capture again.");
                using SoftwareBitmap pixels = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Premultiplied).AsTask(limit.Token);
                int rowBytes = checked(pixels.PixelWidth * 4);
                byte[] bytes = new byte[checked(rowBytes * pixels.PixelHeight)];
                pixels.CopyToBuffer(bytes.AsBuffer());
                Bitmap result = new(pixels.PixelWidth, pixels.PixelHeight, PixelFormat.Format32bppPArgb);
                try
                {
                    BitmapData data = result.LockBits(new Rectangle(0, 0, result.Width, result.Height), ImageLockMode.WriteOnly, result.PixelFormat);
                    try
                    {
                        if (data.Stride == rowBytes) Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                        else for (int y = 0; y < result.Height; y++) Marshal.Copy(bytes, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
                    }
                    finally { result.UnlockBits(data); }
                    return result;
                }
                catch { result.Dispose(); throw; }
            }
        }
        catch (COMException error)
        {
            if (error.HResult is unchecked((int)0x887A0005) or unchecked((int)0x887A0007)) ResetDevice(device);
            throw new ApiException("capture_unavailable", $"WGC failed (0x{error.HResult:X8}): {error.Message}");
        }
    }

    [ComImport, Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        void CreateForWindow(IntPtr window, ref Guid iid, out IntPtr item);
        void CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr item);
    }
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software,
        uint flags, IntPtr featureLevels, uint count, uint sdk, out IntPtr device, out int featureLevel, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device, out IntPtr result);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, int length, out IntPtr result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
}
