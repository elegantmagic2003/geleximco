using NetTopologySuite.Geometries;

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
    public static IReadOnlyList<(string Id, BuildingDataBounds Bounds)> Tiles(BuildingDataBounds area)
    {
        if (!double.IsFinite(area.South + area.West + area.North + area.East) || area.South < -85 || area.North > 85 ||
            area.West < -180 || area.East > 180 || area.South >= area.North || area.West >= area.East)
            throw new ArgumentException("Invalid building data bounds.");
        var y0 = (int)Math.Floor(area.South / Size + 1e-9); var y1 = (int)Math.Ceiling(area.North / Size - 1e-9);
        var x0 = (int)Math.Floor(area.West / Size + 1e-9); var x1 = (int)Math.Ceiling(area.East / Size - 1e-9);
        if ((long)(y1 - y0) * (x1 - x0) > 400) throw new ArgumentException("Building query exceeds the supported area; use smaller bounds.");
        return (from y in Enumerable.Range(y0, y1 - y0) from x in Enumerable.Range(x0, x1 - x0)
            select ($"{y}:{x}", new BuildingDataBounds(y * Size, x * Size, (y + 1) * Size, (x + 1) * Size))).ToArray();
    }
}
