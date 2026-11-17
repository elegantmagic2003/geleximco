using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Tests;

public sealed class DockTerrainSynchronizerTests
{
    [Fact]
    public void Grounded_snapshot_uses_real_ellipsoid_height_without_faking_msl_or_telemetry_freshness()
    {
        var before = ExecutionRoutePreflightTests.Telemetry with { InAir = false, AltitudeMeters = 0, FlightState = VehicleFlightState.Docked };
        var after = DockTerrainSynchronizer.AlignGroundedTelemetry(before, -15.4, 0);
        Assert.Equal(-15.4, after.EllipsoidHeightMeters);
        Assert.Equal(-15.4, after.TerrainElevationMeters);
        Assert.Equal(-15.4, after.AltitudeMeters);
        Assert.Equal(0, after.TerrainClearanceMeters);
        Assert.Null(after.AmslAltitudeMeters);
        Assert.Equal(before.Timestamp, after.Timestamp);
    }

    [Fact]
    public void Airborne_or_uncertain_snapshot_cannot_have_its_home_datum_changed()
    {
        Assert.Throws<InvalidOperationException>(() => DockTerrainSynchronizer.AlignGroundedTelemetry(ExecutionRoutePreflightTests.Telemetry, 10, 100));
        Assert.Throws<InvalidOperationException>(() => DockTerrainSynchronizer.AlignGroundedTelemetry(
            ExecutionRoutePreflightTests.Telemetry with { InAir = false, AltitudeMeters = 100, FlightState = VehicleFlightState.Holding }, 10, 100));
    }
}
