using System.Net;
using Ioc.Api.Persistence;
using Ioc.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

// Runs against a disposable PostGIS database, never the application database.
public sealed class PostgisFactAttribute : FactAttribute
{
    public PostgisFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("IOC_TEST_DATABASE")))
            Skip = "Set IOC_TEST_DATABASE to a disposable PostGIS database connection string.";
    }
}

[Collection("Identity database")]
public sealed class DatabaseBuildingDataTests
{
    private const string Map = """
        <osm><node id="1" lat="10.001" lon="100.001"/><node id="2" lat="10.001" lon="100.002"/>
        <node id="3" lat="10.002" lon="100.002"/><node id="4" lat="10.002" lon="100.001"/>
        <way id="7"><nd ref="1"/><nd ref="2"/><nd ref="3"/><nd ref="4"/><nd ref="1"/>
        <tag k="building" v="yes"/><tag k="height" v="12"/></way></osm>
        """;
    private static readonly GeoCoordinate[] Positions = [new(10.0015, 100.0015)];
    private static readonly BuildingDataOptions Config = new() { South = 10, West = 100, North = 10.005, East = 100.005 };

    [PostgisFact]
    public async Task Sync_persists_geometry_and_absolute_roof_and_is_skipped_for_24_hours()
    {
        var factory = await Factory.Create();
        using var handler = new Source();
        var sync = Synchronizer(factory, handler);
        Assert.Equal(new BuildingSyncResult(1, 0, 0), await sync.SyncAsync(false, default));
        Assert.Equal(new BuildingSyncResult(0, 0, 1), await sync.SyncAsync(false, default));
        var data = new DatabaseBuildingData(factory, Options.Create(Config)); // New reader after writer is disposed.
        var profile = await data.SampleBuildingsAsync(Positions, 5);
        Assert.Equal(112d, Assert.Single(profile.Samples).MaximumEllipsoidHeightMeters);
        Assert.Contains("way/7", profile.Samples[0].ObstacleIds);
        var corridor = await FlightCorridorPreflight.SampleAsync(new Terrain(false, 20), data, Positions, 5, default);
        Assert.Equal(112d, corridor.Obstacles.Samples[0].MaximumEllipsoidHeightMeters); // Do not rebase the stored roof onto the route's terrain sample.
        Assert.Single((await data.ReadAsync(new(10.001, 100.001, 10.002, 100.002), default)).Root!.Elements("way"));
        Assert.Equal(1, handler.Calls); // Flight and landing reads do not contact the source.
    }

    [PostgisFact]
    public async Task Failed_download_or_terrain_keeps_the_last_complete_snapshot()
    {
        var factory = await Factory.Create();
        using var handler = new Source();
        var sync = Synchronizer(factory, handler);
        await sync.SyncAsync(true, default);
        handler.Fail = true;
        Assert.Equal(new BuildingSyncResult(0, 1, 0), await sync.SyncAsync(true, default));
        handler.Fail = false;
        Assert.Equal(new BuildingSyncResult(0, 1, 0), await Synchronizer(factory, handler, true).SyncAsync(true, default));
        await using var db = factory.CreateDbContext();
        Assert.Single(await db.StoredBuildings.ToArrayAsync());
        var tile = Assert.Single(await db.BuildingDatasetTiles.ToArrayAsync());
        Assert.NotNull(tile.SyncedAt);
        Assert.NotNull(tile.LastError);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE stored_buildings ADD CONSTRAINT sync_rollback_test CHECK (\"HeightMeters\" < 10) NOT VALID");
        try
        {
            Assert.Equal(new BuildingSyncResult(0, 1, 0), await sync.SyncAsync(true, default));
            Assert.Equal(12, (await db.StoredBuildings.AsNoTracking().SingleAsync()).HeightMeters);
        }
        finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE stored_buildings DROP CONSTRAINT sync_rollback_test"); }
        Assert.Equal(112d, Assert.Single((await new DatabaseBuildingData(factory, Options.Create(Config)).SampleBuildingsAsync(Positions, 5)).Samples).MaximumEllipsoidHeightMeters);
    }

