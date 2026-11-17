using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class MissionPreflightServiceTests
{
    [Fact]
    public async Task Accepts_when_ioc_and_ua_checks_pass()
    {
        var fixture = new PreflightFixture();

        var result = await fixture.Service.AssessActiveMissionAsync(fixture.Vehicle.Id);

        Assert.Equal(PreflightDecision.Accepted, result.Decision);
        Assert.True(result.ProjectedLandingBatteryPercent >= result.RequiredReserveBatteryPercent);
        Assert.True(result.MinimumTerrainClearanceMeters >= 30);
        Assert.Contains(result.Checks, check => check.Code == "OBSTACLE_COVERAGE_LIMITED" && check.Status == PreflightCheckStatus.Warning);
        Assert.Contains(result.Checks, check => check.Code == "UA_PREFLIGHT" && check.Status == PreflightCheckStatus.Passed);
    }

    [Fact]
    public async Task Rejects_when_projected_battery_is_below_reserve()
    {
        var fixture = new PreflightFixture(batteryPercent: 20, remainingFlightTimeSeconds: 240);

        var result = await fixture.Service.AssessActiveMissionAsync(fixture.Vehicle.Id);

        Assert.Equal(PreflightDecision.Rejected, result.Decision);
        Assert.Contains(result.Checks, check => check.Code == "BATTERY_RESERVE" && check.Status == PreflightCheckStatus.Failed);
    }

    [Fact]
    public async Task Rejects_when_terrain_crosses_the_planned_flight_height()
    {
        var fixture = new PreflightFixture(terrainHeight: (_, index, count) =>
            index > 0 && index < count - 1 ? 100 : 0);

        var result = await fixture.Service.AssessActiveMissionAsync(fixture.Vehicle.Id);

        Assert.Equal(PreflightDecision.Rejected, result.Decision);
        Assert.Contains(result.Checks, check => check.Code == "TERRAIN_CLEARANCE" && check.Status == PreflightCheckStatus.Failed);
    }

    [Fact]
    public async Task Rejects_when_ua_rejects_preflight()
    {
        var fixture = new PreflightFixture(uaDecision: PreflightDecision.Rejected);

        var result = await fixture.Service.AssessActiveMissionAsync(fixture.Vehicle.Id);

        Assert.Equal(PreflightDecision.Rejected, result.Decision);
        Assert.Contains(result.Checks, check => check.Code == "UA_PREFLIGHT" && check.Status == PreflightCheckStatus.Failed);
    }

    [Fact]
    public async Task Rejects_when_mapped_building_blocks_the_route()
    {
        var fixture = new PreflightFixture(obstacleHeightMeters: 100);

        var result = await fixture.Service.AssessActiveMissionAsync(fixture.Vehicle.Id);

        Assert.Equal(PreflightDecision.Rejected, result.Decision);
        Assert.Equal(1, result.MappedObstacleCount);
        Assert.Contains(result.Checks, check => check.Code == "BUILDING_CLEARANCE" && check.Status == PreflightCheckStatus.Failed);
    }

    private sealed class PreflightFixture
    {
        public PreflightFixture(
            double batteryPercent = 90,
            int remainingFlightTimeSeconds = 1080,
            PreflightDecision uaDecision = PreflightDecision.Accepted,
            Func<GeoCoordinate, int, int, double>? terrainHeight = null,
            double obstacleHeightMeters = 0)
        {
            var now = DateTimeOffset.UtcNow;
            Mission = new MissionDefinition(
                Guid.NewGuid(), "Patrol", "UAV-01", "DOCK-01", MissionType.Patrol, 1,
                MissionDefinitionStatus.Active,
                [new MissionWaypoint(1, 20.992, 105.862, 60, AltitudeReference.Wgs84Ellipsoid, 10, 0)],
                500, 300, now, now);
            Vehicle = new VehicleSummary(
                "UAV-01", "UAV 01", "Q20N", "SN-01", "1.0", true,
                DeviceHealthState.Healthy, DeviceAvailabilityState.Available,
                VehicleFlightState.Docked, batteryPercent, 95, now, "DOCK-01");
            var telemetry = new VehicleTelemetry
            {
                VehicleId = Vehicle.Id,
                Timestamp = now,
                FlightState = VehicleFlightState.Docked,
                Armed = false,
                InAir = false,
                Latitude = 20.9912,
                Longitude = 105.8614,
                AltitudeMeters = 0,
                GroundSpeedMetersPerSecond = 0,
                HeadingDegrees = 0,
                BatteryPercent = batteryPercent,
                RemainingFlightTimeSeconds = remainingFlightTimeSeconds,
                RtkStatus = "FIXED",
                SatelliteCount = 18,
                LinkQualityPercent = 95,
                ControlLinkState = ConnectivityState.Connected,
                DataLinkState = ConnectivityState.Connected,
                FlightControllerHealth = DeviceHealthState.Healthy,
                MotorHealth = DeviceHealthState.Healthy,
                ControlAuthority = ControlAuthority.Autopilot,
                FailsafeActive = false,
                HomeDockId = "DOCK-01"
            };
            var dock = new DockSummary(
                "DOCK-01", "Dock 01", "Dock", "DSN-01", "1.0", true,
                DeviceHealthState.Healthy, DockOperationalState.ReadyForTakeoff, now,
                20.9912, 105.8614, 0, Vehicle.Id, Vehicle.Id);
            var dockTelemetry = new DockTelemetry
            {
                DockId = dock.Id,
                Timestamp = now,
                State = DockOperationalState.ReadyForTakeoff,
                DoorState = DockDoorState.Closed,
                ChargingState = DockChargingState.Completed,
                PowerState = DockPowerState.Grid,
                NetworkState = ConnectivityState.Connected,
                ControllerHealth = DeviceHealthState.Healthy,
                VehiclePositionState = DockVehiclePositionState.Aligned,
                PadClear = true,
                WeatherSafe = true,
                InternalTemperatureCelsius = 25,
                InternalHumidityPercent = 60,
                WindSpeedMetersPerSecond = 2,
                Raining = false,
                OccupiedVehicleId = Vehicle.Id
            };

            var gateway = new FakeGateway(Vehicle, telemetry, dock, dockTelemetry, uaDecision);
            var terrain = new FakeTerrainProvider(terrainHeight ?? ((_, _, _) => 0));
            var obstacles = new FakeObstacleProvider(obstacleHeightMeters);
            Service = new MissionPreflightService(
                new FakeMissionService(Mission),
                gateway,
                terrain,
                obstacles,
                Options.Create(new PreflightOptions()),
                NullLogger<MissionPreflightService>.Instance);
        }

        public MissionDefinition Mission { get; }
        public VehicleSummary Vehicle { get; }
        public MissionPreflightService Service { get; }
    }

    private sealed class FakeObstacleProvider(double obstacleHeightMeters) : IObstacleDataProvider
    {
        public Task<ObstacleProfile> SampleBuildingsAsync(
            IReadOnlyList<GeoCoordinate> positions,
            double horizontalBufferMeters,
            CancellationToken cancellationToken = default)
        {
            var hasObstacle = obstacleHeightMeters > 0;
            return Task.FromResult(new ObstacleProfile(
                "Fake OSM",
                DateTimeOffset.UtcNow,
                hasObstacle ? 1 : 0,
                positions.Select(position => new ObstacleSurfaceSample(
                    position.Latitude,
                    position.Longitude,
                    obstacleHeightMeters,
                    hasObstacle ? ["way/1"] : [])).ToArray()));
        }
    }

    private sealed class FakeTerrainProvider(Func<GeoCoordinate, int, int, double> height)
        : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(
            IReadOnlyList<GeoCoordinate> positions,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TerrainElevationSample>>(positions
                .Select((position, index) => new TerrainElevationSample(
                    position.Latitude, position.Longitude, height(position, index, positions.Count)))
                .ToArray());
    }

    private sealed class FakeMissionService(MissionDefinition mission) : IMissionService
    {
        public IReadOnlyCollection<MissionDefinition> GetMissions(string? vehicleId = null) => [mission];
        public MissionDefinition? GetMission(Guid missionId) => missionId == mission.Id ? mission : null;
        public MissionDefinition? GetActiveMission(string vehicleId) => vehicleId == mission.VehicleId ? mission : null;
        public MissionValidationResult Validate(SaveMissionDefinitionRequest request) => throw new NotSupportedException();
        public MissionDefinition Create(SaveMissionDefinitionRequest request) => throw new NotSupportedException();
        public MissionDefinition Update(Guid missionId, SaveMissionDefinitionRequest request) => throw new NotSupportedException();
        public MissionDefinition SetActive(Guid missionId) => throw new NotSupportedException();
        public MissionDefinition UnsetActive(Guid missionId) => throw new NotSupportedException();
        public void Delete(Guid missionId) => throw new NotSupportedException();
    }

    private sealed class FakeGateway(
        VehicleSummary vehicle,
        VehicleTelemetry telemetry,
        DockSummary dock,
        DockTelemetry dockTelemetry,
        PreflightDecision uaDecision) : IUaGateway
    {
        public IReadOnlyCollection<VehicleSummary> GetVehicles() => [vehicle];
        public VehicleSummary? GetVehicle(string vehicleId) => vehicleId == vehicle.Id ? vehicle : null;
        public VehicleTelemetry? GetTelemetry(string vehicleId) => vehicleId == vehicle.Id ? telemetry : null;
        public IReadOnlyCollection<DockSummary> GetDocks() => [dock];
        public DockSummary? GetDock(string dockId) => dockId == dock.Id ? dock : null;
        public DockTelemetry? GetDockTelemetry(string dockId) => dockId == dock.Id ? dockTelemetry : null;
        public IReadOnlyCollection<AvailableCommand> GetAvailableCommands(string vehicleId) => [];
        public IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null) => [];
        public VehicleCommand? GetCommandByIdempotency(string vehicleId, string type, string idempotencyKey) => null;
        public Task<UaPreflightResult> CheckPreflightAsync(MissionDefinition mission, CancellationToken cancellationToken) =>
            Task.FromResult(new UaPreflightResult(uaDecision, DateTimeOffset.UtcNow, "Fake UA result."));
        public Task<VehicleCommand> SendCommandAsync(string vehicleId, string commandType, string? idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<VehicleCommand> StartMissionAsync(MissionDefinition mission, Guid missionExecutionId, string? idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
