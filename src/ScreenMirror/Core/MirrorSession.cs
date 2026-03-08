using System.Drawing;
using System.Drawing.Drawing2D;
using ScreenMirror.Models;
using ScreenMirror.UI;

namespace ScreenMirror.Core;

/// <summary>
/// Orchestrates screen mirroring: runs a background capture loop on the source
/// display and provides the latest frame to MirrorWindows for rendering.
///
/// Thread safety model:
/// - Capture thread: writes latest frame under a WriteLock
/// - UI paint threads: read latest frame under a ReadLock (multiple simultaneous readers OK)
/// - No bitmap cloning needed — readers hold a read lock during DrawImage
/// </summary>
public sealed class MirrorSession : IDisposable
{
    private readonly DesktopDuplicator _duplicator;
    private readonly List<MirrorWindow> _windows = [];
    private readonly ReaderWriterLockSlim _frameLock = new();
    private readonly CancellationTokenSource _cts = new();

    private Bitmap? _latestFrame;
    private Task? _captureTask;
    private bool _disposed;

    /// <summary>
    /// Raised on the capture thread when an unrecoverable error occurs.
    /// The message parameter contains a description of the error.
    /// Subscribers should marshal to the UI thread before updating UI.
    /// </summary>
    public event Action<string>? OnError;

    /// <summary>
    /// Raised when all mirror windows have been closed (e.g., user pressed ESC).
    /// </summary>
    public event Action? OnAllWindowsClosed;

    public MirrorSession(DisplayInfo source, IReadOnlyList<Screen> targets)
    {
        _duplicator = new DesktopDuplicator(source.AdapterIndex, source.OutputIndex);

        foreach (var target in targets)
        {
            var window = new MirrorWindow(target, this);
            window.FormClosed += OnMirrorWindowClosed;
            _windows.Add(window);
        }
    }

    /// <summary>
    /// Shows all mirror windows and starts the background capture loop.
    /// </summary>
    public void Start()
    {
        foreach (var w in _windows)
            w.Show();

        _captureTask = Task.Run(() => CaptureLoop(_cts.Token));
    }

    /// <summary>
    /// Called by MirrorWindows during OnPaint to render the latest captured frame.
    /// Uses a read lock so multiple windows can paint concurrently without cloning.
    /// </summary>
    public void PaintLatestFrame(Graphics g, int width, int height)
    {
        _frameLock.EnterReadLock();
        try
        {
            if (_latestFrame != null)
            {
                // SourceCopy skips alpha blending (faster)
                g.CompositingMode = CompositingMode.SourceCopy;
                // Bilinear is a good quality/speed balance for scaled content
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(_latestFrame, 0, 0, width, height);
            }
        }
        finally
        {
            _frameLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Main capture loop — runs on a background thread.
    /// Captures frames from the source display and swaps them into _latestFrame.
    /// Handles transient errors with retry logic and reinitializes on access-lost.
    /// </summary>
    private void CaptureLoop(CancellationToken ct)
    {
        int consecutiveErrors = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var frame = _duplicator.CaptureFrame(100);

                if (frame == null)
                {
                    // No new frame (desktop unchanged) — this is normal
                    Thread.Sleep(1);
                    continue;
                }

                consecutiveErrors = 0;

                // Swap the latest frame under a write lock
                Bitmap? old;
                _frameLock.EnterWriteLock();
                try
                {
                    old = _latestFrame;
                    _latestFrame = frame;
                }
                finally
                {
                    _frameLock.ExitWriteLock();
                }

                // Dispose old frame outside the lock
                old?.Dispose();
            }
            catch (Exception ex)
            {
                consecutiveErrors++;

                if (consecutiveErrors > 30)
                {
                    // Too many consecutive errors — likely an unrecoverable issue
                    OnError?.Invoke($"Capture failed: {ex.Message}");
                    break;
                }

                if (consecutiveErrors > 5)
                {
                    // Possible display settings change — try to reinitialize
                    System.Diagnostics.Debug.WriteLine(
                        $"Capture error #{consecutiveErrors}, attempting reinit: {ex.Message}");

                    if (_duplicator.TryReinitialize())
                    {
                        consecutiveErrors = 0;
                        continue;
                    }
                }

                Thread.Sleep(100); // Back off before retry
            }
        }
    }

    private void OnMirrorWindowClosed(object? sender, FormClosedEventArgs e)
    {
        // Check if all mirror windows are now closed
        if (_windows.All(w => w.IsDisposed))
        {
            OnAllWindowsClosed?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Signal capture thread to stop
        _cts.Cancel();
        _captureTask?.Wait(TimeSpan.FromSeconds(2));

        // Close any remaining mirror windows
        foreach (var w in _windows)
        {
            if (!w.IsDisposed)
            {
                try
                {
                    if (w.InvokeRequired)
                        w.Invoke(() => w.Close());
                    else
                        w.Close();
                }
                catch { /* Window may already be disposed */ }
            }
        }

        // Dispose latest frame
        _frameLock.EnterWriteLock();
        try
        {
            _latestFrame?.Dispose();
            _latestFrame = null;
        }
        finally
        {
            _frameLock.ExitWriteLock();
        }

        _duplicator.Dispose();
        _cts.Dispose();
        _frameLock.Dispose();
    }
}
