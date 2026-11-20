using System.Xml.Linq;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;

namespace Ioc.Api.Services;

public interface ILandingMapData
{
    Task<XDocument> ReadAsync(BuildingDataBounds bounds, CancellationToken cancellationToken);
}

public sealed class DatabaseBuildingData(IDbContextFactory<IocDbContext> contexts, IOptions<BuildingDataOptions> options)
    : IObstacleDataProvider, ILandingMapData
{
    public async Task<IReadOnlyList<BuildingDatasetTile>> CoverageAsync(BuildingDataBounds bounds, bool requireFresh, CancellationToken ct)
    {
        var ids = BuildingDataGrid.Tiles(bounds).Select(t => t.Id).ToArray();
        return await CoverageAsync(ids, requireFresh, ct);
    }

    public async Task<IReadOnlyList<BuildingDatasetTile>> CoverageAsync(string[] ids, bool requireFresh, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var tiles = await db.BuildingDatasetTiles.AsNoTracking().Where(t => ids.Contains(t.Id))
            .Select(t => new BuildingDatasetTile { Id = t.Id, Bounds = t.Bounds, SyncedAt = t.SyncedAt, AttemptedAt = t.AttemptedAt, LastError = t.LastError }).ToArrayAsync(ct);
        if (requireFresh && (tiles.Length != ids.Length || tiles.Any(t => t.SyncedAt is null)))
            throw new InvalidOperationException("Building data has not been synchronized for this area. No external map request was made.");
        if (requireFresh && tiles.Any(t => t.SyncedAt < DateTimeOffset.UtcNow.AddHours(-options.Value.MaximumAgeHours)))
            throw new InvalidOperationException("Stored building data is too old for flight checks. Synchronize the operating area first.");
        return tiles;
    }

    public async Task<IReadOnlyList<StoredBuilding>> BuildingsAsync(BuildingDataBounds bounds, CancellationToken ct, string[]? tileIds = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envelope = bounds.Polygon;
        var rows = await (from building in db.StoredBuildings.AsNoTracking()
            join tile in db.BuildingDatasetTiles on building.TileId equals tile.Id
            where building.Footprint.Intersects(envelope) && (tileIds == null || tileIds.Contains(building.TileId))
            select new { Building = building, tile.SyncedAt }).ToArrayAsync(ct);
        return rows.GroupBy(r => r.Building.OsmId).Select(g => g.OrderByDescending(r => r.SyncedAt).First().Building).ToArray();
    }

    public async Task<ObstacleProfile> SampleBuildingsAsync(IReadOnlyList<GeoCoordinate> positions, double horizontalBufferMeters, CancellationToken cancellationToken = default)
    {
        if (positions.Count == 0) return new("PostGIS / OpenStreetMap", DateTimeOffset.UtcNow, 0, []);
        var bounds = BuildingDataBounds.Around(positions, Math.Max(1, horizontalBufferMeters));
        var ids = BuildingDataGrid.ForSamples(positions, horizontalBufferMeters).Select(t => t.Id).ToArray();
        var tiles = await CoverageAsync(ids, true, cancellationToken);
        var buildings = await BuildingsAsync(bounds, cancellationToken, ids);
        var samples = positions.Select(p =>
        {
            var nearby = buildings.Where(b => DistanceMeters(p, b.Footprint) <= horizontalBufferMeters).ToArray();
            return new ObstacleSurfaceSample(p.Latitude, p.Longitude, nearby.Length == 0 ? 0 : nearby.Max(b => b.HeightMeters),
                nearby.Select(b => b.OsmId).ToArray(), nearby.Length == 0 ? null : nearby.Max(b => b.GroundEllipsoidHeightMeters + b.HeightMeters));
        }).ToArray();
        return new("PostGIS / OpenStreetMap", tiles.Min(t => t.SyncedAt)!.Value, buildings.Count, samples);
    }

    public async Task<XDocument> ReadAsync(BuildingDataBounds bounds, CancellationToken cancellationToken)
    {
        await CoverageAsync(bounds, true, cancellationToken);
        var ids = BuildingDataGrid.Tiles(bounds).Select(t => t.Id).ToArray();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var tiles = await db.BuildingDatasetTiles.AsNoTracking().Where(t => ids.Contains(t.Id)).OrderBy(t => t.SyncedAt).ToArrayAsync(cancellationToken);
        var elements = new Dictionary<string, XElement>();
        foreach (var tile in tiles)
        {
            if (tile.SourceXml is null) throw new InvalidOperationException("Stored landing surface data is incomplete.");
            foreach (var element in XDocument.Parse(tile.SourceXml).Root!.Elements().Where(e => e.Name == "node" || e.Name == "way" || e.Name == "relation"))
            {
                var key = $"{element.Name}:{element.Attribute("id")}";
                var version = (long?)element.Attribute("version") ?? 0;
                if (!elements.TryGetValue(key, out var existing) || version >= ((long?)existing.Attribute("version") ?? 0)) elements[key] = new XElement(element);
            }
        }
        return new XDocument(new XElement("osm", elements.Values));
    }

    internal static double DistanceMeters(GeoCoordinate p, Geometry geometry)
    {
        var point = new Point(p.Longitude, p.Latitude) { SRID = 4326 };
        if (geometry.Covers(point)) return 0;
        var minimum = double.MaxValue;
        foreach (var polygon in Enumerable.Range(0, geometry.NumGeometries).Select(i => (Polygon)geometry.GetGeometryN(i)))
            foreach (var ring in new[] { polygon.ExteriorRing }.Concat(Enumerable.Range(0, polygon.NumInteriorRings).Select(polygon.GetInteriorRingN)))
            {
                var vertices = ring.Coordinates;
                var xs = 111195 * Math.Cos(p.Latitude * Math.PI / 180);
                for (var i = 1; i < vertices.Length; i++)
                {
                    var ax = (vertices[i - 1].X - p.Longitude) * xs; var ay = (vertices[i - 1].Y - p.Latitude) * 111195;
                    var bx = (vertices[i].X - p.Longitude) * xs; var by = (vertices[i].Y - p.Latitude) * 111195;
                    var dx = bx - ax; var dy = by - ay;
                    var length = dx * dx + dy * dy;
                    var fraction = length < 1e-9 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / length, 0, 1);
                    minimum = Math.Min(minimum, Math.Sqrt(Math.Pow(ax + fraction * dx, 2) + Math.Pow(ay + fraction * dy, 2)));
                }
            }
        return minimum;
    }
}
