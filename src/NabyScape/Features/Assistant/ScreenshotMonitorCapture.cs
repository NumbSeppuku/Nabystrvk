using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace NabyScape;

internal static class ScreenshotMonitorCapture
{
    private const int MaxSourceEdge = 8192;
    private const long MaxSourcePixels = 32L * 1024 * 1024;
    private const int MaxJpegEdge = 2048;
    private const int MaxJpegBytes = 4 * 1024 * 1024;
    private static readonly Guid CaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiDeviceId = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    internal static bool IsSupported() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && GraphicsCaptureSession.IsSupported();

    internal static Task<string> Capture(IntPtr monitor, int width, int height, CancellationToken token) =>
        Task.Run(() => CaptureCore(monitor, width, height, token), token);

    private static async Task<string> CaptureCore(IntPtr monitor, int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (monitor == IntPtr.Zero || width <= 0 || height <= 0)
            throw new ArgumentException("A valid display and its pixel dimensions are required.");
        if (width > MaxSourceEdge || height > MaxSourceEdge || (long)width * height > MaxSourcePixels)
            throw new InvalidOperationException("The selected display is too large to capture.");
        if (!IsSupported())
            throw new PlatformNotSupportedException("Windows Graphics Capture is not available.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var item = CreateItem(monitor);
            var size = item.Size;
            if (size.Width != width || size.Height != height)
                throw new InvalidOperationException("The selected display size changed before capture.");

            var device = CreateDevice();
            using var deviceLifetime = device as IDisposable;
            using var bitmap = await AcquireBitmap(item, device, width, height, deadline.Token).ConfigureAwait(false);
            if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                throw new InvalidOperationException("The copied frame does not match the selected display.");

            return await EncodeJpeg(bitmap, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("The selected display did not finish capturing in time.", ex);
        }
    }

    private static async Task<SoftwareBitmap> AcquireBitmap(GraphicsCaptureItem item, IDirect3DDevice device,
        int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = 0;
        void Arrived(Direct3D11CaptureFramePool sender, object args) => ready.TrySetResult(true);
        void Closed(GraphicsCaptureItem sender, object args)
        {
            Interlocked.Exchange(ref closed, 1);
            ready.TrySetResult(false);
        }

        SoftwareBitmap? bitmap = null;
        try
        {
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, new Windows.Graphics.SizeInt32(width, height));
            Direct3D11CaptureFrame? frame = null;
            try
            {
                item.Closed += Closed;
                try
                {
                    pool.FrameArrived += Arrived;
                    try
                    {
                        using var session = pool.CreateCaptureSession(item);
                        session.IsCursorCaptureEnabled = false;
                        token.ThrowIfCancellationRequested();
                        if(!ScreenshotDisplays.ActiveDesktop())
                            throw new InvalidOperationException("The Windows desktop is inactive.");
                        session.StartCapture();
                        if (!await ready.Task.WaitAsync(token).ConfigureAwait(false) || Volatile.Read(ref closed) != 0)
                            throw new InvalidOperationException("The selected display closed during capture.");

                        token.ThrowIfCancellationRequested();
                        frame = pool.TryGetNextFrame()
                            ?? throw new InvalidOperationException("The selected display returned no frame.");
                    }
                    finally
                    {
                        pool.FrameArrived -= Arrived;
                    }
                    var content = frame.ContentSize;
                    if (content.Width != width || content.Height != height)
                        throw new InvalidOperationException("The selected display size changed during capture.");

                    var surface = frame.Surface;
                    var description = surface.Description;
                    if (description.Width != width || description.Height != height)
                        throw new InvalidOperationException("The captured surface does not match the selected display.");

                    bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Ignore)
                        .AsTask(token).ConfigureAwait(false);
                    if (Volatile.Read(ref closed) != 0 || !ScreenshotDisplays.ActiveDesktop())
                        throw new InvalidOperationException("The selected display closed during capture.");
                }
                finally
                {
                    item.Closed -= Closed;
                }
            }
            finally
            {
                frame?.Dispose();
            }

            return bitmap;
        }
        catch
        {
            bitmap?.Dispose();
            throw;
        }
    }

    internal static async Task<string> EncodeJpeg(SoftwareBitmap bitmap, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int longest = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        using var stream = new InMemoryRandomAccessStream();
        var properties = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(0.75f, PropertyType.Single) }
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, properties)
            .AsTask(token).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        if (longest > MaxJpegEdge)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, bitmap.PixelWidth * MaxJpegEdge / longest);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, bitmap.PixelHeight * MaxJpegEdge / longest);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Linear;
        }
        encoder.IsThumbnailGenerated = false;
        await encoder.FlushAsync().AsTask(token).ConfigureAwait(false);
        if (stream.Size == 0 || stream.Size > MaxJpegBytes)
            throw new InvalidOperationException("The captured image could not be encoded within the size limit.");

        stream.Seek(0);
        using var input = stream.AsStreamForRead();
        var jpeg = new byte[(int)stream.Size];
        await input.ReadExactlyAsync(jpeg, token).ConfigureAwait(false);
        var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);
        token.ThrowIfCancellationRequested();
        return dataUrl;
    }

    private static GraphicsCaptureItem CreateItem(IntPtr monitor)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        IntPtr item = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(interop.CreateForMonitor(monitor, in CaptureItemId, out item));
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
        }
    }

    private static IDirect3DDevice CreateDevice()
    {
        const uint hardwareDriver = 1;
        const uint bgraSupport = 0x20;
        const uint sdkVersion = 7;
        IntPtr native = IntPtr.Zero, dxgi = IntPtr.Zero, inspectable = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, hardwareDriver, IntPtr.Zero, bgraSupport,
                IntPtr.Zero, 0, sdkVersion, out native, IntPtr.Zero, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, in DxgiDeviceId, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != IntPtr.Zero) Marshal.Release(inspectable);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (native != IntPtr.Zero) Marshal.Release(native);
        }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, in Guid iid, out IntPtr item);

        [PreserveSig]
        int CreateForMonitor(IntPtr monitor, in Guid iid, out IntPtr item);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, uint driver, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdk, out IntPtr device, IntPtr featureLevel, IntPtr context);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
}
