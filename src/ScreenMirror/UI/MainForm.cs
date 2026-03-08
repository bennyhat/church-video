using ScreenMirror.Core;
using ScreenMirror.Models;

namespace ScreenMirror.UI;

/// <summary>
/// Main configuration form — lets the user pick a source display and one or more
/// target displays, then starts/stops the mirroring session.
/// </summary>
public sealed class MainForm : Form
{
    private readonly ComboBox _sourceCombo;
    private readonly CheckedListBox _targetList;
    private readonly Button _startButton;
    private readonly Button _stopButton;
    private readonly Button _refreshButton;
    private readonly Label _statusLabel;

    private List<DisplayInfo> _displays = [];
    private MirrorSession? _session;

    public MainForm()
    {
        // --- Window setup ---
        Text = "Screen Mirror";
        Size = new Size(460, 420);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        // --- Source display picker ---
        var sourceLabel = new Label
        {
            Text = "Source Display (capture from):",
            Location = new Point(16, 16),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
        };

        _sourceCombo = new ComboBox
        {
            Location = new Point(16, 40),
            Width = 410,
            DropDownStyle = ComboBoxStyle.DropDownList,
        };

        // --- Target display picker ---
        var targetLabel = new Label
        {
            Text = "Mirror To (check one or more):",
            Location = new Point(16, 80),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
        };

        _targetList = new CheckedListBox
        {
            Location = new Point(16, 104),
            Size = new Size(410, 130),
            CheckOnClick = true,
        };

        // --- Action buttons ---
        _startButton = new Button
        {
            Text = "▶  Start Mirroring",
            Location = new Point(16, 250),
            Size = new Size(196, 40),
            BackColor = Color.FromArgb(46, 125, 50),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
        };
        _startButton.FlatAppearance.BorderSize = 0;

        _stopButton = new Button
        {
            Text = "■  Stop",
            Location = new Point(230, 250),
            Size = new Size(196, 40),
            Enabled = false,
            FlatStyle = FlatStyle.Flat,
        };
        _stopButton.FlatAppearance.BorderSize = 0;

        _refreshButton = new Button
        {
            Text = "⟳  Refresh Displays",
            Location = new Point(16, 300),
            Size = new Size(410, 32),
            FlatStyle = FlatStyle.Flat,
        };
        _refreshButton.FlatAppearance.BorderSize = 0;

        // --- Status ---
        _statusLabel = new Label
        {
            Text = "Status: Ready — select a source and targets",
            Location = new Point(16, 345),
            Size = new Size(410, 40),
            ForeColor = Color.DimGray,
        };

        // --- Add controls ---
        Controls.AddRange([
            sourceLabel, _sourceCombo,
            targetLabel, _targetList,
            _startButton, _stopButton,
            _refreshButton,
            _statusLabel
        ]);

        // --- Wire events ---
        _startButton.Click += OnStartClick;
        _stopButton.Click += OnStopClick;
        _refreshButton.Click += (_, _) => RefreshDisplays();
        _sourceCombo.SelectedIndexChanged += OnSourceChanged;

        // --- Initial display enumeration ---
        RefreshDisplays();
    }

    /// <summary>
    /// Re-enumerates displays via DXGI and populates the source/target pickers.
    /// </summary>
    private void RefreshDisplays()
    {
        try
        {
            _displays = DisplayInfo.Enumerate();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Status: Error enumerating displays — {ex.Message}";
            _statusLabel.ForeColor = Color.DarkRed;
            return;
        }

        _sourceCombo.Items.Clear();
        _targetList.Items.Clear();

        foreach (var d in _displays)
        {
            _sourceCombo.Items.Add(d);
            _targetList.Items.Add(d);
        }

        if (_sourceCombo.Items.Count > 0)
            _sourceCombo.SelectedIndex = 0;

        _statusLabel.Text = $"Status: Found {_displays.Count} display(s)";
        _statusLabel.ForeColor = Color.DimGray;
    }

    /// <summary>
    /// When the source changes, uncheck it in the target list
    /// (can't mirror a display to itself).
    /// </summary>
    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (_sourceCombo.SelectedItem is not DisplayInfo source)
            return;

        for (int i = 0; i < _targetList.Items.Count; i++)
        {
            if (_targetList.Items[i] is DisplayInfo target
                && target.DeviceName == source.DeviceName
                && _targetList.GetItemChecked(i))
            {
                _targetList.SetItemChecked(i, false);
            }
        }
    }

    private void OnStartClick(object? sender, EventArgs e)
    {
        if (_sourceCombo.SelectedItem is not DisplayInfo source)
        {
            MessageBox.Show(
                "Please select a source display to capture from.",
                "No Source Selected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        // Gather checked targets, excluding the source display
        var targets = new List<Screen>();
        for (int i = 0; i < _targetList.Items.Count; i++)
        {
            if (!_targetList.GetItemChecked(i))
                continue;

            if (_targetList.Items[i] is DisplayInfo target
                && target.DeviceName != source.DeviceName)
            {
                var screen = Screen.AllScreens
                    .FirstOrDefault(s => s.DeviceName == target.DeviceName);
                if (screen != null)
                    targets.Add(screen);
            }
        }

        if (targets.Count == 0)
        {
            MessageBox.Show(
                "Please check at least one target display (different from the source).",
                "No Targets Selected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        // --- Start mirroring ---
        try
        {
            _session = new MirrorSession(source, targets);

            _session.OnError += msg =>
            {
                if (InvokeRequired)
                    Invoke(() => HandleSessionError(msg));
                else
                    HandleSessionError(msg);
            };

            _session.OnAllWindowsClosed += () =>
            {
                if (InvokeRequired)
                    Invoke(StopSession);
                else
                    StopSession();
            };

            _session.Start();

            _startButton.Enabled = false;
            _stopButton.Enabled = true;
            _sourceCombo.Enabled = false;
            _targetList.Enabled = false;
            _refreshButton.Enabled = false;
            _statusLabel.Text = $"Status: Mirroring to {targets.Count} display(s) — press ESC on any mirror to stop";
            _statusLabel.ForeColor = Color.DarkGreen;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Failed to start mirroring:\n\n{ex.Message}\n\n" +
                "Make sure no other app is using Desktop Duplication, " +
                "and that you're not running in a remote desktop session.",
                "Start Failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OnStopClick(object? sender, EventArgs e)
    {
        StopSession();
    }

    private void HandleSessionError(string message)
    {
        _statusLabel.Text = $"Status: Error — {message}";
        _statusLabel.ForeColor = Color.DarkRed;
        StopSession();
    }

    private void StopSession()
    {
        _session?.Dispose();
        _session = null;

        _startButton.Enabled = true;
        _stopButton.Enabled = false;
        _sourceCombo.Enabled = true;
        _targetList.Enabled = true;
        _refreshButton.Enabled = true;

        if (_statusLabel.ForeColor != Color.DarkRed)
        {
            _statusLabel.Text = "Status: Stopped";
            _statusLabel.ForeColor = Color.DimGray;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _session?.Dispose();
        base.OnFormClosed(e);
    }
}
