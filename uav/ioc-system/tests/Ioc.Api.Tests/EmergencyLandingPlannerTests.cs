using System.Xml.Linq;
using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class EmergencyLandingPlannerTests
{
    private const string Map = """
        <osm>
          <node id="1" lat="-.0003" lon="-.0003"/><node id="2" lat="-.0003" lon=".0003"/>
          <node id="3" lat=".0003" lon=".0003"/><node id="4" lat=".0003" lon="-.0003"/>
          <way id="water"><nd ref="1"/><nd ref="2"/><nd ref="3"/><nd ref="4"/><nd ref="1"/><tag k="natural" v="water"/></way>
          <node id="5" lat="-.0005" lon=".00035"/><node id="6" lat="-.0005" lon=".0015"/>
          <node id="7" lat=".0005" lon=".0015"/><node id="8" lat=".0005" lon=".00035"/>
          <way id="grass"><nd ref="5"/><nd ref="6"/><nd ref="7"/><nd ref="8"/><nd ref="5"/><tag k="landuse" v="grass"/></way>
        </osm>
        """;
    private static VehicleTelemetry Telemetry => ReturnHomeRoutePlannerTests.Telemetry with { RemainingFlightTimeSeconds = 100 };

    [Fact]
    public async Task Selects_nearest_sampled_dry_open_area_instead_of_water_and_allows_low_reserve_emergency()
    {
        var target = await Planner().PlanAsync(Telemetry with { BatteryPercent = 5 }, ReturnHomeRoutePlannerTests.Home, default);
        Assert.InRange(target.Longitude, .0004, .0006);
        Assert.InRange(Math.Abs(target.Latitude), 0, .0001);
        Assert.Equal(100, target.AltitudeMeters);
        Assert.Equal("OSM way/grass", target.Source);
    }

    [Theory]
    [InlineData("<osm/>")]
    [InlineData("<html/>")]
    public async Task Unknown_or_invalid_map_is_not_assumed_to_be_suitable_ground(string map)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner(map).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default));
    }

    [Fact]
    public async Task Incomplete_restricted_multipolygon_is_rejected_but_distant_route_members_do_not_block_local_search()
    {
        var route = Map.Replace("</osm>", "<relation id='r'><member type='way' ref='outside'/><tag k='type' v='route'/><tag k='railway' v='construction'/></relation></osm>");
        Assert.Equal("OSM way/grass", (await Planner(route).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default)).Source);
        var water = Map.Replace("</osm>", "<relation id='r'><member type='way' ref='outside'/><tag k='type' v='multipolygon'/><tag k='natural' v='water'/></relation></osm>");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner(water).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default));
    }

    [Theory]
    [InlineData("natural", "water")]
    [InlineData("building", "yes")]
    [InlineData("highway", "residential")]
    public async Task Restricted_surface_overlapping_open_ground_is_never_selected(string key, string value)
    {
        var map = Map.Replace("</osm>", $"""
            <way id="restricted"><nd ref="5"/><nd ref="6"/><nd ref="7"/><nd ref="8"/><nd ref="5"/><tag k="{key}" v="{value}"/></way></osm>
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner(map).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default));
    }

    [Fact]
    public async Task Steep_landing_surface_or_blocked_approach_is_rejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner(slope: true).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner(blocked: true).PlanAsync(Telemetry, ReturnHomeRoutePlannerTests.Home, default));
    }

    [Fact]
    public async Task A_candidate_must_be_reachable_before_remaining_flight_time_runs_out()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner().PlanAsync(Telemetry with { RemainingFlightTimeSeconds = 5 }, ReturnHomeRoutePlannerTests.Home, default));
    }

    [Fact]
    public async Task Clear_registered_home_pad_is_considered_when_no_open_area_is_mapped()
    {
        var target = await Planner("<osm/>").PlanAsync(Telemetry,
            ReturnHomeRoutePlannerTests.Home with { Longitude = .001 }, default);
        Assert.Equal(.001, target.Longitude, 8);
        Assert.Contains("Home Dock", target.Source);
    }

    [Fact]
    public async Task Already_above_a_verified_pad_can_descend_without_cruise_clearance_or_climbing()
    {
        var target = await Planner("<osm/>").PlanAsync(Telemetry with { AltitudeMeters = 105 },
            ReturnHomeRoutePlannerTests.Home with { Longitude = 0 }, default);
        Assert.Equal(0, target.Longitude);
        Assert.Equal(100, target.AltitudeMeters);
    }

    [Fact]
    public async Task Failed_site_search_does_not_descend_or_claim_a_completed_land()
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new UnusedReturn(), 1000,
            landingPlanner: new FixedLanding(null));
        var command = await fixture.Gateway.SendCommandAsync("UAV", "LAND", "land", default);
        await ReturnHomeCommandTests.WaitFor(() => fixture.Store.Commands[command.Id].Status == CommandStatus.Failed);
        Assert.True(fixture.Gateway.GetTelemetry("UAV")!.InAir);
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
        Assert.Null(fixture.Gateway.GetTelemetry("UAV")!.LandingTarget);
        Assert.All(fixture.Store.History, t => Assert.Equal(180, t.AltitudeMeters));
    }

    [Fact]
    public async Task Land_publishes_target_and_reaches_it_before_starting_descent()
    {
        var target = new LandingTarget(0, .0005, 100, "OSM verified test area");
        using var fixture = new ReturnHomeCommandTests.Fixture(new UnusedReturn(), 1000,
            landingPlanner: new FixedLanding(target));
        var command = await fixture.Gateway.SendCommandAsync("UAV", "LAND", "land", default);
        await ReturnHomeCommandTests.WaitFor(() => fixture.Store.Commands[command.Id].Status == CommandStatus.Completed);
        Assert.Contains(fixture.Store.History, t => t.LandingTarget == target && t.Longitude == 0 && t.AltitudeMeters == 180);
        Assert.All(fixture.Store.History.Where(t => t.AltitudeMeters < 180), t => Assert.Equal(target.Longitude, t.Longitude));
        Assert.Equal(target, fixture.Gateway.GetTelemetry("UAV")!.LandingTarget);
        Assert.False(fixture.Gateway.GetTelemetry("UAV")!.InAir);
    }

    private static EmergencyLandingPlanner Planner(string map = Map, bool slope = false, bool blocked = false) =>
        new(new MapData(map), new Terrain(slope), new Obstacles(blocked), Options.Create(new PreflightOptions()));

    private sealed class MapData(string map) : ILandingMapData
    {
        public Task<XDocument> ReadAsync(BuildingDataBounds bounds, CancellationToken cancellationToken) => Task.FromResult(XDocument.Parse(map));
    }
    private sealed class Terrain(bool slope) : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TerrainElevationSample>>(positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, 100 + (slope ? 20000 * p.Longitude : 0))).ToArray());
    }
    private sealed class Obstacles(bool blocked) : IObstacleDataProvider
    {
        public Task<ObstacleProfile> SampleBuildingsAsync(IReadOnlyList<GeoCoordinate> positions, double horizontalBufferMeters, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ObstacleProfile("test", DateTimeOffset.UtcNow, blocked ? 1 : 0,
                positions.Select(p => new ObstacleSurfaceSample(p.Latitude, p.Longitude, blocked ? 100 : 0, blocked ? ["roof"] : [])).ToArray()));
    }
    private sealed class UnusedReturn : IReturnHomeRoutePlanner
    {
        public Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class FixedLanding(LandingTarget? target) : IEmergencyLandingPlanner
    {
        public Task<LandingTarget> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken) =>
            target is null ? throw new InvalidOperationException("No suitable landing site") : Task.FromResult(target);
    }
}
