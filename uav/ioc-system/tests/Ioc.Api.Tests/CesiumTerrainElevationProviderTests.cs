using System.Net;
using System.Text;
using Ioc.Api.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Terrain.Tiles;

namespace Ioc.Api.Tests;

public sealed class CesiumTerrainElevationProviderTests
{
    [Fact]
    public async Task Samples_quantized_mesh_from_ion_asset_endpoint()
    {
        var terrainBytes = TerrainTileEncoder.Encode(
            [
                "POLYGON Z ((-180 -90 10, -180 90 20, 0 -90 30, -180 -90 10))",
                "POLYGON Z ((-180 90 20, 0 90 40, 0 -90 30, -180 90 20))"
            ],
            z: 0,
            x: 0,
            y: 0);
        var httpClient = new HttpClient(new TerrainHttpHandler(terrainBytes));
        var provider = new CesiumTerrainElevationProvider(
            httpClient,
            new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new CesiumTerrainOptions
            {
                IonApiBaseUrl = "https://api.test/",
                AccessToken = "user-token",
                AssetId = 1,
                SampleLevel = 0
            }),
            NullLogger<CesiumTerrainElevationProvider>.Instance);

        var samples = await provider.SampleAsync([new GeoCoordinate(0, -90)]);

        var sample = Assert.Single(samples);
        Assert.InRange(sample.EllipsoidHeightMeters, 10, 40);
    }

    private sealed class TerrainHttpHandler(byte[] terrainBytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath;
            if (path == "/v1/assets/1/endpoint")
            {
                return Json("""
                    {"type":"TERRAIN","url":"https://terrain.test/","accessToken":"asset-token"}
                    """);
            }

            if (path == "/layer.json")
            {
                return Json("""
                    {"tilejson":"2.1.0","format":"quantized-mesh-1.0","version":"1.0.0","scheme":"tms","projection":"EPSG:4326","maxzoom":0,"tiles":["{z}/{x}/{y}.terrain?v={version}"]}
                    """);
            }

            if (path == "/0/0/0.terrain")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(terrainBytes)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(string json) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
