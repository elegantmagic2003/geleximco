using System.Collections.Concurrent;
using Ioc.Api.Domain;
using Ioc.Api.Hubs;
using Ioc.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class ReturnHomeCommandTests
{
    [Fact]
    public async Task Mission_is_preserved_paused_when_emergency_return_planning_fails()
    {
        var ready = new TaskCompletionSource<ReturnHomePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(new Planner((_, _) => ready.Task), 20, onGround: true);
        var now = DateTimeOffset.UtcNow;
        var mission = new MissionDefinition(Guid.NewGuid(), "Patrol", "UAV", "HOME", MissionType.Patrol, 1,
            MissionDefinitionStatus.Active, [new(1, 0, 0.01, 180, AltitudeReference.Wgs84Ellipsoid, 5, 0)],
            1000, 200, now, now);
        var execution = fixture.Executions.Create(mission);
        await fixture.Gateway.StartMissionAsync(mission, execution.Id, "mission", default);
        await WaitFor(() => fixture.Gateway.GetAvailableCommands("UAV").Any(c => c.Type == "HOLD"));
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "rth", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Message!.Contains("RTH preflight:")));
        Assert.Equal(MissionExecutionStatus.Paused, fixture.Executions.GetExecution(execution.Id)!.Status);
        ready.SetException(new InvalidOperationException("No verified corridor"));
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Type == "RTH" && c.Status == CommandStatus.Failed));
        Assert.Equal(execution.Id, fixture.Executions.GetActiveExecution("UAV")!.Id);
        Assert.Equal(MissionExecutionStatus.Paused, fixture.Executions.GetExecution(execution.Id)!.Status);
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
        // Explicit cleanup of this fixture's paused mission.
        await fixture.Gateway.SendCommandAsync("UAV", "LAND", "cleanup", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Type == "LAND" && c.Status == CommandStatus.Completed));
    }

    [Fact]
    public async Task Rth_waits_in_place_until_preflight_finishes_then_flies_every_validated_leg()
    {
        var ready = new TaskCompletionSource<ReturnHomePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(new Planner((_, _) => ready.Task), 1000);
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "rth", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Message!.Contains("RTH preflight:")));
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
        Assert.Equal("LAND", Assert.Single(fixture.Gateway.GetAvailableCommands("UAV")).Type);
        Assert.All(fixture.Store.History, t => Assert.Equal(0, t.Longitude));
        ready.SetResult(new ReturnHomePlan([
            new(0.0005, 0, 235), new(0.0005, 0.004, 235), new(0, 0.004, 235)], true));
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Status == CommandStatus.Completed));
        Assert.Contains(fixture.Store.History, t => t.AltitudeMeters == 235 && t.Longitude == 0 && t.Latitude == 0);
        Assert.Contains(fixture.Store.History, t => t.Latitude == 0.0005 && t.Longitude == 0);
        Assert.Contains(fixture.Store.History, t => t.Latitude == 0.0005 && t.Longitude == 0.004);
        Assert.Equal(0.004, fixture.Gateway.GetTelemetry("UAV")!.Longitude);
        Assert.Equal(100, fixture.Gateway.GetTelemetry("UAV")!.AltitudeMeters);
    }

    [Fact]
    public async Task Failed_preflight_never_starts_unchecked_return_and_leaves_retry_available()
    {
        using var fixture = new Fixture(new Planner((_, _) =>
            Task.FromException<ReturnHomePlan>(new InvalidOperationException("No verified corridor"))));
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "failed-rth", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Status == CommandStatus.Failed));
        var telemetry = fixture.Gateway.GetTelemetry("UAV")!;
        Assert.Equal(VehicleFlightState.Holding, telemetry.FlightState);
        Assert.Equal(0, telemetry.Longitude);
        Assert.Equal(180, telemetry.AltitudeMeters);
        Assert.Contains(fixture.Gateway.GetAvailableCommands("UAV"), c => c.Type == "RTH");
    }

    [Fact]
    public async Task Resume_of_paused_rth_rechecks_remaining_route_before_moving()
    {
        var calls = 0;
        var planner = new Planner((_, _) => ++calls == 1
            ? Task.FromResult(new ReturnHomePlan([new(0, 0.004, 180)], false))
            : Task.FromException<ReturnHomePlan>(new InvalidOperationException("New obstacle after HOLD")));
        using var fixture = new Fixture(planner);
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "rth", default);
        await WaitFor(() => fixture.Gateway.GetAvailableCommands("UAV").Any(c => c.Type == "HOLD"));
        await fixture.Gateway.SendCommandAsync("UAV", "HOLD", "hold", default);
        var held = fixture.Gateway.GetTelemetry("UAV")!;
        await fixture.Gateway.SendCommandAsync("UAV", "RESUME", "resume", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Type == "RTH" && c.Status == CommandStatus.Failed));
        Assert.Equal(2, calls);
        Assert.Equal(held.Longitude, fixture.Gateway.GetTelemetry("UAV")!.Longitude);
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Emergency_land_interrupts_planning_even_when_planner_ignores_cancellation(bool automaticReturn)
    {
        var ready = new TaskCompletionSource<ReturnHomePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new Fixture(new Planner((_, _) => ready.Task), 1000, onGround: automaticReturn);
        if (automaticReturn)
        {
            var now = DateTimeOffset.UtcNow;
            var mission = new MissionDefinition(Guid.NewGuid(), "Patrol", "UAV", "HOME", MissionType.Patrol, 1,
                MissionDefinitionStatus.Active, [new(1, 0, 0, 180)], 1000, 200, now, now);
            var execution = fixture.Executions.Create(mission);
            await fixture.Gateway.StartMissionAsync(mission, execution.Id, "mission", default);
        }
        else await fixture.Gateway.SendCommandAsync("UAV", "RTH", "rth", default);
        await WaitFor(() => fixture.Gateway.GetTelemetry("UAV")!.FlightState == VehicleFlightState.Holding &&
            fixture.Gateway.GetAvailableCommands("UAV").Count == 1);
        Assert.Contains(fixture.Gateway.GetAvailableCommands("UAV"), c => c.Type == "LAND");
        var land = await fixture.Gateway.SendCommandAsync("UAV", "LAND", "emergency", default)
            .WaitAsync(TimeSpan.FromSeconds(2));
        await WaitFor(() => fixture.Store.Commands[land.Id].Status == CommandStatus.Completed);
        Assert.False(fixture.Gateway.GetTelemetry("UAV")!.InAir);
        Assert.Equal(100, fixture.Gateway.GetTelemetry("UAV")!.AltitudeMeters);
        ready.SetResult(new ReturnHomePlan([new(0, 0.004, 235)], false));
        await Task.Delay(100);
        Assert.Equal(0, fixture.Gateway.GetTelemetry("UAV")!.Longitude);
        Assert.False(fixture.Gateway.GetTelemetry("UAV")!.InAir);
        Assert.DoesNotContain(fixture.Store.Commands.Values, c => c.Type == "RTH" && c.Status == CommandStatus.Completed);
        if (automaticReturn) Assert.Equal(MissionExecutionStatus.Aborted, Assert.Single(fixture.Executions.GetExecutions()).Status);
        else Assert.Contains(fixture.Store.Commands.Values, c => c.Type == "RTH" && c.Status == CommandStatus.Cancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Emergency_land_interrupts_flying_or_paused_manual_return(bool paused)
    {
        using var fixture = new Fixture(new Planner((_, _) => Task.FromResult(new ReturnHomePlan([new(0, 0.004, 180)], false))), 20);
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "rth", default);
        await WaitFor(() => fixture.Gateway.GetTelemetry("UAV")!.FlightState == VehicleFlightState.Returning);
        if (paused) await fixture.Gateway.SendCommandAsync("UAV", "HOLD", "hold", default);
        Assert.Contains(fixture.Gateway.GetAvailableCommands("UAV"), c => c.Type == "LAND");
        var land = await fixture.Gateway.SendCommandAsync("UAV", "LAND", "emergency", default).WaitAsync(TimeSpan.FromSeconds(2));
        var position = fixture.Gateway.GetTelemetry("UAV")!;
        await WaitFor(() => fixture.Store.Commands[land.Id].Status == CommandStatus.Completed);
        Assert.Equal(position.Longitude, fixture.Gateway.GetTelemetry("UAV")!.Longitude);
        Assert.False(fixture.Gateway.GetTelemetry("UAV")!.InAir);
        Assert.Contains(fixture.Store.Commands.Values, c => c.Type == "RTH" && c.Status == CommandStatus.Cancelled);
        Assert.Equal(land.Id, (await fixture.Gateway.SendCommandAsync("UAV", "LAND", "emergency", default)).Id);
    }

    [Theory]
    [InlineData(VehicleFlightState.Armed)]
    [InlineData(VehicleFlightState.TakingOff)]
    public async Task Emergency_land_interrupts_manual_takeoff(VehicleFlightState phase)
    {
        using var fixture = new Fixture(new Planner((_, _) => throw new InvalidOperationException("RTH should not run")), onGround: true);
        var takeoff = await fixture.Gateway.SendCommandAsync("UAV", "TAKEOFF", "takeoff", default);
        await WaitFor(() => fixture.Gateway.GetTelemetry("UAV")!.FlightState == phase);
        Assert.Contains(fixture.Gateway.GetAvailableCommands("UAV"), c => c.Type == "LAND");

        var land = await fixture.Gateway.SendCommandAsync("UAV", "LAND", "emergency", default)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(CommandStatus.Cancelled, fixture.Store.Commands[takeoff.Id].Status);
        await WaitFor(() => fixture.Store.Commands[land.Id].Status == CommandStatus.Completed);
        Assert.False(fixture.Gateway.GetTelemetry("UAV")!.InAir);
        Assert.DoesNotContain(fixture.Store.History, t => t.AltitudeMeters >= 130);
    }

    internal static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Planner(Func<VehicleTelemetry, DockSummary, Task<ReturnHomePlan>> plan) : IReturnHomeRoutePlanner
    {
        public Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home,
            CancellationToken cancellationToken) => plan(telemetry, home);
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _services;
        public Store Store { get; }
        public InMemoryMissionExecutionService Executions { get; } = new();
        public SimulatedUaGateway Gateway { get; }
        public Fixture(IReturnHomeRoutePlanner planner, double timeScale = 1, bool onGround = false, IExecutionRoutePreflight? preflight = null,
            IEmergencyLandingPlanner? landingPlanner = null)
        {
            Store = new Store(onGround);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSignalR();
            _services = services.BuildServiceProvider();
            Gateway = new SimulatedUaGateway(_services.GetRequiredService<IHubContext<TelemetryHub>>(),
                Executions, Store, Store, new UnusedTerrain(),
                Options.Create(new SimulatorOptions { TimeScale = timeScale, PositionUpdateIntervalMilliseconds = 50 }),
                Options.Create(new PreflightOptions()), planner, preflight, landingPlanner ?? new VerifiedTestPad());
        }
        public void Dispose() { Gateway.Dispose(); _services.Dispose(); }
    }

    private sealed class UnusedTerrain : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TerrainElevationSample>>(
                positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, 100)).ToArray());
    }

    private sealed class VerifiedTestPad : IEmergencyLandingPlanner
    {
        public Task<LandingTarget> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken) =>
            Task.FromResult(new LandingTarget(telemetry.Latitude, telemetry.Longitude, 100, "Verified test pad"));
    }

    internal sealed class Store(bool onGround) : IVehicleCommandStore, ISimulatorStateStore
    {
        public ConcurrentDictionary<Guid, VehicleCommand> Commands { get; } = new();
        public ConcurrentQueue<VehicleTelemetry> History { get; } = new();
        public IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null) => Commands.Values.ToArray();
        public VehicleCommand? GetByIdempotency(string vehicleId, string type, string idempotencyKey) =>
            Commands.Values.FirstOrDefault(c => c.VehicleId == vehicleId && c.Type == type && c.IdempotencyKey == idempotencyKey);
        public VehicleCommand Create(VehicleCommand command) { Commands[command.Id] = command; return command; }
        public VehicleCommand Update(VehicleCommand command) { Commands[command.Id] = command; return command; }
        public IReadOnlyCollection<SimulatorVehicleRegistration> GetVehicles() => [new("UAV", "UAV", "Q", "SN", "1", "HOME", true)];
        public IReadOnlyCollection<SimulatorDockRegistration> GetDocks() => [new("HOME", "Home", "Dock", "SN", "1", "UAV", 0, 0.004, 100, true)];
        public IReadOnlyCollection<VehicleTelemetry> GetVehicleTelemetry() => [onGround
            ? ReturnHomeRoutePlannerTests.Telemetry with { FlightState = VehicleFlightState.Docked, AltitudeMeters = 100, InAir = false }
            : ReturnHomeRoutePlannerTests.Telemetry];
        public IReadOnlyCollection<DockTelemetry> GetDockTelemetry() => [new()
        {
            DockId = "HOME", Timestamp = DateTimeOffset.UtcNow, State = DockOperationalState.ReadyForTakeoff,
            DoorState = DockDoorState.Open, ChargingState = DockChargingState.Idle, PowerState = DockPowerState.Grid,
            NetworkState = ConnectivityState.Connected, ControllerHealth = DeviceHealthState.Healthy,
            VehiclePositionState = DockVehiclePositionState.Empty, PadClear = true, WeatherSafe = true,
            InternalTemperatureCelsius = 25, InternalHumidityPercent = 50, WindSpeedMetersPerSecond = 0, Raining = false
        }];
        public void SaveVehicleTelemetry(VehicleTelemetry telemetry) => History.Enqueue(telemetry);
        public void SaveDockTelemetry(DockTelemetry telemetry) { }
    }
}
