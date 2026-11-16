using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Terrain.Tiles;

namespace Ioc.Api.Services;

public sealed class CesiumTerrainElevationProvider(
    HttpClient httpClient,
    IMemoryCache cache,
    IOptions<CesiumTerrainOptions> options,
    ILogger<CesiumTerrainElevationProvider> logger) : ITerrainElevationProvider
{
    private const double QuantizedMaximum = 32767d;
    private readonly CesiumTerrainOptions _options = options.Value;
    private readonly SemaphoreSlim _endpointLock = new(1, 1);
    private TerrainEndpoint? _endpoint;
    private DateTimeOffset _endpointExpiresAt;

    public async Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(
        IReadOnlyList<GeoCoordinate> positions,
        CancellationToken cancellationToken = default)
    {
        if (positions.Count == 0) return [];
        if (string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            throw new InvalidOperationException(
                "Cesium terrain is not configured. Set CesiumTerrain:AccessToken or CESIUM_TERRAIN__ACCESSTOKEN.");
        }

        var endpoint = await GetEndpointAsync(cancellationToken);
        var layer = await GetLayerAsync(endpoint, cancellationToken);
        var projection = layer.Projection ?? "EPSG:4326";
        if (!string.Equals(projection, "EPSG:4326", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"Terrain projection '{projection}' is not supported by the IOC sampler.");
        }

        var requestedLevel = Math.Clamp(_options.SampleLevel, 0, layer.MaxZoom ?? _options.SampleLevel);
        var results = new TerrainElevationSample[positions.Count];
        var groups = positions.Select((position, index) => new IndexedPosition(position, index))
            .GroupBy(item => GetTileCoordinates(item.Position, requestedLevel, layer.Scheme));

        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tile = await GetTileWithFallbackAsync(endpoint, layer, group.Key, cancellationToken);
            foreach (var item in group)
            {
                var height = SampleHeight(tile, item.Position);
                results[item.Index] = new TerrainElevationSample(
                    item.Position.Latitude,
                    item.Position.Longitude,
                    height);
            }
        }

        return results;
    }

    private async Task<TerrainEndpoint> GetEndpointAsync(CancellationToken cancellationToken)
    {
        if (_endpoint is not null && _endpointExpiresAt > DateTimeOffset.UtcNow) return _endpoint;

        await _endpointLock.WaitAsync(cancellationToken);
        try
        {
            if (_endpoint is not null && _endpointExpiresAt > DateTimeOffset.UtcNow) return _endpoint;

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(new Uri(_options.IonApiBaseUrl), $"v1/assets/{_options.AssetId}/endpoint"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken.Trim());
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var endpoint = await response.Content.ReadFromJsonAsync<TerrainEndpoint>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("Cesium ion returned an empty terrain endpoint response.");
            if (!string.Equals(endpoint.Type, "TERRAIN", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Cesium asset {_options.AssetId} is not a terrain asset.");

            _endpoint = endpoint;
            _endpointExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
            return endpoint;
        }
        finally
        {
            _endpointLock.Release();
        }
    }

    private async Task<TerrainLayer> GetLayerAsync(
        TerrainEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"cesium-terrain-layer:{_options.AssetId}";
        if (cache.TryGetValue(cacheKey, out TerrainLayer? cached) && cached is not null) return cached;

        var endpointUrl = new Uri(endpoint.Url);
        var layerUrl = endpointUrl.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? endpointUrl
            : BuildAssetUrl(endpoint, "layer.json");
        using var request = new HttpRequestMessage(HttpMethod.Get, layerUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.AccessToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var layer = await response.Content.ReadFromJsonAsync<TerrainLayer>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Cesium terrain layer.json was empty.");
        if (layer.Tiles is null || layer.Tiles.Count == 0)
            throw new InvalidOperationException("Cesium terrain layer.json does not contain a tile template.");

        cache.Set(cacheKey, layer, TimeSpan.FromMinutes(_options.TileCacheMinutes));
        return layer;
    }

    private async Task<DecodedTerrainTile> GetTileWithFallbackAsync(
        TerrainEndpoint endpoint,
        TerrainLayer layer,
        TileCoordinates requested,
        CancellationToken cancellationToken)
    {
        var coordinates = requested;
        while (coordinates.Level >= 0)
        {
            var tile = await TryGetTileAsync(endpoint, layer, coordinates, cancellationToken);
            if (tile is not null) return tile;
            coordinates = coordinates.Parent();
        }

        throw new InvalidOperationException(
            $"Cesium terrain has no tile covering {requested.Level}/{requested.X}/{requested.Y}.");
    }

    private async Task<DecodedTerrainTile?> TryGetTileAsync(
        TerrainEndpoint endpoint,
        TerrainLayer layer,
        TileCoordinates coordinates,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"cesium-terrain-tile:{_options.AssetId}:{coordinates.Level}:{coordinates.X}:{coordinates.Y}";
        if (cache.TryGetValue(cacheKey, out DecodedTerrainTile? cached)) return cached;

        var template = layer.Tiles![0]
            .Replace("{z}", coordinates.Level.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{x}", coordinates.X.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{y}", coordinates.Y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{version}", layer.Version ?? "1.0.0", StringComparison.Ordinal);
        var tileUrl = BuildAssetUrl(endpoint, template);
        using var request = new HttpRequestMessage(HttpMethod.Get, tileUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.AccessToken);
        request.Headers.Accept.ParseAdd("application/vnd.quantized-mesh,application/octet-stream;q=0.9");
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        // HTTP decompression streams are not guaranteed to support seeking, while the
        // quantized-mesh parser seeks between tile sections. Buffer one terrain tile
        // before decoding; the decoded result is cached afterwards.
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        using var stream = new MemoryStream(bytes, writable: false);
        var parsed = TerrainTileParser.Parse(stream);
        var decoded = Decode(parsed, coordinates);
        cache.Set(cacheKey, decoded, TimeSpan.FromMinutes(_options.TileCacheMinutes));
        return decoded;
    }

    private Uri BuildAssetUrl(TerrainEndpoint endpoint, string relativePath)
    {
        var endpointUri = new Uri(endpoint.Url);
        var baseUri = endpointUri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? new Uri(endpointUri, ".")
            : endpoint.Url.EndsWith('/') ? endpointUri : new Uri(endpoint.Url + "/");
        return new Uri(baseUri, relativePath);
    }

    private static DecodedTerrainTile Decode(TerrainTile tile, TileCoordinates coordinates)
    {
        var vertices = new TerrainVertex[tile.VertexData.vertexCount];
        for (var index = 0; index < vertices.Length; index++)
        {
            vertices[index] = new TerrainVertex(
                tile.VertexData.u[index] / QuantizedMaximum,
                tile.VertexData.v[index] / QuantizedMaximum,
                Lerp(tile.Header.MinimumHeight, tile.Header.MaximumHeight,
                    tile.VertexData.height[index] / QuantizedMaximum));
        }

        return new DecodedTerrainTile(coordinates, vertices, tile.IndexData16.indices);
    }

    private double SampleHeight(DecodedTerrainTile tile, GeoCoordinate position)
    {
        var (west, south, east, north) = GetTileBounds(tile.Coordinates);
        var u = Math.Clamp((position.Longitude - west) / (east - west), 0, 1);
        var v = Math.Clamp((position.Latitude - south) / (north - south), 0, 1);
        var vertices = tile.Vertices;
        var indices = tile.Indices;

        for (var index = 0; index < indices.Count; index += 3)
        {
            var first = vertices[indices[index]];
            var second = vertices[indices[index + 1]];
            var third = vertices[indices[index + 2]];
            if (TryInterpolate(first, second, third, u, v, out var height)) return height;
        }

        logger.LogWarning(
            "Cesium tile {Level}/{X}/{Y} had no triangle containing {Latitude},{Longitude}; using nearest vertex.",
            tile.Coordinates.Level, tile.Coordinates.X, tile.Coordinates.Y,
            position.Latitude, position.Longitude);
        return vertices.MinBy(vertex => Square(vertex.U - u) + Square(vertex.V - v))!.Height;
    }

    private static bool TryInterpolate(
        TerrainVertex first,
        TerrainVertex second,
        TerrainVertex third,
        double u,
        double v,
        out double height)
    {
        var denominator = (second.V - third.V) * (first.U - third.U) +
            (third.U - second.U) * (first.V - third.V);
        if (Math.Abs(denominator) < 1e-12)
        {
            height = 0;
            return false;
        }

        var a = ((second.V - third.V) * (u - third.U) +
            (third.U - second.U) * (v - third.V)) / denominator;
        var b = ((third.V - first.V) * (u - third.U) +
            (first.U - third.U) * (v - third.V)) / denominator;
        var c = 1 - a - b;
        const double tolerance = -1e-8;
        if (a < tolerance || b < tolerance || c < tolerance)
        {
            height = 0;
            return false;
        }

        height = a * first.Height + b * second.Height + c * third.Height;
        return true;
    }

    private static TileCoordinates GetTileCoordinates(
        GeoCoordinate position,
        int level,
        string? scheme)
    {
        var xTiles = 1 << (level + 1);
        var yTiles = 1 << level;
        var x = Math.Clamp((int)Math.Floor((position.Longitude + 180) / 360 * xTiles), 0, xTiles - 1);
        var tmsY = Math.Clamp((int)Math.Floor((position.Latitude + 90) / 180 * yTiles), 0, yTiles - 1);
        var y = string.Equals(scheme, "slippyMap", StringComparison.OrdinalIgnoreCase)
            ? yTiles - tmsY - 1
            : tmsY;
        return new TileCoordinates(level, x, y, scheme);
    }

    private static (double West, double South, double East, double North) GetTileBounds(
        TileCoordinates coordinates)
    {
        var xTiles = 1 << (coordinates.Level + 1);
        var yTiles = 1 << coordinates.Level;
        var tmsY = string.Equals(coordinates.Scheme, "slippyMap", StringComparison.OrdinalIgnoreCase)
            ? yTiles - coordinates.Y - 1
            : coordinates.Y;
        var west = coordinates.X / (double)xTiles * 360 - 180;
        var east = (coordinates.X + 1) / (double)xTiles * 360 - 180;
        var south = tmsY / (double)yTiles * 180 - 90;
        var north = (tmsY + 1) / (double)yTiles * 180 - 90;
        return (west, south, east, north);
    }

    private static double Lerp(double start, double end, double amount) => start + (end - start) * amount;
    private static double Square(double value) => value * value;

    private sealed record IndexedPosition(GeoCoordinate Position, int Index);
    private sealed record TerrainVertex(double U, double V, double Height);
    private sealed record DecodedTerrainTile(
        TileCoordinates Coordinates,
        IReadOnlyList<TerrainVertex> Vertices,
        IReadOnlyList<ushort> Indices);

    private sealed record TileCoordinates(int Level, int X, int Y, string? Scheme)
    {
        public TileCoordinates Parent() => Level == 0
            ? this with { Level = -1 }
            : new TileCoordinates(Level - 1, X / 2, Y / 2, Scheme);
    }

    private sealed record TerrainEndpoint(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("url")] string Url,
        [property: JsonPropertyName("accessToken")] string AccessToken);

    private sealed record TerrainLayer(
        [property: JsonPropertyName("tilejson")] string? TileJson,
        [property: JsonPropertyName("format")] string? Format,
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("scheme")] string? Scheme,
        [property: JsonPropertyName("projection")] string? Projection,
        [property: JsonPropertyName("maxzoom")] int? MaxZoom,
        [property: JsonPropertyName("tiles")] IReadOnlyList<string>? Tiles);
}
