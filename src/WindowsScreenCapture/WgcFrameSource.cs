using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace RealtimeDebugger.WindowsScreenCapture;

/// <summary>Full-size frame read back. BGRA 8bit, stride = Width * 4.</summary>
internal sealed record RawFrame(int Width, int Height, byte[] Pixels);

/// <summary>
/// Captures one item (window / monitor) with Windows.Graphics.Capture, and reads it back to the CPU through a D3D11 staging texture.
/// Poll type: <see cref="TryTakeLatest"/> empties the pool and returns only the latest frame (even for a 60 fps window, only one frame per cycle is read back).
/// </summary>
internal sealed class WgcFrameSource : IDisposable
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid ID3D11Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private const DirectXPixelFormat PixelFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const int PoolBuffers = 2;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private ID3D11Texture2D? _staging;
    private SizeInt32 _poolSize;

    private WgcFrameSource(GraphicsCaptureItem item)
    {
        D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out _device!).CheckError();
        _context = _device.ImmediateContext;
        using var dxgi = _device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(NativeMethods.CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var devicePtr));
        try
        {
            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(devicePtr);
        }
        finally
        {
            Marshal.Release(devicePtr);
        }

        _poolSize = item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, PixelFormat, PoolBuffers, _poolSize);
        _session = _pool.CreateCaptureSession(item);
        // The OS border stays on: it is the sign of capture that shows with the UI closed.
        _session.IsCursorCaptureEnabled = false;
        _session.StartCapture();
    }

    public static bool IsSupported => GraphicsCaptureSession.IsSupported();

    public static WgcFrameSource ForWindow(IntPtr hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        return new WgcFrameSource(TakeItem(interop.CreateForWindow(hwnd, ref iid)));
    }

    public static WgcFrameSource ForPrimaryMonitor()
    {
        var monitor = NativeMethods.MonitorFromWindow(IntPtr.Zero, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        return new WgcFrameSource(TakeItem(interop.CreateForMonitor(monitor, ref iid)));
    }

    private static GraphicsCaptureItem TakeItem(IntPtr abi)
    {
        try
        {
            return GraphicsCaptureItem.FromAbi(abi);
        }
        finally
        {
            Marshal.Release(abi);
        }
    }

    /// <summary>Takes out all accumulated frames and reads back only the latest one. null if there is no new frame.</summary>
    public RawFrame? TryTakeLatest()
    {
        Direct3D11CaptureFrame? latest = null;
        while (_pool.TryGetNextFrame() is { } frame)
        {
            latest?.Dispose();
            latest = frame;
        }

        if (latest is null)
        {
            return null;
        }

        using (latest)
        {
            var contentSize = latest.ContentSize;
            var access = latest.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var iid = ID3D11Texture2DIid;
            using var texture = new ID3D11Texture2D(access.GetInterface(ref iid));
            var desc = texture.Description;
            EnsureStaging(desc);
            _context.CopyResource(_staging!, texture);

            var width = Math.Min(contentSize.Width, (int)desc.Width);
            var height = Math.Min(contentSize.Height, (int)desc.Height);
            var pixels = new byte[width * height * 4];
            var mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var rowBytes = width * 4;
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(mapped.DataPointer, y * (int)mapped.RowPitch), pixels, y * rowBytes, rowBytes);
                }
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }

            // If resizing the window makes the pool size and the content size differ, recreate from the next frame
            if (contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height)
            {
                _poolSize = contentSize;
                _pool.Recreate(_winrtDevice, PixelFormat, PoolBuffers, _poolSize);
            }

            return new RawFrame(width, height, pixels);
        }
    }

    private void EnsureStaging(Texture2DDescription source)
    {
        if (_staging is not null && _staging.Description.Width == source.Width && _staging.Description.Height == source.Height)
        {
            return;
        }

        _staging?.Dispose();
        _staging = _device.CreateTexture2D(source with
        {
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read,
            BindFlags = BindFlags.None,
            MiscFlags = ResourceOptionFlags.None,
            MipLevels = 1,
            ArraySize = 1,
        });
    }

    public void Dispose()
    {
        _session.Dispose();
        _pool.Dispose();
        _staging?.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
