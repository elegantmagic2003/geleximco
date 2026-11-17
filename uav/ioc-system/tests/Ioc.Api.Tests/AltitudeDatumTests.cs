using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Tests;

public sealed class AltitudeDatumTests
{
    [Fact]
    public void Normalization_ignores_postgres_json_key_order_and_whitespace()
    {
        Assert.True(AltitudeDatumNormalizer.EquivalentJson("""{"AltitudeMeters":-15.4,"AltitudeReference":3}""",
            """{ "AltitudeReference": 3, "AltitudeMeters": -15.4 }"""));
    }

    [Fact]
    public void Absolute_height_does_not_add_home_height_again()
    {
        Assert.Equal(80, AltitudeDatumNormalizer.ConvertHeight(80, AltitudeReference.Wgs84Ellipsoid, 10));
        Assert.Equal(90, AltitudeDatumNormalizer.ConvertHeight(80, AltitudeReference.RelativeToHome, 10));
        Assert.Equal(90, AltitudeDatumNormalizer.ConvertHeight(90, AltitudeReference.Wgs84Ellipsoid, 10));
    }

    [Fact]
    public void Legacy_terrain_relative_values_need_actual_terrain_and_msl_is_never_guessed()
    {
        Assert.Equal(65, AltitudeDatumNormalizer.ConvertHeight(80, AltitudeReference.RelativeToTerrain, 10, -15));
        Assert.Throws<InvalidOperationException>(() => AltitudeDatumNormalizer.ConvertHeight(80, AltitudeReference.RelativeToTerrain, 10));
        Assert.Throws<InvalidOperationException>(() => AltitudeDatumNormalizer.ConvertHeight(80, AltitudeReference.MeanSeaLevel, 10));
    }

    [Fact]
    public void Negative_ellipsoid_heights_are_valid_and_roof_top_has_the_same_datum()
    {
        Assert.True(AltitudeDatum.IsValid(-15.4));
        Assert.False(AltitudeDatum.IsValid(double.NaN));
        Assert.Equal(24.6, AltitudeDatum.ObstacleTop(-15.4, 40), 6);
    }

    [Fact]
    public async Task Rth_uses_absolute_telemetry_and_returns_absolute_cruise_height()
    {
        var telemetry = ReturnHomeRoutePlannerTests.Telemetry with { AltitudeMeters = 80 };
        var planner = new ReturnHomeRoutePlanner(new Ground(10), new Buildings(),
            Microsoft.Extensions.Options.Options.Create(new PreflightOptions()));
        var plan = await planner.PlanAsync(telemetry, ReturnHomeRoutePlannerTests.Home with { EllipsoidHeightMeters = 10 }, default);
        Assert.Equal(80, Assert.Single(plan.Legs).AltitudeMeters);
    }

    [Fact]
    public void Waypoint_request_defaults_to_the_only_operational_datum()
    {
        var point = System.Text.Json.JsonSerializer.Deserialize<MissionWaypointInput>("""{"Latitude":20,"Longitude":105,"AltitudeMeters":80}""");
        Assert.Equal(AltitudeReference.Wgs84Ellipsoid, point!.AltitudeReference);
        Assert.Equal(80, point.AltitudeMeters);
    }

    private sealed class Ground(double height) : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TerrainElevationSample>>(positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, height)).ToArray());
    }
    private sealed class Buildings : IObstacleDataProvider
    {
        public Task<ObstacleProfile> SampleBuildingsAsync(IReadOnlyList<GeoCoordinate> positions, double horizontalBufferMeters, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ObstacleProfile("test", DateTimeOffset.UtcNow, 0,
                positions.Select(p => new ObstacleSurfaceSample(p.Latitude, p.Longitude, 0, [])).ToArray()));
    }
}
