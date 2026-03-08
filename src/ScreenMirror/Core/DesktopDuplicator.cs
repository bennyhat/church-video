using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace ScreenMirror.Core;

/// <summary>
/// Captures the desktop of a specific display output using the DXGI Desktop Duplication API.
/// Produces System.Drawing.Bitmap frames that can be rendered by MirrorWindows.
///
/// The DXGI Desktop Duplication API provides GPU-accelerated access to the desktop framebuffer.
/// We copy the captured GPU texture to a CPU-readable staging texture, then marshal the pixel
/// data into a GDI+ Bitmap for rendering.
/// </summary>
public sealed class DesktopDuplicator : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _stagingTexture;
    private readonly byte[] _rowBuffer;
    private readonly int _adapterIndex;
    private readonly int _outputIndex;

    private IDXGIOutputDuplication? _duplication;
    private bool _frameAcquired;
    private bool _disposed;

    public int Width { get; }
    public int Height { get; }

    public DesktopDuplicator(int adapterIndex, int outputIndex)
    {
        _adapterIndex = adapterIndex;
        _outputIndex = outputIndex;

        // --- Create DXGI Factory and get the target adapter ---
        var factory = CreateDXGIFactory1<IDXGIFactory1>();
        var adapter = factory.GetAdapter1(adapterIndex);

        // --- Create D3D11 device on the target adapter ---
        // DriverType.Unknown because we're specifying an explicit adapter.
        // BgraSupport needed for GDI+ interop (BGRA pixel format).
        D3D11CreateDevice(
            adapter,
            DriverType.Unknown,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _device!,
            out _context!).CheckError();

        // --- Get output dimensions and create duplication ---
        var output = adapter.GetOutput(outputIndex);
        var desc = output.Description;
        Width = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
        Height = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;

        var output1 = output.QueryInterface<IDXGIOutput1>();
        _duplication = output1.DuplicateOutput(_device);

        // Dispose intermediates (device and duplication hold their own refs)
        output1.Dispose();
        output.Dispose();
        adapter.Dispose();
        factory.Dispose();

        // --- Create CPU-readable staging texture for pixel readback ---
        _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = Width,
            Height = Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        // Pre-allocate row buffer to avoid per-frame allocation
        _rowBuffer = new byte[Width * 4]; // 4 bytes per pixel (BGRA)
    }

    /// <summary>
    /// Captures the current desktop frame as a Bitmap.
    /// Returns null if no new frame is available (desktop unchanged) or on timeout.
    /// </summary>
    public Bitmap? CaptureFrame(int timeoutMs = 16)
    {
        if (_disposed || _duplication == null)
            return null;

        // Must release previous frame before acquiring a new one
        if (_frameAcquired)
        {
            try { _duplication.ReleaseFrame(); }
            catch { /* Ignore — frame may already be released */ }
            _frameAcquired = false;
        }

        // --- Acquire the next desktop frame from DXGI ---
        // AcquireNextFrame will return DXGI_ERROR_WAIT_TIMEOUT if the desktop
        // hasn't changed, which Vortice surfaces as an exception or failure Result.
        IDXGIResource? resource;
        try
        {
            _duplication.AcquireNextFrame(timeoutMs, out _, out resource);
        }
        catch
        {
            return null; // Timeout or transient error
        }

        if (resource == null)
            return null;

        _frameAcquired = true;

        try
        {
            // --- Copy GPU texture to CPU-accessible staging texture ---
            using var gpuTexture = resource.QueryInterface<ID3D11Texture2D>();
            resource.Dispose();

            _context.CopyResource(_stagingTexture, gpuTexture);

            // --- Map staging texture and copy pixels to Bitmap ---
            var mapped = _context.Map(_stagingTexture, 0, MapMode.Read);
            try
            {
                return CopyToBitmap(mapped);
            }
            finally
            {
                _context.Unmap(_stagingTexture, 0);
            }
        }
        catch
        {
            return null; // GPU error — skip this frame
        }
    }

    /// <summary>
    /// Attempts to recreate the output duplication after an access-lost error.
    /// This happens when display settings change, resolution changes, etc.
    /// </summary>
    public bool TryReinitialize()
    {
        _duplication?.Dispose();
        _duplication = null;
        _frameAcquired = false;

        try
        {
            using var factory = CreateDXGIFactory1<IDXGIFactory1>();
            using var adapter = factory.GetAdapter1(_adapterIndex);
            using var output = adapter.GetOutput(_outputIndex);
            using var output1 = output.QueryInterface<IDXGIOutput1>();
            _duplication = output1.DuplicateOutput(_device);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Copies pixel data from a mapped GPU staging texture into a GDI+ Bitmap.
    /// The staging texture uses B8G8R8A8_UNorm format which maps directly to
    /// PixelFormat.Format32bppArgb (both are BGRA byte order).
    /// </summary>
    private Bitmap CopyToBitmap(MappedSubresource mapped)
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var bmpData = bitmap.LockBits(
            new Rectangle(0, 0, Width, Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            // Copy row-by-row because GPU row pitch may differ from bitmap stride
            // (GPU textures are often aligned to 256-byte boundaries)
            for (int y = 0; y < Height; y++)
            {
                var srcRow = mapped.DataPointer + y * mapped.RowPitch;
                var dstRow = bmpData.Scan0 + y * bmpData.Stride;
                Marshal.Copy(srcRow, _rowBuffer, 0, _rowBuffer.Length);
                Marshal.Copy(_rowBuffer, 0, dstRow, _rowBuffer.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(bmpData);
        }

        return bitmap;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_frameAcquired)
        {
            try { _duplication?.ReleaseFrame(); }
            catch { }
        }

        _duplication?.Dispose();
        _stagingTexture.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
