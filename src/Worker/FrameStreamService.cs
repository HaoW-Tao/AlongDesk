using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace AlongDesk;

internal sealed class FrameStreamService : IDisposable
{
    private const int HeaderSize = 64;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private SafeFileHandle? _mapping;
    private IntPtr _view;
    private long _mappedBytes;
    private string? _mappingName;
    private IntPtr _window;
    private string _source = "client";
    private int _maxFps = 30;
    private int _width, _height, _originX, _originY;
    private long _sequence;
    private string? _lastError;

    public object Start(string workerId, IntPtr window, bool clientOnly, int maxFps, Rectangle frameBounds, Rectangle clientBounds)
    {
        if (window == IntPtr.Zero) throw new ApiException("no_window", "Select a window before starting frame stream.");
        if (maxFps is < 1 or > 120) throw new ArgumentException("maxFps must be 1..120.");
        if (!GraphicsCaptureSession.IsSupported())
            throw new ApiException("frame_stream_unavailable", "Windows Graphics Capture is unavailable in this session.");

        Stop();

        Rectangle captureRegion = clientOnly ? Rectangle.Intersect(frameBounds, clientBounds) : frameBounds;
        if (captureRegion.Width <= 0 || captureRegion.Height <= 0 || (long)captureRegion.Width * captureRegion.Height > 16777216)
            throw new ApiException("capture_unavailable", "Target capture region is invalid or exceeds 16 megapixels.");

        int cropLeft = Math.Max(0, captureRegion.Left - frameBounds.Left);
        int cropTop = Math.Max(0, captureRegion.Top - frameBounds.Top);
        int width = captureRegion.Width;
        int height = captureRegion.Height;
        int stride = checked(width * 4);
        long slotBytes = checked((long)stride * height);
        long totalBytes = checked(HeaderSize + slotBytes * 2);

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        string mappingName = $@"Global\AlongDesk-Frame-{sid}-{workerId}";

        (SafeFileHandle mapping, IntPtr view) = CreateSharedMapping(mappingName, totalBytes, sid);
        bool ownershipTransferred = false;
        try
        {
            InitializeHeader(view, width, height, stride, captureRegion.Left, captureRegion.Top, (ulong)slotBytes, clientOnly);
            lock (_gate)
            {
                _mapping = mapping;
                _view = view;
                _mappedBytes = totalBytes;
                _mappingName = mappingName;
                _window = window;
                _source = clientOnly ? "client" : "window";
                _maxFps = maxFps;
                _width = width;
                _height = height;
                _originX = captureRegion.Left;
                _originY = captureRegion.Top;
                _sequence = 0;
                _lastError = null;
                _cts = new CancellationTokenSource();
                CancellationToken token = _cts.Token;
                _loop = Task.Run(() => CaptureLoopAsync(window, frameBounds.Size, cropLeft, cropTop, width, height, stride, slotBytes, clientOnly, maxFps, token));
            }
            ownershipTransferred = true;
            return Status();
        }
        finally
        {
            if (!ownershipTransferred)
            {
                if (view != IntPtr.Zero) UnmapViewOfFile(view);
                mapping.Dispose();
            }
        }
    }

    public object Status()
    {
        lock (_gate)
        {
            bool running = _cts is { IsCancellationRequested: false } && _loop is { IsCompleted: false };
            return new
            {
                running,
                mappingName = _mappingName,
                headerSize = HeaderSize,
                pixelFormat = "BGRA8",
                source = _source,
                maxFps = _maxFps,
                width = _width,
                height = _height,
                stride = _width * 4,
                originX = _originX,
                originY = _originY,
                sequence = Interlocked.Read(ref _sequence),
                totalBytes = _mappedBytes,
                lastError = _lastError
            };
        }
    }

