using Ioc.Api.Domain;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public interface IExecutionRoutePreflight
{
    Task CheckAsync(VehicleTelemetry telemetry, DockSummary home, ExecutionRouteState plan,
        CancellationToken cancellationToken);
}

public sealed class ExecutionRoutePreflight(ITerrainElevationProvider terrain, IObstacleDataProvider obstacles,
    IReturnHomeRoutePlanner returnPlanner, IOptions<PreflightOptions> options) : IExecutionRoutePreflight
{
    private readonly PreflightOptions _options = options.Value;

    public async Task CheckAsync(VehicleTelemetry telemetry, DockSummary home, ExecutionRouteState plan,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        ValidateWaypoints(plan.Waypoints);
        if (!telemetry.InAir || telemetry.HomeDockId != home.Id ||
            telemetry.AltitudeReference != AltitudeReference.RelativeToHome ||
            !double.IsFinite(telemetry.AltitudeMeters) ||
            !ValidPosition(telemetry.Latitude, telemetry.Longitude) ||
            (DateTimeOffset.UtcNow - telemetry.Timestamp).TotalSeconds > _options.MaximumTelemetryAgeSeconds ||
            telemetry.ControlLinkState is not (ConnectivityState.Connected or ConnectivityState.Degraded) ||
            telemetry.DataLinkState is not (ConnectivityState.Connected or ConnectivityState.Degraded) ||
            telemetry.FlightControllerHealth is DeviceHealthState.Critical or DeviceHealthState.Unknown ||
            telemetry.MotorHealth is DeviceHealthState.Critical or DeviceHealthState.Unknown || telemetry.FailsafeActive)
            throw new InvalidOperationException("Live route preflight requires fresh, healthy airborne telemetry and a valid control link.");

        var pending = plan.Waypoints.Where(p => !plan.CompletedWaypointIds.Contains(p.Id)).ToArray();
        var nodes = new List<(GeoCoordinate Position, double Altitude, AltitudeReference Reference)>
        { (new(telemetry.Latitude, telemetry.Longitude), telemetry.AltitudeMeters, AltitudeReference.RelativeToHome) };
        nodes.AddRange(pending.Select(p => (new GeoCoordinate(p.Latitude, p.Longitude), p.AltitudeMeters, p.AltitudeReference)));
        var positions = new List<GeoCoordinate> { nodes[0].Position };
        var segments = new List<(int From, int To, double Fraction)> { (0, 0, 0) };
        var nodeIndices = new List<int> { 0 };
        var seconds = 0d;
        var spacing = Math.Max(1, Math.Min(_options.TerrainSampleSpacingMeters, _options.ObstacleSampleSpacingMeters));
        for (var index = 1; index < nodes.Count; index++)
        {
            var from = nodes[index - 1].Position;
            var to = nodes[index].Position;
            var distance = Distance(from, to);
            var steps = Math.Max(1, (int)Math.Ceiling(distance / spacing));
            if (steps > _options.MaximumTerrainSamples - positions.Count)
                throw new InvalidOperationException("Live route exceeds the preflight sampling limit; shorten the remaining route.");
            for (var step = 1; step <= steps; step++)
            {
                var fraction = step / (double)steps;
                positions.Add(new(from.Latitude + (to.Latitude - from.Latitude) * fraction,
                    from.Longitude + (to.Longitude - from.Longitude) * fraction));
                segments.Add((index - 1, index, fraction));
            }
            nodeIndices.Add(positions.Count - 1);
            seconds += distance / pending[index - 1].SpeedMetersPerSecond;
            seconds += Math.Max(0, pending[index - 1].HoldSeconds -
                (pending[index - 1].Id == plan.CurrentWaypointId ? plan.ObservedSeconds : 0));
        }
        var (elevations, buildings) = await FlightCorridorPreflight.SampleAsync(
            terrain, obstacles, positions, _options.ObstacleHorizontalBufferMeters, cancellationToken);
        var heights = nodes.Select((node, index) => node.Reference switch
        {
            AltitudeReference.RelativeToHome => home.EllipsoidHeightMeters + node.Altitude,
            AltitudeReference.RelativeToTerrain => elevations[nodeIndices[index]].EllipsoidHeightMeters + node.Altitude,
            AltitudeReference.Wgs84Ellipsoid => node.Altitude,
            _ => throw new InvalidOperationException("MSL live route changes require a configured geoid model.")
        }).ToArray();
        if (heights.Any(height => !double.IsFinite(height) || height < home.EllipsoidHeightMeters + 10 || height > home.EllipsoidHeightMeters + 500))
            throw new InvalidOperationException("Live route exceeds the simulator altitude envelope relative to Home Dock.");
        for (var index = 1; index < heights.Length; index++)
        {
            // Add a conservative vertical allowance as well as the horizontal flight time.
            seconds += Math.Abs(heights[index] - heights[index - 1]) / 5;
        }
        for (var index = 0; index < positions.Count; index++)
        {
            var segment = segments[index];
            var height = heights[segment.From] + (heights[segment.To] - heights[segment.From]) * segment.Fraction;
            if (height - elevations[index].EllipsoidHeightMeters + 0.01 < _options.MinimumTerrainClearanceMeters)
                throw new InvalidOperationException("Live route preflight rejected: insufficient terrain clearance on the remaining route.");
            if (buildings.Samples[index].ObstacleIds.Count > 0 &&
                height - elevations[index].EllipsoidHeightMeters - buildings.Samples[index].MaximumHeightAboveGroundMeters + 0.01 < _options.MinimumObstacleClearanceMeters)
                throw new InvalidOperationException("Live route preflight rejected: a mapped building blocks the remaining route.");
        }
        var last = nodes[^1].Position;
        var returnStart = telemetry with { Latitude = last.Latitude, Longitude = last.Longitude,
            AltitudeMeters = heights[^1] - home.EllipsoidHeightMeters, Timestamp = DateTimeOffset.UtcNow };
        var returnPlan = await returnPlanner.PlanAsync(returnStart, home, cancellationToken);
        var previous = last;
        var altitude = returnStart.AltitudeMeters;
        foreach (var leg in returnPlan.Legs)
        {
            var next = new GeoCoordinate(leg.Latitude, leg.Longitude);
            seconds += Distance(previous, next) / Math.Max(1, _options.ReturnToHomeSpeedMetersPerSecond);
            seconds += Math.Abs(leg.AltitudeMeters - altitude) / 5;
            previous = next;
            altitude = leg.AltitudeMeters;
        }
        seconds += altitude / 5 + _options.TakeoffAndLandingAllowanceSeconds + (DateTimeOffset.UtcNow - startedAt).TotalSeconds;
        if (telemetry.RemainingFlightTimeSeconds is not > 0 || !double.IsFinite(telemetry.BatteryPercent) ||
            telemetry.BatteryPercent * (1 - seconds / telemetry.RemainingFlightTimeSeconds.Value) < _options.RequiredBatteryReservePercent)
            throw new InvalidOperationException("Live route preflight rejected: insufficient projected battery reserve, including return to Home Dock.");
    }

    public static void ValidateWaypoints(IReadOnlyList<MissionWaypoint> waypoints)
    {
        if (waypoints is null || waypoints.Count > 100 || waypoints.Any(p => p is null || p.Id == Guid.Empty) ||
            waypoints.Select(p => p.Id).Distinct().Count() != waypoints.Count)
            throw new ArgumentException("Execution waypoints need unique stable IDs; at most 100 points are allowed.");
        foreach (var point in waypoints)
            if (!ValidPosition(point.Latitude, point.Longitude) || !double.IsFinite(point.AltitudeMeters) ||
                point.AltitudeMeters is < 10 or > 500 || !double.IsFinite(point.SpeedMetersPerSecond) ||
                point.SpeedMetersPerSecond is < 1 or > 30 || point.HoldSeconds is < 0 or > 600 ||
                point.AltitudeReference is not (AltitudeReference.RelativeToHome or AltitudeReference.RelativeToTerrain))
                throw new ArgumentException("Invalid execution waypoint: check coordinates, altitude reference, altitude 10–500 m, speed 1–30 m/s and dwell 0–600 s.");
    }

    private static bool ValidPosition(double lat, double lon) => double.IsFinite(lat) && double.IsFinite(lon) &&
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180;
    internal static double Distance(GeoCoordinate a, GeoCoordinate b)
    {
        var lat1 = a.Latitude * Math.PI / 180;
        var lat2 = b.Latitude * Math.PI / 180;
        var sin = Math.Pow(Math.Sin((lat2 - lat1) / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) *
            Math.Pow(Math.Sin((b.Longitude - a.Longitude) * Math.PI / 360), 2);
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(sin, 0, 1)));
    }
}
