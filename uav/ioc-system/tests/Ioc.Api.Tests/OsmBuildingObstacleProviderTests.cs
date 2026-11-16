using System.Net;
using System.Text;
using Ioc.Api.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class OsmBuildingObstacleProviderTests
{
    [Fact]
    public async Task Uses_building_levels_and_detects_a_route_point_inside_the_footprint()
    {
        const string payload = """
            {
              "elements": [
                {
                  "type": "way",
                  "id": 123,
                  "tags": { "building": "yes", "building:levels": "2" },
                  "geometry": [
                    { "lat": 21.0000, "lon": 105.0000 },
                    { "lat": 21.0000, "lon": 105.0010 },
                    { "lat": 21.0010, "lon": 105.0010 },
                    { "lat": 21.0010, "lon": 105.0000 },
                    { "lat": 21.0000, "lon": 105.0000 }
                  ]
                }
              ]
            }
            """;
        using var httpClient = new HttpClient(new JsonHandler(payload));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new OsmBuildingObstacleProvider(
            httpClient,
            cache,
            Options.Create(new OsmBuildingsOptions
            {
                OverpassApiUrl = "https://overpass.test/api/interpreter",
                MetersPerBuildingLevel = 3
            }));

        var result = await provider.SampleBuildingsAsync(
            [new GeoCoordinate(21.0005, 105.0005)],
            horizontalBufferMeters: 5);

        Assert.Equal(1, result.ObstacleCount);
        var sample = Assert.Single(result.Samples);
        Assert.Equal(6, sample.MaximumHeightAboveGroundMeters);
        Assert.Contains("way/123", sample.ObstacleIds);
        Assert.Contains("data=", Assert.Single(JsonHandler.RequestUris).Query);
    }

    [Fact]
    public async Task Falls_back_to_the_osm_map_api_when_overpass_is_unavailable()
    {
        const string payload = """
            <osm version="0.6">
              <node id="1" lat="21.0000" lon="105.0000" />
              <node id="2" lat="21.0000" lon="105.0010" />
              <node id="3" lat="21.0010" lon="105.0010" />
              <node id="4" lat="21.0010" lon="105.0000" />
              <way id="456">
                <nd ref="1" /><nd ref="2" /><nd ref="3" /><nd ref="4" /><nd ref="1" />
                <tag k="building" v="yes" /><tag k="height" v="12 m" />
              </way>
            </osm>
            """;
        using var httpClient = new HttpClient(new FallbackHandler(payload));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new OsmBuildingObstacleProvider(
            httpClient,
            cache,
            Options.Create(new OsmBuildingsOptions
            {
                OverpassApiUrl = "https://overpass.test/api/interpreter",
                OsmMapApiUrl = "https://api.openstreetmap.test/api/0.6/map"
            }));

        var result = await provider.SampleBuildingsAsync(
            [new GeoCoordinate(21.0005, 105.0005)],
            horizontalBufferMeters: 5);

        Assert.Equal(1, result.ObstacleCount);
        Assert.Equal(12, Assert.Single(result.Samples).MaximumHeightAboveGroundMeters);
        Assert.Equal(2, FallbackHandler.RequestUris.Count);
        Assert.Equal("api.openstreetmap.test", FallbackHandler.RequestUris[1].Host);
        Assert.Contains("bbox=", FallbackHandler.RequestUris[1].Query);
    }

    private sealed class JsonHandler(string payload) : HttpMessageHandler
    {
        public static List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Clear();
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FallbackHandler(string payload) : HttpMessageHandler
    {
        public static List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/xml")
            });
        }
    }
}
