using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class ExecutionRoutePreflightTests
{
    [Fact]
    public async Task Every_amendment_checks_from_actual_position_and_includes_return()
    {
        var terrain = new Terrain(); var returning = new ReturnPlanner();
        var service = Service(terrain, new Buildings(_ => 0), returning);
        await service.CheckAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, Plan(Point(0, 0.002, 10)), default);
        Assert.Equal(Telemetry.Latitude, terrain.Positions[0].Latitude);
        Assert.Equal(Telemetry.Longitude, terrain.Positions[0].Longitude);
        Assert.True(returning.Called);
        Assert.Equal(0.002, returning.Start!.Longitude);
    }

    [Fact]
    public async Task Deleting_a_waypoint_cannot_create_a_shortcut_through_a_building()
    {
        var service = Service(new Terrain(), new Buildings(p => Math.Abs(p.Latitude) < 0.0001 && p.Longitude is > 0.0009 and < 0.0011 ? 100 : 0), new ReturnPlanner());
        // The intermediate detour has been removed; the proposed direct connection is obstructed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync(Telemetry,
            ReturnHomeRoutePlannerTests.Home, Plan(Point(0, 0.002)), default));
    }

    [Fact]
    public async Task Increasing_observation_time_can_be_rejected_for_insufficient_battery()
    {
        var service = Service(new Terrain(), new Buildings(_ => 0), new ReturnPlanner());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync(
            Telemetry with { RemainingFlightTimeSeconds = 100 }, ReturnHomeRoutePlannerTests.Home,
            Plan(Point(0, 0.002, 600)), default));
    }

    [Fact]
    public async Task Already_observed_time_is_not_charged_again_when_changing_total_dwell()
    {
        var point = Point(0, 0.004, 90);
        var plan = Plan(point) with { CurrentWaypointId = point.Id, Phase = "Observing", ObservedSeconds = 80 };
        await Service(new Terrain(), new Buildings(_ => 0), new ReturnPlanner()).CheckAsync(
            Telemetry with { Longitude = 0.004, RemainingFlightTimeSeconds = 100 }, ReturnHomeRoutePlannerTests.Home, plan, default);
    }

    [Fact]
    public async Task Missing_building_profile_and_failed_return_preflight_are_both_blocking()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(new Terrain(), new Buildings(_ => 0, true), new ReturnPlanner())
            .CheckAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, Plan(Point(0, 0.002)), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(new Terrain(), new Buildings(_ => 0), new ReturnPlanner(true))
            .CheckAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, Plan(Point(0, 0.002)), default));
    }

    [Fact]
    public async Task Terrain_relative_changes_cannot_exceed_home_altitude_limit()
    {
        var point = Point(0, 0.002) with { AltitudeReference = AltitudeReference.RelativeToTerrain, AltitudeMeters = 500 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(new Terrain(200), new Buildings(_ => 0), new ReturnPlanner())
            .CheckAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, Plan(point), default));
    }

    internal static VehicleTelemetry Telemetry => ReturnHomeRoutePlannerTests.Telemetry with { RemainingFlightTimeSeconds = 1080 };
    internal static MissionWaypoint Point(double latitude, double longitude, int hold = 0) =>
        new(1, latitude, longitude, 80, AltitudeReference.RelativeToHome, 10, hold, Guid.NewGuid());
    internal static ExecutionRouteState Plan(params MissionWaypoint[] points) => new(1, points, [], null, "Navigating", 0, []);
    private static ExecutionRoutePreflight Service(ITerrainElevationProvider terrain, IObstacleDataProvider buildings, IReturnHomeRoutePlanner returning) =>
        new(terrain, buildings, returning, Options.Create(new PreflightOptions()));

    private sealed class Terrain(double height = 100) : ITerrainElevationProvider
    {
        public IReadOnlyList<GeoCoordinate> Positions { get; private set; } = [];
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions, CancellationToken cancellationToken = default)
        { Positions = positions; return Task.FromResult<IReadOnlyList<TerrainElevationSample>>(positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, height)).ToArray()); }
    }
    private sealed class Buildings(Func<GeoCoordinate, double> height, bool incomplete = false) : IObstacleDataProvider
    {
        public Task<ObstacleProfile> SampleBuildingsAsync(IReadOnlyList<GeoCoordinate> positions, double horizontalBufferMeters, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ObstacleProfile("test", DateTimeOffset.UtcNow, 1, incomplete ? [] : positions.Select(p =>
                new ObstacleSurfaceSample(p.Latitude, p.Longitude, height(p), height(p) > 0 ? ["building"] : [])).ToArray()));
    }
    private sealed class ReturnPlanner(bool reject = false) : IReturnHomeRoutePlanner
    {
        public bool Called { get; private set; }
        public VehicleTelemetry? Start { get; private set; }
        public Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken)
        {
            Called = true; Start = telemetry;
            if (reject) throw new InvalidOperationException("Return corridor blocked");
            return Task.FromResult(new ReturnHomePlan([new(home.Latitude, home.Longitude, 80)], false));
        }
    }
}
