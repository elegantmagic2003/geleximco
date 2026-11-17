using Ioc.Api.Domain;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed record ReturnHomeLeg(double Latitude, double Longitude, double AltitudeMeters);
public sealed record ReturnHomePlan(IReadOnlyList<ReturnHomeLeg> Legs, bool IsDetour);

public interface IReturnHomeRoutePlanner
{
    Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken);
}

public sealed class ReturnHomeRoutePlanner(
    ITerrainElevationProvider terrain, IObstacleDataProvider obstacles,
    IOptions<PreflightOptions> options) : IReturnHomeRoutePlanner
{
    private readonly PreflightOptions _options = options.Value;

    public async Task<ReturnHomePlan> PlanAsync(
        VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken)
    {
        if (telemetry.HomeDockId != home.Id || telemetry.AltitudeReference != AltitudeReference.RelativeToHome ||
            !double.IsFinite(telemetry.AltitudeMeters) ||
            (DateTimeOffset.UtcNow - telemetry.Timestamp).TotalSeconds > _options.MaximumTelemetryAgeSeconds)
            throw new InvalidOperationException("RTH needs current telemetry in the Home Dock altitude reference. UAV remains holding.");

        var start = new GeoCoordinate(telemetry.Latitude, telemetry.Longitude);
        var end = new GeoCoordinate(home.Latitude, home.Longitude);
        if (!ValidCoordinate(start) || !ValidCoordinate(end) || !double.IsFinite(home.EllipsoidHeightMeters))
            throw new InvalidOperationException("RTH coordinates or Home Dock height are invalid. UAV remains holding.");
        var initialHeight = home.EllipsoidHeightMeters + telemetry.AltitudeMeters;
        var minimumHeight = home.EllipsoidHeightMeters + Math.Max(telemetry.AltitudeMeters, _options.ReturnToHomeAltitudeMeters);
        if (_options.MaximumReturnHomeAltitudeMeters <= 0 || _options.ObstacleSampleSpacingMeters <= 0)
            throw new InvalidOperationException("RTH planning limits are invalid. UAV remains holding.");

        foreach (var nodes in CandidatePaths(start, end))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var positions = Sample(nodes);
            if (positions is null) continue;
            // Missing terrain/OSM data must never be interpreted as an obstacle-free corridor.
            var (elevations, profile) = await FlightCorridorPreflight.SampleAsync(
                terrain, obstacles, positions, _options.ObstacleHorizontalBufferMeters, cancellationToken);
            var height = minimumHeight;
            var startSafeHeight = elevations[0].EllipsoidHeightMeters + _options.MinimumTerrainClearanceMeters;
            for (var index = 0; index < positions.Count; index++)
            {
                height = Math.Max(height, elevations[index].EllipsoidHeightMeters + _options.MinimumTerrainClearanceMeters);
                if (profile.Samples[index].ObstacleIds.Count == 0) continue;
                var roof = elevations[index].EllipsoidHeightMeters + profile.Samples[index].MaximumHeightAboveGroundMeters;
                height = Math.Max(height, roof + _options.MinimumObstacleClearanceMeters);
                if (index == 0) startSafeHeight = Math.Max(startSafeHeight, roof + _options.MinimumObstacleClearanceMeters);
            }
            // Climb in place before translating; do not plan a climb through a mapped roof.
            if (initialHeight + 0.01 < startSafeHeight)
                throw new InvalidOperationException("RTH cannot validate the initial climb corridor. UAV remains holding.");
            var homeSurface = elevations[^1].EllipsoidHeightMeters + profile.Samples[^1].MaximumHeightAboveGroundMeters;
            if (homeSurface > home.EllipsoidHeightMeters + 1)
                throw new InvalidOperationException("RTH landing column is obstructed or Home Dock height is inconsistent. UAV remains holding.");
            if (height > home.EllipsoidHeightMeters + _options.MaximumReturnHomeAltitudeMeters) continue;
            return new ReturnHomePlan(nodes.Skip(1).Select(position => new ReturnHomeLeg(
                position.Latitude, position.Longitude, height - home.EllipsoidHeightMeters)).ToArray(), nodes.Count > 2);
        }
        throw new InvalidOperationException("No RTH corridor passed terrain/building preflight within the configured altitude and detour limits. UAV remains holding.");
    }

    private IReadOnlyList<GeoCoordinate>? Sample(IReadOnlyList<GeoCoordinate> nodes)
    {
        var result = new List<GeoCoordinate> { nodes[0] };
        var spacing = Math.Max(1, Math.Min(_options.TerrainSampleSpacingMeters, _options.ObstacleSampleSpacingMeters));
        for (var index = 1; index < nodes.Count; index++)
        {
            var start = nodes[index - 1];
            var end = nodes[index];
            var steps = Math.Max(1, (int)Math.Ceiling(Distance(start, end) / spacing));
            if (steps > _options.MaximumTerrainSamples - result.Count) return null;
            for (var step = 1; step <= steps; step++)
            {
                var fraction = step / (double)steps;
                result.Add(new GeoCoordinate(start.Latitude + (end.Latitude - start.Latitude) * fraction,
                    start.Longitude + (end.Longitude - start.Longitude) * fraction));
            }
        }
        return result;
    }

    private IEnumerable<IReadOnlyList<GeoCoordinate>> CandidatePaths(GeoCoordinate start, GeoCoordinate end)
    {
        yield return new[] { start, end };
        var latitudeScale = 111_320d;
        var longitudeScale = latitudeScale * Math.Cos((start.Latitude + end.Latitude) / 2 * Math.PI / 180);
        if (Math.Abs(longitudeScale) < 1) yield break;
        var dx = (end.Longitude - start.Longitude) * longitudeScale;
        var dy = (end.Latitude - start.Latitude) * latitudeScale;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) yield break;
        foreach (var offset in new[] { 50d, 150d, 300d })
        {
            if (offset > _options.MaximumReturnHomeDetourMeters) continue;
            foreach (var sign in new[] { -1, 1 })
            {
                // Two bends create a parallel corridor rather than rejoining a central obstruction.
                var first = new GeoCoordinate(start.Latitude - sign * dx / length * offset / latitudeScale,
                    start.Longitude + sign * dy / length * offset / longitudeScale);
                var last = new GeoCoordinate(end.Latitude - sign * dx / length * offset / latitudeScale,
                    end.Longitude + sign * dy / length * offset / longitudeScale);
                if (ValidCoordinate(first) && ValidCoordinate(last)) yield return new[] { start, first, last, end };
            }
        }
    }

    private static bool ValidCoordinate(GeoCoordinate point) => double.IsFinite(point.Latitude) &&
        double.IsFinite(point.Longitude) && point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180;

    private static double Distance(GeoCoordinate start, GeoCoordinate end)
    {
        var lat1 = start.Latitude * Math.PI / 180;
        var lat2 = end.Latitude * Math.PI / 180;
        var dLat = lat2 - lat1;
        var dLon = (end.Longitude - start.Longitude) * Math.PI / 180;
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
