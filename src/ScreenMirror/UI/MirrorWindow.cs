using System.Drawing;
using System.Drawing.Drawing2D;
using ScreenMirror.Core;

namespace ScreenMirror.UI;

/// <summary>
/// A fullscreen borderless window positioned on a target monitor that
/// displays the captured desktop frames. Repaints at ~60fps via a timer
/// and reads the latest frame from the owning MirrorSession.
///
/// Press ESC to close this window (which will stop the mirroring session).
/// </summary>
public sealed class MirrorWindow : Form
{
    private readonly MirrorSession _session;
    private readonly System.Windows.Forms.Timer _renderTimer;

    public MirrorWindow(Screen targetScreen, MirrorSession session)
    {
        _session = session;

        // --- Fullscreen borderless setup ---
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = targetScreen.Bounds;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Text = $"Mirror — {targetScreen.DeviceName}";

        // Enable double-buffering to prevent flicker
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer,
            true);

        // ESC closes this mirror window
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Close();
        };

        // --- Render timer: triggers repaint at ~60fps ---
        _renderTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _renderTimer.Tick += (_, _) => Invalidate();
    }

    /// <summary>
    /// Show the window and start the render loop.
    /// </summary>
    public new void Show()
    {
        base.Show();
        _renderTimer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        _session.PaintLatestFrame(e.Graphics, ClientSize.Width, ClientSize.Height);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _renderTimer.Stop();
        _renderTimer.Dispose();
        base.OnFormClosed(e);
    }

    // Prevent background erase to avoid flicker between frames
    protected override void OnPaintBackground(PaintEventArgs e) { }
}
