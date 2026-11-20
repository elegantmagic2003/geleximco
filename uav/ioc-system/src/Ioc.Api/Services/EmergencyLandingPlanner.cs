using System.Globalization;
using System.Xml.Linq;
using Ioc.Api.Domain;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Distance;

namespace Ioc.Api.Services;

public interface IEmergencyLandingPlanner
{
    Task<LandingTarget> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken);
}

// Selects only mapped open ground or the registered Home pad. Missing map coverage
// is not evidence that a location is dry, unoccupied or suitable for landing.
public sealed class EmergencyLandingPlanner(ILandingMapData mapData, ITerrainElevationProvider terrain,
    IObstacleDataProvider obstacles, IOptions<PreflightOptions> flightOptions) : IEmergencyLandingPlanner
{
    private readonly PreflightOptions _flight = flightOptions.Value;
    private readonly GeometryFactory _geometry = new();

    public async Task<LandingTarget> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var radius = _flight.EmergencyLandingSearchRadiusMeters;
        var pad = _flight.EmergencyLandingPadRadiusMeters;
        if (!telemetry.InAir || telemetry.AltitudeReference != AltitudeReference.Wgs84Ellipsoid ||
            !AltitudeDatum.IsValid(telemetry.AltitudeMeters) ||
            !double.IsFinite(telemetry.Latitude) || !double.IsFinite(telemetry.Longitude) ||
            Math.Abs(telemetry.Latitude) >= 85 || Math.Abs(telemetry.Longitude) > 180 ||
            (started - telemetry.Timestamp).TotalSeconds > _flight.MaximumTelemetryAgeSeconds ||
            telemetry.RemainingFlightTimeSeconds is not > 0 || !double.IsFinite(telemetry.BatteryPercent) || telemetry.BatteryPercent <= 0 ||
            !double.IsFinite(radius) || radius is <= 0 or > 1000 || !double.IsFinite(pad) || pad < 3 || pad >= radius ||
            !double.IsFinite(_flight.EmergencyLandingMaximumSlopeDegrees) || _flight.EmergencyLandingMaximumSlopeDegrees is <= 0 or > 15 ||
            !double.IsFinite(_flight.EmergencyLandingSpeedMetersPerSecond) || _flight.EmergencyLandingSpeedMetersPerSecond is < 1 or > 15)
            throw new InvalidOperationException("Emergency landing needs fresh airborne telemetry, remaining flight time and valid search limits.");

        var longitudeScale = 111_320 * Math.Cos(telemetry.Latitude * Math.PI / 180);
        Coordinate Project(double latitude, double longitude) =>
            new((longitude - telemetry.Longitude) * longitudeScale, (latitude - telemetry.Latitude) * 111_320);
        GeoCoordinate Position(Coordinate point) => new(telemetry.Latitude + point.Y / 111_320,
            telemetry.Longitude + point.X / longitudeScale);
        var extent = radius + pad + 25;
        var southWest = Position(new(-extent, -extent));
        var northEast = Position(new(extent, extent));
        var document = await mapData.ReadAsync(new(southWest.Latitude, southWest.Longitude, northEast.Latitude, northEast.Longitude), cancellationToken);
        var root = document.Root ?? throw new InvalidOperationException("Landing surface map is empty.");
        if (root.Name != "osm") throw new InvalidOperationException("Landing surface response is not an OSM map.");
        static Dictionary<string, string> Tags(XElement element) => element.Elements("tag")
            .Where(t => t.Attribute("k") is not null && t.Attribute("v") is not null)
            .ToDictionary(t => (string)t.Attribute("k")!, t => (string)t.Attribute("v")!);
        var nodes = root.Elements("node").ToDictionary(n => (string)n.Attribute("id")!, n =>
            Project(double.Parse((string)n.Attribute("lat")!, CultureInfo.InvariantCulture),
                double.Parse((string)n.Attribute("lon")!, CultureInfo.InvariantCulture)));
        var ways = root.Elements("way").ToDictionary(w => (string)w.Attribute("id")!);
        Geometry Shape(XElement way)
        {
            var refs = way.Elements("nd").Select(n => (string)n.Attribute("ref")!).ToArray();
            if (refs.Length < 2 || refs.Any(id => !nodes.ContainsKey(id)))
                throw new InvalidOperationException("Landing map geometry is incomplete; UAV remains holding.");
            var coordinates = refs.Select(id => nodes[id]).ToArray();
            Geometry shape = refs.Length >= 4 && refs[0] == refs[^1]
                ? _geometry.CreatePolygon(coordinates) : _geometry.CreateLineString(coordinates);
            if (!shape.IsValid) throw new InvalidOperationException("Landing map geometry is invalid; UAV remains holding.");
            return shape;
        }
        var blocked = new List<Geometry>();
        var open = new List<(string Source, Geometry Area)>();
        static bool Water(Dictionary<string, string> tags) => tags.GetValueOrDefault("natural") is "water" or "wetland" or "coastline" ||
            tags.ContainsKey("waterway") || tags.GetValueOrDefault("landuse") is "reservoir" or "basin";
        static bool Restricted(Dictionary<string, string> tags) => Water(tags) || tags.ContainsKey("building") ||
            tags.ContainsKey("highway") || tags.ContainsKey("railway") || tags.ContainsKey("aeroway") ||
            tags.GetValueOrDefault("power") is "line" or "minor_line" or "substation" ||
            tags.GetValueOrDefault("natural") is "wood" or "tree_row" ||
            tags.GetValueOrDefault("landuse") is "forest" or "construction" or "industrial" or "cemetery";
        foreach (var (id, way) in ways)
        {
            var tags = Tags(way);
            if (Restricted(tags))
            {
                var shape = Shape(way);
                // Wider exclusion around mapped waterways and roads, beyond the pad radius.
                blocked.Add(shape.Buffer(Water(tags) || tags.ContainsKey("highway") ? 10 : 3));
            }
            else if (tags.GetValueOrDefault("access") is not ("private" or "no") &&
                (tags.GetValueOrDefault("landuse") is "grass" or "meadow" or "greenfield" ||
                 tags.GetValueOrDefault("natural") == "grassland"))
            {
                var shape = Shape(way);
                if (shape is Polygon) open.Add(($"OSM way/{id}", shape));
            }
        }
        // Treat restricted multipolygons conservatively, including their inner rings.
        // Never accept incomplete water/building relations as obstacle-free ground.
        foreach (var relation in root.Elements("relation").Where(r =>
                     Tags(r).GetValueOrDefault("type") == "multipolygon" && Restricted(Tags(r))))
        {
            var members = relation.Elements("member").Where(m => (string?)m.Attribute("type") == "way")
                .Select(m => (string)m.Attribute("ref")!).ToArray();
            if (members.Any(id => !ways.ContainsKey(id)))
                throw new InvalidOperationException("Restricted landing surface relation is incomplete; UAV remains holding.");
            if (members.Length > 0)
                blocked.Add(_geometry.BuildGeometry(members.Select(id => Shape(ways[id])).ToArray()).ConvexHull().Buffer(10));
        }
        foreach (var node in root.Elements("node").Where(n => Tags(n).GetValueOrDefault("natural") == "tree"))
            blocked.Add(_geometry.CreatePoint(nodes[(string)node.Attribute("id")!]).Buffer(5));

        var origin = _geometry.CreatePoint(new Coordinate(0, 0));
        var candidates = new List<(Coordinate Point, string Source)>();
        foreach (var (source, area) in open)
        {
            var interior = area.Buffer(-pad - 0.5);
            if (interior.IsEmpty) continue;
            candidates.Add((DistanceOp.NearestPoints(interior, origin)[0], source));
            candidates.Add((interior.InteriorPoint.Coordinate, source));
            // Additional points allow the nearest patch to be rejected for slope/obstacles.
            for (var x = -radius; x <= radius; x += Math.Max(10, 2 * pad))
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var y = -radius; y <= radius; y += Math.Max(10, 2 * pad))
                    if (interior.Covers(_geometry.CreatePoint(new Coordinate(x, y)))) candidates.Add((new(x, y), source));
            }
        }
        if (home.Online && home.State != DockOperationalState.Fault &&
            (home.OccupiedVehicleId is null || home.OccupiedVehicleId == telemetry.VehicleId))
            candidates.Add((Project(home.Latitude, home.Longitude), $"Home Dock {home.Id}"));
        var suitable = candidates.Where(c => c.Point.Distance(origin.Coordinate) <= radius &&
                blocked.All(b => b.Distance(_geometry.CreatePoint(c.Point)) > pad))
            .DistinctBy(c => (Math.Round(c.Point.X, 2), Math.Round(c.Point.Y, 2)))
            .OrderBy(c => c.Point.Distance(origin.Coordinate)).Take(12).ToArray();
        if (suitable.Length == 0)
            throw new InvalidOperationException($"No mapped open landing area or clear Home pad within {radius:F0} m. Water/roads/buildings/unknown ground were excluded; UAV remains holding.");

        var positions = new List<GeoCoordinate>();
        var paths = new List<(int Start, int End, int Pad)>();
        foreach (var candidate in suitable)
        {
            var count = Math.Max(1, (int)Math.Ceiling(candidate.Point.Distance(origin.Coordinate) /
                Math.Max(1, Math.Min(_flight.ObstacleSampleSpacingMeters, _flight.TerrainSampleSpacingMeters))));
            if (positions.Count + count + 6 > _flight.MaximumTerrainSamples) break;
            var start = positions.Count;
            for (var step = 0; step <= count; step++)
                positions.Add(Position(new(candidate.Point.X * step / count, candidate.Point.Y * step / count)));
            var end = positions.Count - 1;
            foreach (var offset in new[] { new Coordinate(pad, 0), new(0, pad), new(-pad, 0), new(0, -pad) })
                positions.Add(Position(new(candidate.Point.X + offset.X, candidate.Point.Y + offset.Y)));
            paths.Add((start, end, positions.Count - 1));
        }
        if (paths.Count == 0) throw new InvalidOperationException("Landing search exceeds the corridor sampling limit.");
        var (elevations, buildings) = await FlightCorridorPreflight.SampleAsync(terrain, obstacles, positions,
            _flight.ObstacleHorizontalBufferMeters, cancellationToken);
        for (var index = 0; index < paths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = paths[index];
            var ground = elevations[path.End].EllipsoidHeightMeters;
            var verticalOnly = suitable[index].Point.Distance(origin.Coordinate) < 1;
            var min = ground; var max = ground; var valid = AltitudeDatum.IsValid(ground) && ground <= telemetry.AltitudeMeters;
            for (var sample = path.Start; sample <= path.Pad; sample++)
            {
                if (sample <= path.End)
                    valid &= (verticalOnly || telemetry.AltitudeMeters - elevations[sample].EllipsoidHeightMeters >= _flight.MinimumTerrainClearanceMeters) &&
                        (buildings.Samples[sample].ObstacleIds.Count == 0 || telemetry.AltitudeMeters - buildings.Samples[sample].MaximumEllipsoidHeightMeters >= _flight.MinimumObstacleClearanceMeters);
                if (sample >= path.End)
                {
                    valid &= buildings.Samples[sample].ObstacleIds.Count == 0;
                    min = Math.Min(min, elevations[sample].EllipsoidHeightMeters);
                    max = Math.Max(max, elevations[sample].EllipsoidHeightMeters);
                }
            }
            valid &= max - min <= 2 * pad * Math.Tan(_flight.EmergencyLandingMaximumSlopeDegrees * Math.PI / 180);
            var duration = suitable[index].Point.Distance(origin.Coordinate) / _flight.EmergencyLandingSpeedMetersPerSecond +
                Math.Max(0, telemetry.AltitudeMeters - ground) / 5 + (DateTimeOffset.UtcNow - started).TotalSeconds + 2;
            if (valid && duration < telemetry.RemainingFlightTimeSeconds)
                return new(positions[path.End].Latitude, positions[path.End].Longitude, ground, suitable[index].Source);
        }
        throw new InvalidOperationException("No nearby landing candidate passed approach, slope, obstacle and remaining-flight-time checks. UAV remains holding.");
    }
}