    [PostgisFact]
    public async Task Unknown_and_expired_coverage_are_rejected_and_empty_synchronized_area_is_valid()
    {
        var factory = await Factory.Create();
        var data = new DatabaseBuildingData(factory, Options.Create(Config));
        await Assert.ThrowsAsync<InvalidOperationException>(() => data.SampleBuildingsAsync(Positions, 5));
        using var handler = new Source { Empty = true };
        await Synchronizer(factory, handler).SyncAsync(true, default);
        Assert.Empty(Assert.Single((await data.SampleBuildingsAsync(Positions, 5)).Samples).ObstacleIds);
        await using var db = factory.CreateDbContext();
        await db.BuildingDatasetTiles.ExecuteUpdateAsync(s => s.SetProperty(t => t.SyncedAt, DateTimeOffset.UtcNow.AddHours(-49)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => data.SampleBuildingsAsync(Positions, 5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => data.SampleBuildingsAsync([new(10.01, 100.01)], 5));
        Assert.Equal(1, handler.Calls);
    }

    private static BuildingDataSynchronizer Synchronizer(Factory factory, Source handler, bool failTerrain = false) =>
        new(factory, new(new HttpClient(handler, false), Options.Create(new OsmBuildingsOptions())), new Terrain(failTerrain),
            Options.Create(Config), Options.Create(new OsmBuildingsOptions()), NullLogger<BuildingDataSynchronizer>.Instance);

    [PostgisFact]
    public async Task A_route_does_not_require_unrelated_tiles_between_its_samples_but_missing_required_tiles_still_block()
    {
        var factory = await Factory.Create();
        GeoCoordinate[] samples = [new(10.0015, 100.0015), new(10.0115, 100.0115)];
        var required = BuildingDataGrid.ForSamples(samples, 5);
        await using (var db = factory.CreateDbContext())
        {
            db.BuildingDatasetTiles.AddRange(required.Select(t => new BuildingDatasetTile { Id = t.Id, Bounds = t.Bounds.Polygon, SyncedAt = DateTimeOffset.UtcNow, SourceXml = "<osm/>" }));
            await db.SaveChangesAsync();
        }
        var data = new DatabaseBuildingData(factory, Options.Create(Config));
        Assert.Equal(2, (await data.SampleBuildingsAsync(samples, 5)).Samples.Count);
        await using (var db = factory.CreateDbContext()) await db.BuildingDatasetTiles.Where(t => t.Id == required[0].Id).ExecuteDeleteAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => data.SampleBuildingsAsync(samples, 5));
    }

    private sealed class Terrain(bool fail, double height = 100) : ITerrainElevationProvider
    {
        public Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(IReadOnlyList<GeoCoordinate> positions, CancellationToken cancellationToken = default) =>
            fail ? throw new InvalidOperationException("Terrain unavailable") : Task.FromResult<IReadOnlyList<TerrainElevationSample>>(positions.Select(p => new TerrainElevationSample(p.Latitude, p.Longitude, height)).ToArray());
    }
    private sealed class Source : HttpMessageHandler
    {
        public bool Fail { get; set; }
        public bool Empty { get; set; }
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.GatewayTimeout : HttpStatusCode.OK) { Content = new StringContent(Empty ? "<osm/>" : Map) });
        }
    }
    private sealed class Factory(DbContextOptions<IocDbContext> options) : IDbContextFactory<IocDbContext>
    {
        public IocDbContext CreateDbContext() => new(options);
        public static async Task<Factory> Create()
        {
            var connection = Environment.GetEnvironmentVariable("IOC_TEST_DATABASE")!;
            var database = new Npgsql.NpgsqlConnectionStringBuilder(connection).Database ?? "";
            if (!database.Contains("_e2e_", StringComparison.Ordinal)) throw new InvalidOperationException("Use a disposable database with _e2e_ in its name.");
            var factory = new Factory(new DbContextOptionsBuilder<IocDbContext>().UseNpgsql(connection, p => p.UseNetTopologySuite()).Options);
            await using var db = factory.CreateDbContext();
            await db.Database.MigrateAsync();
            await db.BuildingDatasetTiles.ExecuteDeleteAsync();
            return factory;
        }
    }
}
