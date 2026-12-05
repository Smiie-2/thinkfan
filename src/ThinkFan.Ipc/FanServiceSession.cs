namespace ThinkFan.Ipc;

/// <summary>What the desktop client currently knows about the ThinkFan service.</summary>
public enum ServiceConnectionState
{
    /// <summary>No pipe is open; the client keeps retrying with backoff.</summary>
    Disconnected,
    /// <summary>A connect attempt is in flight.</summary>
    Connecting,
    /// <summary>Pipe open, hello exchanged, heartbeat running.</summary>
    Connected,
    /// <summary>A write command was refused or the service reported a fault; telemetry may still flow.</summary>
    Faulted,
}

/// <summary>
/// Owns one client connection to ThinkFan.Service: reconnect with backoff, a background loop that
/// sends a heartbeat and reads status on its own timer (never driven by UI activity), and explicit
/// command dispatch. Commands are only sent when the caller asks for them — reconnecting never
/// re-sends a mode, level or profile, so a restarted client cannot take the fan over on its own.
/// </summary>
public sealed class FanServiceSession : IDisposable
{
    private readonly Func<FanServiceClient> _newClient;
    private readonly TimeSpan _pollInterval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FanServiceClient _client;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile ServiceConnectionState _state = ServiceConnectionState.Disconnected;
    private volatile string? _lastError;

    /// <summary>Session against the installed system service.</summary>
    public FanServiceSession() : this(() => new FanServiceClient(), TimeSpan.FromSeconds(1)) { }

    /// <summary>Builds a session around a client factory (tests point this at a private fixture pipe).</summary>
    public static FanServiceSession ForTesting(Func<FanServiceClient> factory, TimeSpan pollInterval) => new(factory, pollInterval);

    private FanServiceSession(Func<FanServiceClient> factory, TimeSpan pollInterval)
    {
        _newClient = factory;
        _client = factory();
        _pollInterval = pollInterval;
    }

    public ServiceConnectionState State => _state;

    public StatusMessage? LastStatus { get; private set; }

    public string? LastError => _lastError;

    public bool WritesEnabled => LastStatus?.WritesEnabled ?? false;

    /// <summary>Raised on the background loop with every fresh status frame.</summary>
    public event EventHandler<StatusMessage>? StatusReceived;

    /// <summary>Raised whenever <see cref="State"/> or <see cref="LastError"/> changes.</summary>
    public event EventHandler? StateChanged;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    /// <summary>Connects once and returns the first status. Used by --check; starts no background loop.</summary>
    public static StatusMessage Check()
    {
        using var client = new FanServiceClient();
        return client.ConnectAsync().GetAwaiter().GetResult();
    }

    /// <summary>Writes a command. Returns the service error, or null on ack. Never queued for replay.</summary>
    public async Task<ErrorMessage?> CommandAsync(IpcMessage message, CancellationToken cancel = default)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (!_client.Connected)
                return new ErrorMessage("disconnected", "The ThinkFan service is not connected.");
            if (await _client.CommandAsync(message, cancel).ConfigureAwait(false) is { } error)
            {
                _lastError = error.Message;
                SetState(ServiceConnectionState.Faulted);
                return error;
            }

            if (message is not HeartbeatMessage)
                Publish(await _client.StatusAsync(cancel).ConfigureAwait(false));
            return null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            const string timeoutMessage = "The ThinkFan service timed out. Reconnecting…";
            _lastError = timeoutMessage;
            SetState(ServiceConnectionState.Disconnected);
            return new ErrorMessage("timeout", timeoutMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _lastError = ex.Message;
            SetState(ServiceConnectionState.Disconnected);
            return new ErrorMessage("ipc", ex.Message);
        }
        finally { _gate.Release(); }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var backoff = TimeSpan.FromMilliseconds(250);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                SetState(ServiceConnectionState.Connecting);
                await _gate.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    _client.Dispose();
                    _client = _newClient();
                    var initialStatus = await _client.ConnectAsync(stop).ConfigureAwait(false);
                    // Establish the lease immediately on connect so commands work without waiting
                    // for the first poll tick. Never re-sends mode, level, profile, or threshold.
                    await _client.HeartbeatAsync(stop).ConfigureAwait(false);
                    Publish(initialStatus);
                }
                finally { _gate.Release(); }

                _lastError = null;
                backoff = TimeSpan.FromMilliseconds(250);
                SetState(ServiceConnectionState.Connected);

                // One background tick per poll interval: heartbeat, then a status read. Both run on
                // this thread, independent of any UI work, so the service lease cannot lapse just
                // because the window is busy or minimised. Nothing is re-sent after a reconnect.
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(_pollInterval, stop).ConfigureAwait(false);
                    await _gate.WaitAsync(stop).ConfigureAwait(false);
                    try
                    {
                        await _client.HeartbeatAsync(stop).ConfigureAwait(false);
                        var status = await _client.StatusAsync(stop).ConfigureAwait(false);
                        Publish(status);
                        if (_state == ServiceConnectionState.Faulted && status.TelemetryValid && status.Notice is null)
                            SetState(ServiceConnectionState.Connected);
                    }
                    finally { _gate.Release(); }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                _lastError = LastStatus is null
                    ? null
                    : "The ThinkFan service disconnected. Reconnecting…";
                SetState(ServiceConnectionState.Disconnected);
            }
            catch (Exception ex) when (ex is EndOfStreamException or IOException or TimeoutException)
            {
                _lastError = LastStatus is null
                    ? null
                    : "The ThinkFan service disconnected. Reconnecting…";
                SetState(ServiceConnectionState.Disconnected);
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                SetState(ServiceConnectionState.Disconnected);
            }

            try { await Task.Delay(backoff, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromMilliseconds(Math.Min(5000, backoff.TotalMilliseconds * 2));
        }

        SetState(ServiceConnectionState.Disconnected);
    }

    private void Publish(StatusMessage status)
    {
        LastStatus = status;
        StatusReceived?.Invoke(this, status);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetState(ServiceConnectionState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts?.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(3)); } catch { /* best effort on shutdown */ }
        _cts?.Dispose();
        _client.Dispose();
        _gate.Dispose();
    }
}
