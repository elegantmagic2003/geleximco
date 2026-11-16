using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed class OsmBuildingObstacleProvider(
    HttpClient httpClient,
    IMemoryCache cache,
    IOptions<OsmBuildingsOptions> options) : IObstacleDataProvider
{
    private const double EarthRadiusMeters = 6_371_000;
    private readonly OsmBuildingsOptions _options = options.Value;

    public async Task<ObstacleProfile> SampleBuildingsAsync(
        IReadOnlyList<GeoCoordinate> positions,
        double horizontalBufferMeters,
        CancellationToken cancellationToken = default)
    {
        if (positions.Count == 0)
            return new ObstacleProfile("OpenStreetMap", DateTimeOffset.UtcNow, 0, []);

        var bounds = ExpandBounds(positions, horizontalBufferMeters);
        var cacheKey = FormattableString.Invariant(
            $"osm-buildings:{bounds.South:F5}:{bounds.West:F5}:{bounds.North:F5}:{bounds.East:F5}");
        if (!cache.TryGetValue(cacheKey, out IReadOnlyList<BuildingFootprint>? buildings) || buildings is null)
        {
            buildings = await LoadBuildingsAsync(bounds, cancellationToken);
            cache.Set(cacheKey, buildings, TimeSpan.FromMinutes(_options.CacheMinutes));
        }

        var samples = positions.Select(position =>
        {
            var nearby = buildings
                .Where(building => DistanceToPolygonMeters(position, building.Geometry) <= horizontalBufferMeters)
                .ToArray();
            return new ObstacleSurfaceSample(
                position.Latitude,
                position.Longitude,
                nearby.Length == 0 ? 0 : nearby.Max(building => building.HeightMeters),
                nearby.Select(building => building.Id).ToArray());
        }).ToArray();

        return new ObstacleProfile(
            "OpenStreetMap",
            DateTimeOffset.UtcNow,
            buildings.Count,
            samples);
    }

    private async Task<IReadOnlyList<BuildingFootprint>> LoadBuildingsAsync(
        GeoBounds bounds,
        CancellationToken cancellationToken)
    {
        try
        {
            return await LoadFromOverpassAsync(bounds, cancellationToken);
        }
        catch (Exception overpassException) when (
            !cancellationToken.IsCancellationRequested &&
            overpassException is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            try
            {
                return await LoadFromOsmMapApiAsync(bounds, cancellationToken);
            }
            catch (Exception mapException) when (
                !cancellationToken.IsCancellationRequested &&
                mapException is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                throw new InvalidOperationException(
                    $"Unable to load mapped buildings from Overpass or the OSM map API. " +
                    $"Overpass: {overpassException.Message} OSM map API: {mapException.Message}",
                    mapException);
            }
        }
    }

    private async Task<IReadOnlyList<BuildingFootprint>> LoadFromOverpassAsync(
        GeoBounds bounds,
        CancellationToken cancellationToken)
    {
        var query = FormattableString.Invariant($$"""
            [out:json][timeout:{{_options.RequestTimeoutSeconds}}];
            way["building"]({{bounds.South}},{{bounds.West}},{{bounds.North}},{{bounds.East}});
            out tags geom;
            """);
        var separator = _options.OverpassApiUrl.Contains('?') ? '&' : '?';
        var requestUrl = $"{_options.OverpassApiUrl}{separator}data={Uri.EscapeDataString(query)}";
        using var response = await httpClient.GetAsync(requestUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<OverpassResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("OpenStreetMap Overpass returned an empty response.");

        return payload.Elements
            .Where(element => element.Geometry is { Count: >= 3 })
            .Select(element => new BuildingFootprint(
                $"way/{element.Id}",
                ResolveBuildingHeight(element.Tags),
                ClosePolygon(element.Geometry!)))
            .ToArray();
    }

    private async Task<IReadOnlyList<BuildingFootprint>> LoadFromOsmMapApiAsync(
        GeoBounds bounds,
        CancellationToken cancellationToken)
    {
        var separator = _options.OsmMapApiUrl.Contains('?') ? '&' : '?';
        var bbox = FormattableString.Invariant(
            $"{bounds.West},{bounds.South},{bounds.East},{bounds.North}");
        using var response = await httpClient.GetAsync(
            $"{_options.OsmMapApiUrl}{separator}bbox={Uri.EscapeDataString(bbox)}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);
        var nodes = document.Root?.Elements("node")
            .Select(node => new
            {
                Id = (string?)node.Attribute("id"),
                Latitude = ParseRequiredDouble(node.Attribute("lat"), "node latitude"),
                Longitude = ParseRequiredDouble(node.Attribute("lon"), "node longitude")
            })
            .Where(node => node.Id is not null)
            .ToDictionary(
                node => node.Id!,
                node => new GeoCoordinate(node.Latitude, node.Longitude))
            ?? new Dictionary<string, GeoCoordinate>();

        return document.Root?.Elements("way")
            .Select(way => new
            {
                Id = (string?)way.Attribute("id"),
                Tags = way.Elements("tag")
                    .Where(tag => tag.Attribute("k") is not null && tag.Attribute("v") is not null)
                    .ToDictionary(
                        tag => (string)tag.Attribute("k")!,
                        tag => (string)tag.Attribute("v")!),
                Geometry = way.Elements("nd")
                    .Select(nodeReference => (string?)nodeReference.Attribute("ref"))
                    .Where(reference => reference is not null && nodes.ContainsKey(reference))
                    .Select(reference => nodes[reference!])
                    .ToArray()
            })
            .Where(way => way.Id is not null && way.Tags.ContainsKey("building") && way.Geometry.Length >= 3)
            .Select(way => new BuildingFootprint(
                $"way/{way.Id}",
                ResolveBuildingHeight(way.Tags),
                ClosePolygon(way.Geometry)))
            .ToArray()
            ?? [];
    }

    private static double ParseRequiredDouble(XAttribute? attribute, string fieldName)
    {
        if (attribute is null ||
            !double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidOperationException($"OSM map data contains an invalid {fieldName}.");
        }

        return value;
    }

    private double ResolveBuildingHeight(IReadOnlyDictionary<string, string>? tags)
    {
        if (tags is not null && tags.TryGetValue("height", out var height) &&
            TryParseHeightMeters(height, out var explicitHeight))
        {
            return Math.Max(explicitHeight, _options.DefaultBuildingHeightMeters);
        }

        if (tags is not null && tags.TryGetValue("building:levels", out var levels) &&
            double.TryParse(levels, NumberStyles.Float, CultureInfo.InvariantCulture, out var levelCount))
        {
            return Math.Max(
                levelCount * _options.MetersPerBuildingLevel,
                _options.DefaultBuildingHeightMeters);
        }

        // This mirrors the documented Cesium OSM Buildings fallback: at least
        // one level, estimated using three metres per level.
        return _options.DefaultBuildingHeightMeters;
    }

    private static bool TryParseHeightMeters(string value, out double meters)
    {
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.EndsWith("ft", StringComparison.Ordinal))
        {
            var feetText = normalized[..^2].Trim();
            if (double.TryParse(feetText, NumberStyles.Float, CultureInfo.InvariantCulture, out var feet))
            {
                meters = feet * 0.3048;
                return true;
            }
        }

        normalized = normalized.EndsWith('m') ? normalized[..^1].Trim() : normalized;
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out meters);
    }

    private static IReadOnlyList<GeoCoordinate> ClosePolygon(IReadOnlyList<OverpassPoint> geometry)
    {
        var points = geometry.Select(point => new GeoCoordinate(point.Latitude, point.Longitude)).ToList();
        if (points.Count > 0 && points[0] != points[^1]) points.Add(points[0]);
        return points;
    }

    private static IReadOnlyList<GeoCoordinate> ClosePolygon(IReadOnlyList<GeoCoordinate> geometry)
    {
        var points = geometry.ToList();
        if (points.Count > 0 && points[0] != points[^1]) points.Add(points[0]);
        return points;
    }

    private static GeoBounds ExpandBounds(
        IReadOnlyList<GeoCoordinate> positions,
        double bufferMeters)
    {
        var south = positions.Min(position => position.Latitude);
        var north = positions.Max(position => position.Latitude);
        var west = positions.Min(position => position.Longitude);
        var east = positions.Max(position => position.Longitude);
        var latitudeDelta = bufferMeters / 111_320d;
        var midpointLatitude = (south + north) / 2;
        var longitudeScale = Math.Max(Math.Cos(midpointLatitude * Math.PI / 180), 0.01);
        var longitudeDelta = bufferMeters / (111_320d * longitudeScale);
        return new GeoBounds(
            south - latitudeDelta,
            west - longitudeDelta,
            north + latitudeDelta,
            east + longitudeDelta);
    }

    private static double DistanceToPolygonMeters(
        GeoCoordinate point,
        IReadOnlyList<GeoCoordinate> polygon)
    {
        if (IsInsidePolygon(point, polygon)) return 0;
        var minimum = double.MaxValue;
        for (var index = 1; index < polygon.Count; index++)
        {
            minimum = Math.Min(minimum, DistanceToSegmentMeters(point, polygon[index - 1], polygon[index]));
        }
        return minimum;
    }

    private static bool IsInsidePolygon(GeoCoordinate point, IReadOnlyList<GeoCoordinate> polygon)
    {
        var inside = false;
        for (int current = 0, previous = polygon.Count - 1; current < polygon.Count; previous = current++)
        {
            var currentPoint = polygon[current];
            var previousPoint = polygon[previous];
            var crossesLatitude = currentPoint.Latitude > point.Latitude != previousPoint.Latitude > point.Latitude;
            if (!crossesLatitude) continue;
            var intersectionLongitude = (previousPoint.Longitude - currentPoint.Longitude) *
                (point.Latitude - currentPoint.Latitude) /
                (previousPoint.Latitude - currentPoint.Latitude) + currentPoint.Longitude;
            if (point.Longitude < intersectionLongitude) inside = !inside;
        }
        return inside;
    }

    private static double DistanceToSegmentMeters(
        GeoCoordinate point,
        GeoCoordinate start,
        GeoCoordinate end)
    {
        var latitudeRadians = point.Latitude * Math.PI / 180;
        var xScale = EarthRadiusMeters * Math.Cos(latitudeRadians) * Math.PI / 180;
        var yScale = EarthRadiusMeters * Math.PI / 180;
        var startX = (start.Longitude - point.Longitude) * xScale;
        var startY = (start.Latitude - point.Latitude) * yScale;
        var endX = (end.Longitude - point.Longitude) * xScale;
        var endY = (end.Latitude - point.Latitude) * yScale;
        var deltaX = endX - startX;
        var deltaY = endY - startY;
        var lengthSquared = deltaX * deltaX + deltaY * deltaY;
        if (lengthSquared < 1e-9) return Math.Sqrt(startX * startX + startY * startY);
        var fraction = Math.Clamp(-(startX * deltaX + startY * deltaY) / lengthSquared, 0, 1);
        var closestX = startX + deltaX * fraction;
        var closestY = startY + deltaY * fraction;
        return Math.Sqrt(closestX * closestX + closestY * closestY);
    }

    private sealed record GeoBounds(double South, double West, double North, double East);
    private sealed record BuildingFootprint(
        string Id,
        double HeightMeters,
        IReadOnlyList<GeoCoordinate> Geometry);

    private sealed record OverpassResponse(
        [property: JsonPropertyName("elements")] IReadOnlyList<OverpassElement> Elements);

    private sealed record OverpassElement(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("tags")] IReadOnlyDictionary<string, string>? Tags,
        [property: JsonPropertyName("geometry")] IReadOnlyList<OverpassPoint>? Geometry);

    private sealed record OverpassPoint(
        [property: JsonPropertyName("lat")] double Latitude,
        [property: JsonPropertyName("lon")] double Longitude);
}
