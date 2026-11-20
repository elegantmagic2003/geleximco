using NetTopologySuite.Geometries;
using System.Text.Json;

namespace Ioc.Api.Services;

public sealed record BuildingDataBounds(double South, double West, double North, double East)
{
    public Polygon Polygon => new(new LinearRing([new(West, South), new(East, South), new(East, North), new(West, North), new(West, South)])) { SRID = 4326 };
    public static BuildingDataBounds Around(IReadOnlyList<GeoCoordinate> positions, double buffer)
    {
        var south = positions.Min(p => p.Latitude); var north = positions.Max(p => p.Latitude);
        var dx = buffer / (111320 * Math.Max(.01, Math.Cos((south + north) * Math.PI / 360)));
        return new(south - buffer / 111320, positions.Min(p => p.Longitude) - dx, north + buffer / 111320, positions.Max(p => p.Longitude) + dx);
    }
}

public static class BuildingDataGrid
{
    public const double Size = .005;
    public static IReadOnlyList<(string Id, BuildingDataBounds Bounds)> Tiles(BuildingDataBounds area, int maximumTiles = 400)
    {
        if (!double.IsFinite(area.South + area.West + area.North + area.East) || area.South < -85 || area.North > 85 ||
            area.West < -180 || area.East > 180 || area.South >= area.North || area.West >= area.East)
            throw new ArgumentException("Invalid building data bounds.");
        var y0 = (int)Math.Floor(area.South / Size + 1e-9); var y1 = (int)Math.Ceiling(area.North / Size - 1e-9);
        var x0 = (int)Math.Floor(area.West / Size + 1e-9); var x1 = (int)Math.Ceiling(area.East / Size - 1e-9);
        if ((long)(y1 - y0) * (x1 - x0) > maximumTiles) throw new ArgumentException("Building query exceeds the supported area; use smaller bounds.");
        return (from y in Enumerable.Range(y0, y1 - y0) from x in Enumerable.Range(x0, x1 - x0)
            select ($"{y}:{x}", new BuildingDataBounds(y * Size, x * Size, (y + 1) * Size, (x + 1) * Size))).ToArray();
    }

    public static IReadOnlyList<(string Id, BuildingDataBounds Bounds)> ForSamples(IReadOnlyList<GeoCoordinate> samples, double bufferMeters) =>
        samples.SelectMany(p => Tiles(BuildingDataBounds.Around([p], Math.Max(1, bufferMeters)))).DistinctBy(t => t.Id).ToArray();

    public static IReadOnlyList<(string Id, BuildingDataBounds Bounds)> Corridor(IReadOnlyList<GeoCoordinate> points, double bufferMeters)
    {
        if (points.Count < 2 || !double.IsFinite(bufferMeters) || bufferMeters is < 1 or > 5000)
            throw new ArgumentException("A building corridor requires a line and a 1-5000 m buffer.");
        var bounds = BuildingDataBounds.Around(points, bufferMeters);
        var candidates = Tiles(bounds, 10000);
        var xScale = 111320 * Math.Cos((bounds.South + bounds.North) * Math.PI / 360);
        Coordinate Project(double longitude, double latitude) => new((longitude - points[0].Longitude) * xScale, (latitude - points[0].Latitude) * 111320);
        var corridor = new LineString(points.Select(p => Project(p.Longitude, p.Latitude)).ToArray()).Buffer(bufferMeters);
        return candidates.Where(tile => corridor.Intersects(new Polygon(new LinearRing(tile.Bounds.Polygon.Coordinates.Select(c => Project(c.X, c.Y)).ToArray())))).ToArray();
    }

    public static IReadOnlyList<(string Id, BuildingDataBounds Bounds)> Configured(BuildingDataOptions options, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(options.CorridorGeoJson)) return Tiles(new(options.South, options.West, options.North, options.East), 10000);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(contentRoot, options.CorridorGeoJson)));
        var geometry = document.RootElement.GetProperty("geometry");
        if (geometry.GetProperty("type").GetString() != "LineString") throw new ArgumentException("Building corridor GeoJSON must contain a LineString feature.");
        var points = geometry.GetProperty("coordinates").EnumerateArray().Select(c => new GeoCoordinate(c[1].GetDouble(), c[0].GetDouble())).ToArray();
        return Corridor(points, options.CorridorBufferMeters).Concat(options.AdditionalAreas.SelectMany(area => Tiles(area)))
            .DistinctBy(t => t.Id).OrderBy(t => t.Id, StringComparer.Ordinal).ToArray();
    }
}
