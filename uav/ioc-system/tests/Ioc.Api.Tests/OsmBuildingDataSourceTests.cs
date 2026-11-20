using System.Net;
using System.Xml.Linq;
using Ioc.Api.Services;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class OsmBuildingDataSourceTests
{
    private const string Map = """
        <osm><node id="1" lat="21" lon="105"/><node id="2" lat="21" lon="105.001"/>
        <node id="3" lat="21.001" lon="105.001"/><node id="4" lat="21.001" lon="105"/>
        <way id="1"><nd ref="1"/><nd ref="2"/><nd ref="3"/><nd ref="4"/><nd ref="1"/>
        <tag k="building" v="yes"/>HEIGHT</way></osm>
        """;

    [Theory]
    [InlineData("<tag k='height' v='12 m'/>", 12, false)]
    [InlineData("<tag k='height' v='10 ft'/>", 3.048, false)]
    [InlineData("<tag k='building:levels' v='2'/>", 6, true)]
    [InlineData("", 3, true)]
    public void Stores_footprint_height_and_estimation_metadata(string tags, double height, bool estimated)
    {
        var building = Assert.Single(OsmBuildingDataSource.Parse(XDocument.Parse(Map.Replace("HEIGHT", tags)), "tile", new()));
        Assert.Equal("way/1", building.OsmId);
        Assert.Equal("tile", building.TileId);
        Assert.Equal(height, building.HeightMeters, 6);
        Assert.Equal(estimated, building.HeightEstimated);
        Assert.Equal(4326, building.Footprint.SRID);
        Assert.True(building.Footprint.Covers(new NetTopologySuite.Geometries.Point(105.0005, 21.0005) { SRID = 4326 }));
    }

    [Fact]
    public void Missing_or_open_building_geometry_is_rejected_instead_of_saved_as_empty_space()
    {
        Assert.Throws<InvalidOperationException>(() => OsmBuildingDataSource.Parse(XDocument.Parse(Map.Replace("ref=\"2\"", "ref=\"999\"").Replace("HEIGHT", "")), "tile", new()));
        Assert.Throws<InvalidOperationException>(() => OsmBuildingDataSource.Parse(XDocument.Parse(Map.Replace("<nd ref=\"4\"/><nd ref=\"1\"/>", "<nd ref=\"4\"/>").Replace("HEIGHT", "")), "tile", new()));
    }

    [Fact]
    public void Closed_building_multipolygon_is_preserved()
    {
        var map = Map.Replace("<tag k=\"building\" v=\"yes\"/>HEIGHT", "").Replace("</osm>", "<relation id='9'><member type='way' ref='1' role='outer'/><tag k='building' v='yes'/></relation></osm>");
        var building = Assert.Single(OsmBuildingDataSource.Parse(XDocument.Parse(map), "tile", new()));
        Assert.Equal("relation/9", building.OsmId);
        Assert.True(building.Footprint.Area > 0);
    }

    [Fact]
    public async Task Sync_downloads_bbox_and_completes_missing_relation_members()
    {
        var requests = new List<Uri>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(requests.Count == 1
                ? "<osm><relation id='9'><member type='way' ref='1' role='outer'/><tag k='building' v='yes'/></relation></osm>"
                : Map.Replace("HEIGHT", "")) });
        }));
        var source = new OsmBuildingDataSource(http, Options.Create(new OsmBuildingsOptions()));
        var document = await source.DownloadAsync(new(21, 105, 21.005, 105.005), default);
        Assert.Equal(2, requests.Count);
        Assert.Contains("bbox=", requests[0].Query);
        Assert.Equal("/api/0.6/relation/9/full", requests[1].AbsolutePath);
        Assert.Equal(2, OsmBuildingDataSource.Parse(document, "tile", new()).Count);
    }

    [Fact]
    public async Task Caller_cancellation_stops_the_sync_request()
    {
        using var http = new HttpClient(new Handler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new(HttpStatusCode.OK); }));
        var source = new OsmBuildingDataSource(http, Options.Create(new OsmBuildingsOptions()));
        using var deadline = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.DownloadAsync(new(21, 105, 21.005, 105.005), deadline.Token));
    }

    [Fact]
    public void Adjacent_grid_boundaries_do_not_expand_the_daily_area()
    {
        var tiles = BuildingDataGrid.Tiles(new(20.980, 105.845, 21, 105.870));
        Assert.Equal(20, tiles.Count);
        Assert.Equal(20, tiles.Select(t => t.Id).Distinct().Count());
        Assert.Single(BuildingDataGrid.Tiles(new(21, 105, 21.005, 105.005)));
        Assert.Throws<ArgumentException>(() => BuildingDataGrid.Tiles(new(20, 105, 22, 107)));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response(request, cancellationToken);
    }

    [Fact]
    public void Flight_samples_require_their_own_tiles_instead_of_the_entire_bounding_rectangle()
    {
        GeoCoordinate[] samples = [new(20.71, 105.92), new(20.72, 105.91), new(20.73, 105.90)];
        var required = BuildingDataGrid.ForSamples(samples, 5);
        var rectangle = BuildingDataGrid.Tiles(BuildingDataBounds.Around(samples, 5));
        Assert.True(required.Count < rectangle.Count);
        Assert.Equal(required.Count, required.Select(t => t.Id).Distinct().Count());
        foreach (var point in samples) Assert.Contains(required, t => t.Bounds.Polygon.Covers(new NetTopologySuite.Geometries.Point(point.Longitude, point.Latitude) { SRID = 4326 }));
    }

    [Fact]
    public void Default_operating_corridor_covers_both_highway_ends_and_preserves_demo_docks()
    {
        var config = new BuildingDataOptions
        {
            CorridorGeoJson = "Data/phap-van-cau-gie.geojson", CorridorBufferMeters = 1000,
            AdditionalAreas = [new(20.980, 105.845, 21, 105.870)]
        };
        var tiles = BuildingDataGrid.Configured(config, AppContext.BaseDirectory);
        Assert.InRange(tiles.Count, 200, 500);
        foreach (var point in new[] { new GeoCoordinate(20.9628062, 105.8482446), new GeoCoordinate(20.7035676, 105.9195379), new GeoCoordinate(20.9912, 105.8614) })
            Assert.Contains(tiles, t => t.Bounds.Polygon.Covers(new NetTopologySuite.Geometries.Point(point.Longitude, point.Latitude) { SRID = 4326 }));
        Assert.DoesNotContain(tiles, t => t.Bounds.Polygon.Covers(new NetTopologySuite.Geometries.Point(105.84, 20.72) { SRID = 4326 }));
    }
}
