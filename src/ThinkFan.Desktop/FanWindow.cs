using ThinkFan.Ipc;

namespace ThinkFan.Desktop;

internal sealed class FanWindow : Form
{
    private readonly FanServiceClient _client = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly CancellationTokenSource _closing = new();
    private readonly Label _connection = new() { AutoSize = true };
    private readonly Label _telemetry = new() { AutoSize = true, Font = new Font("Segoe UI", 15F) };
    private readonly Label _ownership = new() { AutoSize = true };
    private readonly Label _notice = new() { AutoSize = true, MaximumSize = new Size(510, 0) };
    private readonly Label _commandError = new() { AutoSize = true, MaximumSize = new Size(510, 0), ForeColor = Color.DarkRed };
    private readonly ComboBox _profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 };
    private readonly Button _bios = new() { Text = "BIOS", AutoSize = true };
    private readonly Button _smart = new() { Text = "Smart", AutoSize = true };
    private readonly Button _manual2 = new() { Text = "Manual · 2", AutoSize = true };
    private readonly Button _manual5 = new() { Text = "Manual · 5", AutoSize = true };
    private static readonly string[] Profiles = ["Silent", "Balanced", "Performance"];
    private bool _busy;

    public FanWindow()
    {
        Text = "ThinkFan — E14 Gen 6";
        Font = new Font("Segoe UI", 11F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(570, 385);
        MinimumSize = new Size(550, 380);
        StartPosition = FormStartPosition.CenterScreen;
        var column = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(20) };
        var heading = new Label { Text = "ThinkFan", Font = new Font("Segoe UI", 20F, FontStyle.Bold), AutoSize = true };
        var modes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 14, 0, 3) };
        modes.Controls.AddRange([_bios, _smart, _manual2, _manual5]);
        _profiles.Items.AddRange(Profiles);
        var profileRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 10) };
        profileRow.Controls.AddRange([new Label { Text = "Smart profile", AutoSize = true, Margin = new Padding(3, 7, 9, 3) }, _profiles]);
        column.Controls.AddRange([heading, _connection, _telemetry, _ownership, modes, profileRow, _notice, _commandError]);
        Controls.Add(column);
        Render(null);
        _bios.Click += async (_, _) => await UpdateAsync(new SetModeMessage(FanMode.Bios));
        _smart.Click += async (_, _) => await UpdateAsync(new SetModeMessage(FanMode.Smart));
        _manual2.Click += async (_, _) => await UpdateAsync(new SetLevelMessage(2));
        _manual5.Click += async (_, _) => await UpdateAsync(new SetLevelMessage(5));
        _profiles.SelectionChangeCommitted += async (_, _) =>
            await UpdateAsync(new SetProfileMessage(Profiles[_profiles.SelectedIndex].ToLowerInvariant()));
        _timer.Tick += async (_, _) => await UpdateAsync();
        Shown += async (_, _) => { _timer.Start(); await UpdateAsync(); };
    }

    private async Task UpdateAsync(IpcMessage? command = null)
    {
        if (_closing.IsCancellationRequested) return;
        if (_busy)
        {
            if (command is not null) _commandError.Text = "Service request in progress. Try again.";
            return;
        }
        _busy = true;
        try
        {
            var token = _closing.Token;
            if (!_client.Connected)
            {
                if (command is not null) return;
                Render(await _client.ConnectAsync(token));
            }
            await _client.HeartbeatAsync(token);
            if (command is not null)
            {
                var error = await _client.CommandAsync(command, token);
                _commandError.Text = error?.Message ?? string.Empty;
            }
            var status = await _client.StatusAsync(token);
            if (!_closing.IsCancellationRequested) Render(status);
        }
        catch (Exception ex)
        {
            _client.Dispose();
            if (!_closing.IsCancellationRequested)
            {
                Render(null);
                _notice.Text = ex is OperationCanceledException or IOException
                    ? "Start the installed ThinkFan service. If another window is connected, close it."
                    : ex.Message;
                if (command is not null) _commandError.Text = "Command outcome unknown. It will not be replayed.";
            }
        }
        finally { _busy = false; }
    }

    private void Render(StatusMessage? status)
    {
        _bios.Enabled = status is { WritesEnabled: true };
        _smart.Enabled = _manual2.Enabled = _manual5.Enabled = status is { CanTakeControl: true };
        _profiles.Enabled = status is { WritesEnabled: true } &&
            (status.Mode != "smart" || status.CanTakeControl);
        _profiles.SelectedIndex = status is null ? -1 : Array.FindIndex(Profiles,
            p => p.Equals(status.Profile, StringComparison.OrdinalIgnoreCase));
        _connection.Text = status is null ? "Service disconnected" : status.WritesEnabled
            ? "Connected · live laptop service" : "Connected · read-only";
        _telemetry.Text = status is { TelemetryValid: true }
            ? $"CPU {status.CpuC} °C   |   Hottest EC {status.HottestC} °C   |   {status.Rpm:N0} RPM"
            : "Live telemetry unavailable";
        _ownership.Text = status is null ? "Fan ownership unknown" :
            $"Mode: {status.Mode.ToUpperInvariant()}    Owner: {status.FanController}    EC: " +
            (status.FanLevel < 0 ? "unknown" : $"0x{status.FanLevel:X2}");
        _notice.Text = status?.Notice ?? (status is null ? "" :
            "On close, the service attempts and verifies BIOS hand-back. Thermal protection can override Manual.");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        _timer.Stop();
        _closing.Cancel();
        _client.Dispose(); // Server disconnect/heartbeat handles verified ownership release.
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _closing.Dispose(); _client.Dispose(); }
        base.Dispose(disposing);
    }
}
