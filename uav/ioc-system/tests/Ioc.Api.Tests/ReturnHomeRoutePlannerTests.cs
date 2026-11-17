using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class ReturnHomeRoutePlannerTests
{
    internal static readonly DockSummary Home = new("HOME", "Home", "Dock", "SN", "1", true,
        DeviceHealthState.Healthy, DockOperationalState.ReadyForTakeoff, DateTimeOffset.UtcNow,
        0, 0.004, 100, "UAV", "UAV");
    internal static VehicleTelemetry Telemetry => new()
    {
        VehicleId = "UAV", Timestamp = DateTimeOffset.UtcNow, FlightState = VehicleFlightState.Holding,
        Armed = true, InAir = true, Latitude = 0, Longitude = 0, AltitudeMeters = 180,
        GroundSpeedMetersPerSecond = 0, HeadingDegrees = 0, BatteryPercent = 90,
        RtkStatus = "FIXED", SatelliteCount = 18, LinkQualityPercent = 95, HomeDockId = "HOME",
        ControlLinkState = ConnectivityState.Connected, DataLinkState = ConnectivityState.Connected,
        FlightControllerHealth = DeviceHealthState.Healthy, MotorHealth = DeviceHealthState.Healthy,
        ControlAuthority = ControlAuthority.Autopilot, FailsafeActive = false
    };

    [Fact]
    public async Task Clear_return_uses_current_height_and_actual_position_without_mission_definition()
    {
        var plan = await Planner().PlanAsync(Telemetry, Home, default);
        Assert.False(plan.IsDetour);
        Assert.Equal(new ReturnHomeLeg(Home.Latitude, Home.Longitude, 180), Assert.Single(plan.Legs));
    }

    [Fact]
    public async Task Building_on_direct_corridor_causes_safe_climb_before_return()
    {
        var plan = await Planner(building: p => AtMiddle(p) ? 120 : 0).PlanAsync(Telemetry, Home, default);
        Assert.False(plan.IsDetour);
        Assert.Equal(235, plan.Legs[0].AltitudeMeters);
    }

    [Fact]
    public async Task Terrain_ridge_also_raises_the_return_corridor()
    {
        var plan = await Planner(ground: p => AtMiddle(p) ? 220 : 100).PlanAsync(Telemetry, Home, default);
        Assert.Equal(250, plan.Legs[0].AltitudeMeters);
    }

    [Fact]
    public async Task Wall_above_altitude_limit_is_bypassed_and_every_detour_leg_is_sampled()
    {
        var plan = await Planner(building: p => AtMiddle(p) && Math.Abs(p.Latitude) < 0.0001 ? 600 : 0)
            .PlanAsync(Telemetry, Home, default);
        Assert.True(plan.IsDetour);
        Assert.Equal(3, plan.Legs.Count);
        Assert.All(plan.Legs, leg => Assert.Equal(180, leg.AltitudeMeters));
        Assert.True(Math.Abs(plan.Legs[0].Latitude) > 0.0001);
        Assert.Equal(Home.Latitude, plan.Legs[^1].Latitude);
        Assert.Equal(Home.Longitude, plan.Legs[^1].Longitude);
    }

    [Fact]
    public async Task No_safe_corridor_does_not_fall_back_to_unchecked_direct_flight()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Planner(building: p => AtMiddle(p) ? 600 : 0).PlanAsync(Telemetry, Home, default));
    }

    [Fact]
    public async Task Obstructed_start_cannot_be_escaped_by_climbing_through_a_roof()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Planner(building: p => p.Longitude < 0.0001 ? 120 : 0).PlanAsync(Telemetry, Home, default));
    }

    [Fact]
    public async Task Obstructed_landing_column_is_rejected_even_if_cruise_can_clear_it()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Planner(building: p => p.Longitude > 0.0039 ? 10 : 0).PlanAsync(Telemetry, Home, default));
    }

    [Fact]
    public async Task Missing_obstacle_data_is_not_treated_as_no_buildings()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Planner(incomplete: true).PlanAsync(Telemetry, Home, default));
    }

    [Fact]
    public async Task Stale_telemetry_is_rejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner().PlanAsync(
            Telemetry with { Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1) }, Home, default));
    }

    [Fact]
    public async Task Oversized_route_is_not_accepted_by_silently_coarsening_sample_spacing()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner().PlanAsync(
            Telemetry with { Longitude = 1 }, Home, default));
    }

    private static bool AtMiddle(GeoCoordinate point) => point.Longitude is > 0.0015 and < 0.0025;

    private static ReturnHomeRoutePlanner Planner(Func<GeoCoordinate, double>? building = null,
        Func<GeoCoordinate, double>? ground = null, bool incomplete = false) => new(
            new Terrain(ground ?? (_ => 100)), new Buildings(building ?? (_ => 0), incomplete),
            Options.Create(new PreflightOptions()));

    private sealed class Terrain(Func<GeoCoordinate, double> ground) : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TerrainElevationSample>>(
                positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, ground(p))).ToArray());
    }

    private sealed class Buildings(Func<GeoCoordinate, double> height, bool incomplete) : IObstacleDataProvider
    {
        public Task<ObstacleProfile> SampleBuildingsAsync(IReadOnlyList<GeoCoordinate> positions, double horizontalBufferMeters,
            CancellationToken cancellationToken = default) => Task.FromResult(new ObstacleProfile("test",
                DateTimeOffset.UtcNow, 1, incomplete ? [] : positions.Select(p => new ObstacleSurfaceSample(
                    p.Latitude, p.Longitude, height(p), height(p) > 0 ? ["building"] : [])).ToArray()));
    }
}
