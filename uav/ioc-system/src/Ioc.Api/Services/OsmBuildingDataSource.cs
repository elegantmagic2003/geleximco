using System.Globalization;
using System.Xml.Linq;
using Ioc.Api.Persistence;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Polygonize;

namespace Ioc.Api.Services;

// Only the synchronization job uses this HTTP client. Flight checks never resolve it.
public sealed class OsmBuildingDataSource(HttpClient http, IOptions<OsmBuildingsOptions> options)
{
    public async Task<XDocument> DownloadAsync(BuildingDataBounds bounds, CancellationToken cancellationToken)
    {
        var url = options.Value.OsmMapApiUrl;
        var bbox = FormattableString.Invariant($"{bounds.West},{bounds.South},{bounds.East},{bounds.North}");
        using var response = await http.GetAsync($"{url}{(url.Contains('?') ? '&' : '?')}bbox={Uri.EscapeDataString(bbox)}", cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);
        if (document.Root?.Name != "osm") throw new InvalidOperationException("Building source returned an invalid OSM map.");
        // Map API relations can refer to members outside the requested bbox.
        foreach (var relation in document.Root.Elements("relation").Where(r => Tags(r).ContainsKey("building")).ToArray())
        {
            var ways = document.Root.Elements("way").Select(w => (string)w.Attribute("id")!).ToHashSet();
            if (!relation.Elements("member").Any(m => (string?)m.Attribute("type") == "way" && !ways.Contains((string)m.Attribute("ref")!))) continue;
            var id = (string)relation.Attribute("id")!;
            using var fullResponse = await http.GetAsync(new Uri(new Uri(url), $"relation/{Uri.EscapeDataString(id)}/full"), cancellationToken);
            fullResponse.EnsureSuccessStatusCode();
            await using var fullStream = await fullResponse.Content.ReadAsStreamAsync(cancellationToken);
            var full = await XDocument.LoadAsync(fullStream, LoadOptions.None, cancellationToken);
            var keys = document.Root.Elements().Select(e => $"{e.Name}:{e.Attribute("id")}").ToHashSet();
            foreach (var element in full.Root!.Elements())
                if (keys.Add($"{element.Name}:{element.Attribute("id")}")) document.Root.Add(new XElement(element));
        }
        return document;
    }

    internal static Dictionary<string, string> Tags(XElement element) => element.Elements("tag")
        .Where(t => t.Attribute("k") is not null && t.Attribute("v") is not null)
        .ToDictionary(t => (string)t.Attribute("k")!, t => (string)t.Attribute("v")!);

    public static IReadOnlyList<StoredBuilding> Parse(XDocument document, string tileId, OsmBuildingsOptions options)
    {
        var root = document.Root;
        if (root?.Name != "osm") throw new InvalidOperationException("Building source is not an OSM map.");
        var factory = new GeometryFactory(new PrecisionModel(), 4326);
        var nodes = root.Elements("node").ToDictionary(n => (string)n.Attribute("id")!, n =>
        {
            var lat = double.Parse((string)n.Attribute("lat")!, CultureInfo.InvariantCulture);
            var lon = double.Parse((string)n.Attribute("lon")!, CultureInfo.InvariantCulture);
            if (!double.IsFinite(lat + lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) throw new InvalidOperationException("Invalid OSM node.");
            return new Coordinate(lon, lat);
        });
        var ways = root.Elements("way").ToDictionary(w => (string)w.Attribute("id")!);
        Coordinate[] Coordinates(XElement way)
        {
            var refs = way.Elements("nd").Select(n => (string)n.Attribute("ref")!).ToArray();
            if (refs.Length < 2 || refs.Any(id => !nodes.ContainsKey(id))) throw new InvalidOperationException("Incomplete building geometry; previous dataset was kept.");
            return refs.Select(id => nodes[id]).ToArray();
        }
        StoredBuilding Building(string id, Dictionary<string, string> tags, Geometry shape)
        {
            if (shape.IsEmpty || !shape.IsValid || shape.Area <= 0) throw new InvalidOperationException($"Invalid building {id}; previous dataset was kept.");
            var height = options.DefaultBuildingHeightMeters; var estimated = true;
            if (tags.TryGetValue("height", out var text))
            {
                var normalized = text.Trim().ToLowerInvariant(); var feet = normalized.EndsWith("ft");
                normalized = feet ? normalized[..^2].Trim() : normalized.TrimEnd('m').Trim();
                if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) && parsed > 0)
                { height = feet ? parsed * .3048 : parsed; estimated = false; }
            }
            if (estimated && tags.TryGetValue("building:levels", out var levels) &&
                double.TryParse(levels, NumberStyles.Float, CultureInfo.InvariantCulture, out var count) && double.IsFinite(count) && count > 0)
                height = count * options.MetersPerBuildingLevel;
            if (!double.IsFinite(height) || height <= 0) throw new InvalidOperationException("Invalid building height configuration.");
            return new() { TileId = tileId, OsmId = id, Footprint = shape, HeightMeters = height, HeightEstimated = estimated };
        }
        var result = new List<StoredBuilding>();
        foreach (var (id, way) in ways)
        {
            var tags = Tags(way);
            if (!tags.ContainsKey("building") || tags["building"] == "no") continue;
            var coordinates = Coordinates(way);
            if (coordinates.Length < 4 || !coordinates[0].Equals2D(coordinates[^1])) throw new InvalidOperationException($"Building way/{id} is not closed.");
            result.Add(Building($"way/{id}", tags, factory.CreatePolygon(coordinates)));
        }
        foreach (var relation in root.Elements("relation"))
        {
            var tags = Tags(relation);
            if (!tags.ContainsKey("building") || tags["building"] == "no") continue;
            var polygonizer = new Polygonizer();
            foreach (var member in relation.Elements("member").Where(m => (string?)m.Attribute("type") == "way" && (string?)m.Attribute("role") != "inner"))
            {
                if (!ways.TryGetValue((string)member.Attribute("ref")!, out var way)) throw new InvalidOperationException("Incomplete building multipolygon.");
                polygonizer.Add(factory.CreateLineString(Coordinates(way)));
            }
            var polygons = polygonizer.GetPolygons().Cast<Polygon>().ToArray();
            // Fill inner courtyards conservatively; no missing member is treated as free airspace.
            if (polygons.Length == 0 || polygonizer.GetDangles().Count > 0) throw new InvalidOperationException("Building multipolygon is not closed.");
            result.Add(Building($"relation/{(string?)relation.Attribute("id")}", tags, factory.CreateMultiPolygon(polygons)));
        }
        return result;
    }
}
