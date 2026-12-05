using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.Ipc;
using Xunit;

namespace ThinkFan.App.Tests;

public sealed class ServiceFanBackendRecoveryTests
{
    private sealed class InMemoryServiceHarness : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly object _stateLock = new();
        private readonly List<TcpClient> _activeClients = [];

        private string _mode = "bios";
        private string _profile = "balanced";
        private string _fanController = "bios";
        private int _fanLevel = 128;
        private int _hottestC = 52;
        private string? _notice;
        private readonly Dictionary<string, FanCurveDto> _curves =
            FanCurvePolicy.Defaults.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value));

        public ConcurrentQueue<IpcMessage> ReceivedCommands { get; } = new();

        public InMemoryServiceHarness()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public ILocalIpcClient CreateClient()
        {
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            return new LoopbackTcpIpcClient(port);
        }

        public void SimulateDisconnectAndResetToBios()
        {
            lock (_stateLock)
            {
                _mode = "bios";
                _profile = "balanced";
                _fanController = "bios";
                _fanLevel = 128;
                _notice = "Client disconnected";
                _curves.Clear();
                foreach (var (k, v) in FanCurvePolicy.Defaults)
                {
                    _curves[k] = FanCurvePolicy.Clone(v);
                }

                foreach (var c in _activeClients)
                {
                    try { c.Dispose(); } catch { }
                }

                _activeClients.Clear();
            }
        }

        public void SetServiceState(string mode, string fanController, int fanLevel, int hottestC, string? notice)
        {
            lock (_stateLock)
            {
                _mode = mode;
                _fanController = fanController;
                _fanLevel = fanLevel;
                _hottestC = hottestC;
                _notice = notice;
            }
        }

        public (string Mode, string Profile, string Controller, int Level, FanCurveDto? BalancedCurve) GetState()
        {
            lock (_stateLock)
            {
                return (_mode, _profile, _fanController, _fanLevel,
                    _curves.TryGetValue("balanced", out var c) ? FanCurvePolicy.Clone(c) : null);
            }
        }

        private async Task AcceptLoopAsync(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                lock (_stateLock)
                {
                    _activeClients.Add(client);
                }

                _ = Task.Run(() => HandleClientAsync(client, stop), stop);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken stop)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    while (!stop.IsCancellationRequested)
                    {
                        var msg = await MessageCodec.ReadAsync(stream, cancellationToken: stop).ConfigureAwait(false);
                        if (msg is null) break;

                        var reply = ProcessMessage(msg);
                        await MessageCodec.WriteAsync(stream, reply, stop).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Expected on simulated disconnect or test teardown.
                }
                finally
                {
                    lock (_stateLock)
                    {
                        _activeClients.Remove(client);
                    }
                }
            }
        }

        private IpcMessage ProcessMessage(IpcMessage msg)
        {
            if (msg is not HelloMessage and not HeartbeatMessage)
            {
                ReceivedCommands.Enqueue(msg);
            }

            lock (_stateLock)
            {
                switch (msg)
                {
                    case HelloMessage:
                        return BuildStatusLocked();
                    case HeartbeatMessage:
                        return new AckMessage();
                    case SetModeMessage { Mode: FanMode.Bios }:
                        _mode = "bios";
                        _fanController = "bios";
                        _fanLevel = 128;
                        _notice = "BIOS requested";
                        return new AckMessage();
                    case SetModeMessage { Mode: FanMode.Smart }:
                        _mode = "smart";
                        _fanController = "thinkfan";
                        _fanLevel = FanCurvePolicy.EvaluateEcLevel(_curves[_profile], _hottestC, null);
                        _notice = null;
                        return new AckMessage();
                    case SetLevelMessage lvl:
                        _mode = "manual";
                        _fanController = "thinkfan";
                        _fanLevel = lvl.Level;
                        _notice = null;
                        return new AckMessage();
                    case SetProfileMessage prof:
                        _profile = prof.Profile;
                        if (_mode == "smart")
                        {
                            _fanLevel = FanCurvePolicy.EvaluateEcLevel(_curves[_profile], _hottestC, null);
                        }
                        return new AckMessage();
                    case SetCurveMessage curve:
                        _curves[curve.Profile] = FanCurvePolicy.Clone(curve.Curve);
                        if (_mode == "smart" && _profile == curve.Profile)
                        {
                            _fanLevel = FanCurvePolicy.EvaluateEcLevel(_curves[_profile], _hottestC, null);
                        }
                        return new AckMessage();
                    default:
                        return new ErrorMessage("unsupported", "Unsupported");
                }
            }
        }

        private StatusMessage BuildStatusLocked()
        {
            var curvesCopy = _curves.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value));
            return new StatusMessage(
                _mode,
                _fanLevel,
                2500,
                [_hottestC],
                _fanController,
                _profile,
                TelemetryValid: true,
                CanTakeControl: _hottestC < 105,
                WritesEnabled: true,
                Notice: _notice,
                CpuC: _hottestC,
                HottestC: _hottestC,
                Curves: curvesCopy,
                ActiveCurve: FanCurvePolicy.Clone(curvesCopy[_profile]));
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            lock (_stateLock)
            {
                foreach (var c in _activeClients)
                {
                    try { c.Dispose(); } catch { }
                }
                _activeClients.Clear();
            }
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class LoopbackTcpIpcClient(int port) : ILocalIpcClient
    {
        private TcpClient? _client;
        private NetworkStream? _stream;

        public bool IsConnected => _stream is not null;

        public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
        {
            Dispose();
            _client = new TcpClient();
            await _client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
            _stream = _client.GetStream();
            return _stream;
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
            _client?.Dispose();
            _client = null;
        }
    }

    private static async Task UntilAsync(Func<bool> condition, CancellationToken cancel)
    {
        while (!condition())
        {
            await Task.Delay(25, cancel);
        }
    }

    [Fact]
    public async Task Smart_mode_profile_and_custom_curve_recover_automatically_after_disconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var harness = new InMemoryServiceHarness();
        var session = FanServiceSession.ForTesting(
            () => new FanServiceClient(harness.CreateClient),
            TimeSpan.FromMilliseconds(40));
        await using var backend = new ServiceFanBackend(session, recoveryCooldown: TimeSpan.FromMilliseconds(50));

        await backend.StartAsync(timeout.Token);
        await UntilAsync(() => backend.IsConnected, timeout.Token);

        var customPoints = new List<CurvePoint> { new(35, 10), new(55, 65), new(75, 100) };
        Assert.Null(await backend.SetCurveAsync("balanced", customPoints, 3, timeout.Token));
        Assert.Null(await backend.ActivateProfileAsync("performance", timeout.Token));
        Assert.Null(await backend.SetModeAsync(ControlMode.Smart, timeout.Token));

        await UntilAsync(() => backend.Latest is { Mode: ControlMode.Smart, ActiveProfileId: "performance" }, timeout.Token);

        harness.SimulateDisconnectAndResetToBios();

        await UntilAsync(() =>
        {
            var s = harness.GetState();
            return s.Mode == "smart"
                   && s.Controller == "thinkfan"
                   && s.Profile == "performance"
                   && s.BalancedCurve is { Points.Count: 3, HysteresisC: 3 };
        }, timeout.Token);
    }

    [Fact]
    public async Task Manual_mode_recovers_automatically_after_in_session_timeout_fallback()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var harness = new InMemoryServiceHarness();
        var session = FanServiceSession.ForTesting(
            () => new FanServiceClient(harness.CreateClient),
            TimeSpan.FromMilliseconds(40));
        await using var backend = new ServiceFanBackend(session, recoveryCooldown: TimeSpan.FromMilliseconds(50));

        await backend.StartAsync(timeout.Token);
        await UntilAsync(() => backend.IsConnected, timeout.Token);

        Assert.Null(await backend.SetManualLevelAsync(5, timeout.Token));
        await UntilAsync(() => backend.Latest is { Mode: ControlMode.Manual, FanLevel: 5 }, timeout.Token);

        harness.SetServiceState("bios", "bios", 128, 52, "Heartbeat expired");

        await UntilAsync(() =>
        {
            var s = harness.GetState();
            return s.Mode == "manual" && s.Controller == "thinkfan" && s.Level == 5;
        }, timeout.Token);
    }

    [Fact]
    public async Task Thermal_failsafe_waits_for_cooldown_below_100C_before_returning_to_selected_mode()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var harness = new InMemoryServiceHarness();
        var session = FanServiceSession.ForTesting(
            () => new FanServiceClient(harness.CreateClient),
            TimeSpan.FromMilliseconds(40));
        await using var backend = new ServiceFanBackend(session, recoveryCooldown: TimeSpan.FromMilliseconds(50));

        await backend.StartAsync(timeout.Token);
        await UntilAsync(() => backend.IsConnected, timeout.Token);

        Assert.Null(await backend.SetModeAsync(ControlMode.Smart, timeout.Token));
        await UntilAsync(() => backend.Latest is { Mode: ControlMode.Smart }, timeout.Token);

        harness.SetServiceState("bios", "bios", 128, 105, "EC temperature reached 105 °C. Firmware cooling takes over.");
        await Task.Delay(200, timeout.Token);
        Assert.Equal("bios", harness.GetState().Mode);

        harness.SetServiceState("bios", "bios", 128, 103, "EC temperature reached 105 °C. Firmware cooling takes over.");
        await Task.Delay(200, timeout.Token);
        Assert.Equal("bios", harness.GetState().Mode);

        harness.SetServiceState("bios", "bios", 128, 100, "EC temperature reached 105 °C. Firmware cooling takes over.");
        await UntilAsync(() => harness.GetState() is { Mode: "smart", Controller: "thinkfan" }, timeout.Token);
    }

    [Fact]
    public async Task Fan_stall_and_explicit_bios_do_not_auto_recover()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var harness = new InMemoryServiceHarness();
        var session = FanServiceSession.ForTesting(
            () => new FanServiceClient(harness.CreateClient),
            TimeSpan.FromMilliseconds(40));
        await using var backend = new ServiceFanBackend(session, recoveryCooldown: TimeSpan.FromMilliseconds(50));

        await backend.StartAsync(timeout.Token);
        await UntilAsync(() => backend.IsConnected, timeout.Token);

        Assert.Null(await backend.SetManualLevelAsync(5, timeout.Token));
        await UntilAsync(() => backend.Latest is { Mode: ControlMode.Manual, FanLevel: 5 }, timeout.Token);

        // Fan stall must not auto-recover.
        harness.SetServiceState("bios", "bios", 128, 52, "Fan RPM remained too low after spin-up. Firmware cooling takes over.");
        await Task.Delay(250, timeout.Token);
        Assert.Equal("bios", harness.GetState().Mode);

        // Re-enable Manual, then explicitly request BIOS; it must stay in BIOS.
        Assert.Null(await backend.SetManualLevelAsync(4, timeout.Token));
        await UntilAsync(() => backend.Latest is { Mode: ControlMode.Manual, FanLevel: 4 }, timeout.Token);

        Assert.Null(await backend.SetModeAsync(ControlMode.Bios, timeout.Token));
        await Task.Delay(250, timeout.Token);
        Assert.Equal("bios", harness.GetState().Mode);
    }

    [Fact]
    public async Task Fresh_backend_never_takes_over_on_startup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var harness = new InMemoryServiceHarness();
        var session = FanServiceSession.ForTesting(
            () => new FanServiceClient(harness.CreateClient),
            TimeSpan.FromMilliseconds(40));
        await using var backend = new ServiceFanBackend(session, recoveryCooldown: TimeSpan.FromMilliseconds(50));

        await backend.StartAsync(timeout.Token);
        await UntilAsync(() => backend.IsConnected, timeout.Token);
        await Task.Delay(250, timeout.Token);

        Assert.Equal("bios", harness.GetState().Mode);
        Assert.Empty(harness.ReceivedCommands);
    }
}
