using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;
using ThinkFan.App.ViewModels;
using Xunit;

namespace ThinkFan.App.Tests;

public sealed class AppViewModelTests
{
    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => true;
        public void Post(Action action) => action();
    }

    private sealed class StubBackend : IFanBackend
    {
        private readonly List<FanProfile> _profiles = FanProfile.CreateDefaults().ToList();

        public string DisplayName => "Stub";
        public bool IsConnected { get; set; } = true;
        public string? ConnectionError { get; set; }
        public TelemetrySnapshot? Latest { get; private set; }
        public string? LastSavedProfile { get; private set; }
        public int? LastSavedHysteresis { get; private set; }

        public event EventHandler<TelemetrySnapshot>? TelemetryUpdated;
        public event EventHandler? ConnectionChanged;
        public event EventHandler? ThresholdsChanged;

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void EmitTelemetry(TelemetrySnapshot snapshot)
        {
            Latest = snapshot;
            TelemetryUpdated?.Invoke(this, snapshot);
        }

        public void EmitDisconnect(string error)
        {
            IsConnected = false;
            ConnectionError = error;
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<string?> SetModeAsync(ControlMode mode, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> SetManualLevelAsync(int level, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> SetCurveAsync(string profileId, IReadOnlyList<CurvePoint> points, int hysteresisC,
            CancellationToken cancellationToken = default)
        {
            LastSavedProfile = profileId;
            LastSavedHysteresis = hysteresisC;
            ThresholdsChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult<string?>(null);
        }

        public Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FanProfile>>(_profiles.ToList());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Dashboard_updates_telemetry_and_clears_on_disconnect()
    {
        var backend = new StubBackend();
        var vm = new DashboardViewModel(backend, new ImmediateUiDispatcher());

        backend.EmitTelemetry(new TelemetrySnapshot(
            DateTimeOffset.UtcNow, 58, 62, 3100, 4,
            ControlMode.Smart, ControlOwner.ThinkFan, "balanced", "Balanced", 60, true, true, null));

        Assert.Equal("58", vm.CpuTempDisplay);
        Assert.Equal("62", vm.HottestDisplay);
        Assert.Equal("Level 4", vm.FanLevelDisplay);
        Assert.Equal("ThinkFan in control", vm.OwnerText);
        Assert.Single(vm.History);

        backend.EmitDisconnect("The ThinkFan service disconnected.");
        Assert.Null(vm.CpuTempC);
        Assert.False(vm.TelemetryValid);
        Assert.Equal(ControlOwner.Unknown, vm.Owner);
        Assert.Equal("The ThinkFan service disconnected.", vm.ServiceNotice);

        await backend.DisposeAsync();
    }

    [Fact]
    public async Task Curves_view_model_edits_hysteresis_and_saves_curve()
    {
        var backend = new StubBackend();
        var shell = new ShellViewModel(backend, new ImmediateUiDispatcher());
        await shell.InitializeAsync();

        var curves = shell.Curves;
        await curves.RefreshAsync();
        Assert.NotEmpty(curves.Profiles);
        Assert.False(curves.IsDirty);

        curves.AdjustHysteresis(2);
        Assert.True(curves.IsDirty);
        await curves.SaveCurveCommand.ExecuteAsync(null);

        Assert.False(curves.IsDirty);
        Assert.Equal(curves.SelectedProfile!.Id, backend.LastSavedProfile);
        Assert.Equal(curves.HysteresisC, backend.LastSavedHysteresis);
    }

    [Fact]
    public async Task ServiceFanBackend_rejects_invalid_manual_level_before_sending_ipc()
    {
        await using var backend = new ServiceFanBackend();
        var error = await backend.SetManualLevelAsync(99);
        Assert.NotNull(error);
        Assert.Contains("0–7", error);
    }
}
