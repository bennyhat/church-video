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

        var dxgiFactory = CreateDXGIFactory1<IDXGIFactory1>();
        var graphicsAdapter = dxgiFactory.GetAdapter1(adapterIndex);

        // DriverType.Unknown because we're specifying an explicit adapter.
        // BgraSupport needed for GDI+ interop (BGRA pixel format).
        D3D11CreateDevice(
            graphicsAdapter,
            DriverType.Unknown,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _device!,
            out _context!).CheckError();

        var displayOutput = graphicsAdapter.GetOutput(outputIndex);
        var outputCoordinates = displayOutput.Description.DesktopCoordinates;
        Width = outputCoordinates.Right - outputCoordinates.Left;
        Height = outputCoordinates.Bottom - outputCoordinates.Top;

        var duplicationCapableOutput = displayOutput.QueryInterface<IDXGIOutput1>();
        _duplication = duplicationCapableOutput.DuplicateOutput(_device);

        duplicationCapableOutput.Dispose();
        displayOutput.Dispose();
        graphicsAdapter.Dispose();
        dxgiFactory.Dispose();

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

        _rowBuffer = new byte[Width * 4];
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

        IDXGIResource? frameResource;
        try
        {
            _duplication.AcquireNextFrame(timeoutMs, out _, out frameResource);
        }
        catch
        {
            return null;
        }

        if (frameResource == null)
            return null;

        _frameAcquired = true;

        try
        {
            using var capturedTexture = frameResource.QueryInterface<ID3D11Texture2D>();
            frameResource.Dispose();

            _context.CopyResource(_stagingTexture, capturedTexture);

            var cpuReadableFrame = _context.Map(_stagingTexture, 0, MapMode.Read);
            try
            {
                return CopyToBitmap(cpuReadableFrame);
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
            using var dxgiFactory = CreateDXGIFactory1<IDXGIFactory1>();
            using var graphicsAdapter = dxgiFactory.GetAdapter1(_adapterIndex);
            using var displayOutput = graphicsAdapter.GetOutput(_outputIndex);
            using var duplicationCapableOutput = displayOutput.QueryInterface<IDXGIOutput1>();
            _duplication = duplicationCapableOutput.DuplicateOutput(_device);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Copies pixel data from a mapped GPU staging texture into a GDI+ Bitmap.
    /// B8G8R8A8_UNorm maps directly to Format32bppArgb (both BGRA byte order).
    /// Copies row-by-row because GPU row pitch may differ from bitmap stride.
    /// </summary>
    private Bitmap CopyToBitmap(MappedSubresource gpuMappedFrame)
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var lockedPixelData = bitmap.LockBits(
            new Rectangle(0, 0, Width, Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            for (int y = 0; y < Height; y++)
            {
                var gpuRow = gpuMappedFrame.DataPointer + y * gpuMappedFrame.RowPitch;
                var bitmapRow = lockedPixelData.Scan0 + y * lockedPixelData.Stride;
                Marshal.Copy(gpuRow, _rowBuffer, 0, _rowBuffer.Length);
                Marshal.Copy(_rowBuffer, 0, bitmapRow, _rowBuffer.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(lockedPixelData);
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
