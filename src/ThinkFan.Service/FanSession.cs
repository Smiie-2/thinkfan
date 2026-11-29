using ThinkFan.Core.Control;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;
using ThinkFan.Ipc;
using IpcFanMode = ThinkFan.Ipc.FanMode;
using CoreFanMode = ThinkFan.Core.Profiles.FanMode;

namespace ThinkFan.Service;

/// <summary>Applies one connected client's protocol messages to the shared Core controller.</summary>
public sealed class FanSession
{
    private readonly ThinkPadFan _fan;
    private readonly FanController _controller;
    private readonly ServiceOptions _options;
    private readonly Func<TimeSpan> _clock;
    private bool _closed;
    private bool _heartbeatExpired;
    private TimeSpan _lastMaintenance;

    public FanSession(ThinkPadFan fan, FanController controller, ServiceOptions options, Func<TimeSpan>? clock = null)
    {
        _fan = fan; _controller = controller; _options = options;
        _clock = clock ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));
        _lastMaintenance = _clock();
        _controller.Safety.Heartbeat();
    }

    public IpcMessage? Handle(IpcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        switch (message)
        {
            case HeartbeatMessage:
                _heartbeatExpired = false;
                _controller.Safety.Heartbeat();
                return new AckMessage();
            case SetModeMessage request:
                if (!_options.EnableWrites) return ReadOnlyError("SetMode");
                _controller.SetMode(request.Mode switch
                { IpcFanMode.Bios => CoreFanMode.Bios, IpcFanMode.Smart => CoreFanMode.Smart, _ => CoreFanMode.Manual });
                return new AckMessage();
            case SetLevelMessage request:
                if (!_options.EnableWrites) return ReadOnlyError("SetLevel");
                if (request.Level is < 0 or > 7) return new ErrorMessage("invalid-level", "Fan level must be between 0 and 7.");
                _controller.ManualLevel = FanLevel.FromIndex(request.Level);
                _controller.SetMode(CoreFanMode.Manual);
                _controller.Safety.Assert(_controller.ManualLevel);
                return new AckMessage();
            case SetProfileMessage request:
                if (!_options.EnableWrites) return ReadOnlyError("SetProfile");
                var profile = ProfileLibrary.FindBuiltIn(request.Profile);
                if (profile is null) return new ErrorMessage("unknown-profile", $"Unknown profile '{request.Profile}'.");
                _controller.SetProfile(profile);
                return new AckMessage();
            case HelloMessage:
                return Status();
            default:
                return new ErrorMessage("unsupported-message", "Unsupported request message.");
        }
    }

    public StatusMessage Status()
    {
        var snapshot = _fan.ReadSnapshot();
        var mode = _controller.Mode.ToString().ToLowerInvariant();
        var temps = snapshot.Temperatures.Where(t => t.Celsius.HasValue).Select(t => (double)t.Celsius!.Value).ToArray();
        return new StatusMessage(mode, snapshot.Control.Value, snapshot.FanRpm, temps,
            snapshot.BiosOwnsFan ? "bios" : _controller.Safety.Owner.ToString().ToLowerInvariant());
    }

    /// <summary>Runs safety watchdog and, when enabled, the existing Core control cycle.</summary>
    public void Maintain()
    {
        if (_closed) return;
        var eventCount = _controller.Safety.Events.Count;
        _controller.Tick();
        if (_controller.Safety.Events.Skip(eventCount).Any(e => e.Kind == "heartbeat-lost")) _heartbeatExpired = true;
        if (_heartbeatExpired) return;
        if (_options.EnableWrites) _controller.RunCycle(_clock());
        _lastMaintenance = _clock();
    }

    public void Disconnect()
    {
        if (_closed) return;
        _closed = true;
        _controller.HandBack(SafetyExitReason.HeartbeatLost);
    }

    private static ErrorMessage ReadOnlyError(string operation) =>
        new("writes-disabled", $"{operation} rejected: service writes are disabled.");
}