    public object Stop()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_gate)
        {
            cts = _cts;
            loop = _loop;
            _cts = null;
            _loop = null;
        }
        if (cts is not null)
        {
            cts.Cancel();
            if (loop is not null)
            {
                try { loop.Wait(TimeSpan.FromSeconds(3)); }
                catch { }
            }
            cts.Dispose();
        }
        lock (_gate)
        {
            if (_view != IntPtr.Zero)
            {
                ClearRunningFlag(_view);
                UnmapViewOfFile(_view);
                _view = IntPtr.Zero;
            }
            _mapping?.Dispose();
            _mapping = null;
            _mappedBytes = 0;
        }
        return Status();
    }

    private static unsafe void ClearRunningFlag(IntPtr viewPtr)
    {
        byte* view = (byte*)viewPtr;
        *(uint*)(view + 12) = *(uint*)(view + 12) & ~1u;
    }

    private async Task CaptureLoopAsync(IntPtr window, Size expectedFrameSize, int cropLeft, int cropTop,
        int width, int height, int stride, long slotBytes, bool clientOnly, int maxFps, CancellationToken cancellation)
    {
        IDirect3DDevice? device = null;
        try
        {
            device = WindowCapture.EnsureDevice();
            GraphicsCaptureItem item = WindowCapture.CreateItem(window);
            using Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using GraphicsCaptureSession session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            session.StartCapture();

            int minDelayMs = Math.Max(4, 1000 / maxFps);
            int activeSlot = 0;
            byte[]? fullBuffer = null;

            while (!cancellation.IsCancellationRequested)
            {
                Direct3D11CaptureFrame? frame = pool.TryGetNextFrame();
                if (frame is null)
                {
                    await Task.Delay(Math.Min(15, minDelayMs), cancellation).ConfigureAwait(false);
                    continue;
                }
                using (frame)
                {
                    using SoftwareBitmap pixels = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Premultiplied)
                        .AsTask(cancellation).ConfigureAwait(false);
                    int fw = pixels.PixelWidth, fh = pixels.PixelHeight;
                    if (fw < cropLeft + width || fh < cropTop + height) { _lastError = "window_changed"; break; }
                    int fullStride = checked(fw * 4), needed = checked(fullStride * fh);
                    if (fullBuffer is null || fullBuffer.Length != needed) fullBuffer = new byte[needed];
                    pixels.CopyToBuffer(fullBuffer.AsBuffer());

                    int nextSlot = 1 - activeSlot;
                    lock (_gate)
                    {
                        if (_view == IntPtr.Zero || cancellation.IsCancellationRequested) break;
                        WriteSlot(_view, window, fullBuffer, cropLeft, cropTop, width, height, fullStride, stride, slotBytes, nextSlot, clientOnly);
                    }
                    activeSlot = nextSlot;
                }
                await Task.Delay(minDelayMs, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (COMException error)
        {
            if (device is not null && error.HResult is unchecked((int)0x887A0005) or unchecked((int)0x887A0007))
                WindowCapture.ResetDevice(device);
            _lastError = error.GetBaseException().Message;
        }
        catch (Exception error) { _lastError = error.GetBaseException().Message; }
    }

    private unsafe void WriteSlot(IntPtr viewPtr, IntPtr window, byte[] fullBuffer, int cropLeft, int cropTop,
        int width, int height, int fullStride, int stride, long slotBytes, int nextSlot, bool clientOnly)
    {
        byte* view = (byte*)viewPtr;
        byte* dstBase = view + HeaderSize + nextSlot * slotBytes;
        fixed (byte* srcBase = fullBuffer)
        {
            for (int y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(srcBase + (cropTop + y) * fullStride + cropLeft * 4,
                    dstBase + y * stride, stride, stride);
            }
        }
        if (NativeDesktop.DwmGetWindowAttribute(window, 9, out var dwmRect, Marshal.SizeOf<NativeDesktop.Rect>()) == 0)
        {
            _originX = dwmRect.Left + cropLeft;
            _originY = dwmRect.Top + cropTop;
        }
        else if (NativeDesktop.GetWindowRect(window, out var rect))
        {
            _originX = rect.Left + cropLeft;
            _originY = rect.Top + cropTop;
        }
        Thread.MemoryBarrier();
        *(uint*)(view + 12) = 1u | (clientOnly ? 2u : 0u);
        *(uint*)(view + 28) = (uint)nextSlot;
        *(int*)(view + 32) = _originX;
        *(int*)(view + 36) = _originY;
        *(long*)(view + 48) = DateTimeOffset.UtcNow.UtcTicks;
        Thread.MemoryBarrier();
        ulong seq = (ulong)Interlocked.Increment(ref _sequence);
        *(ulong*)(view + 40) = seq;
    }

    private static unsafe void InitializeHeader(IntPtr viewPtr, int width, int height, int stride, int originX, int originY, ulong slotBytes, bool clientOnly)
    {
        byte* view = (byte*)viewPtr;
        Span<byte> header = new(view, HeaderSize);
        header.Clear();
        System.Text.Encoding.ASCII.GetBytes("ADFRM001", header[..8]);
        *(uint*)(view + 8) = 1u;
        *(uint*)(view + 12) = 1u | (clientOnly ? 2u : 0u);
        *(uint*)(view + 16) = (uint)width;
        *(uint*)(view + 20) = (uint)height;
        *(uint*)(view + 24) = (uint)stride;
        *(uint*)(view + 28) = 0u;
        *(int*)(view + 32) = originX;
        *(int*)(view + 36) = originY;
        *(ulong*)(view + 40) = 0ul;
        *(long*)(view + 48) = DateTimeOffset.UtcNow.UtcTicks;
        *(ulong*)(view + 56) = slotBytes;
    }

    private static (SafeFileHandle Mapping, IntPtr View) CreateSharedMapping(string name, long size, string userSid)
    {
        string sddl = $"O:{userSid}G:{userSid}D:(A;;GA;;;{userSid})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr sd, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create shared memory DACL.");
        try
        {
            SECURITY_ATTRIBUTES sa = new() { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd, bInheritHandle = 0 };
            uint high = (uint)(size >> 32), low = (uint)(size & 0xFFFFFFFF);
            SafeFileHandle handle = CreateFileMappingW(new IntPtr(-1), ref sa, 0x04 /* PAGE_READWRITE */, high, low, name);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(err, $"CreateFileMappingW('{name}') failed ({err}).");
            }
            IntPtr view = MapViewOfFile(handle, 0x000F001F /* FILE_MAP_ALL_ACCESS */, 0, 0, new UIntPtr((ulong)size));
            if (view == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(err, $"MapViewOfFile failed ({err}).");
            }
            return (handle, view);
        }
        finally
        {
            if (sd != IntPtr.Zero) LocalFree(sd);
        }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string stringSecurityDescriptor,
        uint stringSDRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileMappingW(IntPtr file, ref SECURITY_ATTRIBUTES attributes,
        uint protect, uint maxSizeHigh, uint maxSizeLow, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(SafeFileHandle fileMappingObject, uint desiredAccess,
        uint fileOffsetHigh, uint fileOffsetLow, UIntPtr numberOfBytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnmapViewOfFile(IntPtr baseAddress);
}
