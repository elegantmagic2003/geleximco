using Ioc.Api.Services;
using Ioc.Api.Security;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;

namespace Ioc.Api.Endpoints;

public static class BuildingDataEndpoints
{
    public static IEndpointRouteBuilder MapBuildingDataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/gis/buildings", async (double? south, double? west, double? north, double? east,
            DatabaseBuildingData data, IOptions<BuildingDataOptions> options, IHostEnvironment environment, CancellationToken ct) =>
        {
            var region = options.Value;
            var bounds = new BuildingDataBounds(south ?? region.South, west ?? region.West, north ?? region.North, east ?? region.East);
            if (new[] { south, west, north, east }.Count(value => value.HasValue) is not (0 or 4)) throw new ArgumentException("Supply all four bounds or omit them.");
            var required = south.HasValue ? BuildingDataGrid.Tiles(bounds) : BuildingDataGrid.Configured(region, environment.ContentRootPath);
            var ids = required.Select(t => t.Id).ToArray();
            var coverage = await data.CoverageAsync(ids, false, ct);
            var buildings = await data.BuildingsAsync(bounds, ct, ids);
            static double[][][] Rings(Polygon polygon) => new[] { polygon.ExteriorRing }.Concat(
                    Enumerable.Range(0, polygon.NumInteriorRings).Select(polygon.GetInteriorRingN))
                .Select(r => r.Coordinates.Select(c => new[] { c.X, c.Y }).ToArray()).ToArray();
            return Results.Ok(new
            {
                type = "FeatureCollection",
                source = "PostGIS / OpenStreetMap",
                complete = coverage.Count == required.Count && coverage.All(t => t.SyncedAt is not null),
                stale = coverage.Any(t => t.SyncedAt < DateTimeOffset.UtcNow.AddHours(-region.MaximumAgeHours)),
                syncedAt = coverage.Where(t => t.SyncedAt is not null).Select(t => t.SyncedAt).DefaultIfEmpty().Min(),
                failedTiles = coverage.Count(t => t.LastError is not null),
                requiredTiles = required.Count,
                synchronizedTiles = coverage.Count(t => t.SyncedAt is not null),
                features = buildings.Select(b => new
                {
                    type = "Feature", id = b.OsmId,
                    properties = new { height = b.HeightMeters, estimated = b.HeightEstimated,
                        ground = b.GroundEllipsoidHeightMeters, roof = b.GroundEllipsoidHeightMeters + b.HeightMeters },
                    geometry = new { type = "MultiPolygon", coordinates = Enumerable.Range(0, b.Footprint.NumGeometries).Select(i => Rings((Polygon)b.Footprint.GetGeometryN(i))) }
                })
            });
        }).RequireAuthorization(Permissions.MapRead);
        return endpoints;
    }
}
