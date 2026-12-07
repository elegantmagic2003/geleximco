using System.Xml.Linq;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed record BuildingSyncResult(int Updated, int Failed, int Skipped);

public sealed class BuildingDataSynchronizer(IDbContextFactory<IocDbContext> contexts,
    OsmBuildingDataSource source, ITerrainElevationProvider terrain, IOptions<BuildingDataOptions> options,
    IOptions<OsmBuildingsOptions> osm, ILogger<BuildingDataSynchronizer> logger, IHostEnvironment? environment = null)
{
    public async Task<BuildingSyncResult> SyncAsync(bool force, CancellationToken ct)
    {
        var config = options.Value;
        var tiles = BuildingDataGrid.Configured(config, environment?.ContentRootPath ?? Directory.GetCurrentDirectory());
        var updated = 0; var failed = 0; var skipped = 0;
        await using var gate = await contexts.CreateDbContextAsync(ct);
        await gate.Database.OpenConnectionAsync(ct);
        var locked = await gate.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_lock(479201134) AS \"Value\"").SingleAsync(ct);
        if (!locked) throw new InvalidOperationException("Building synchronization is already running.");
        try
        {
            foreach (var (id, bounds) in tiles)
            {
                ct.ThrowIfCancellationRequested();
                await using var db = await contexts.CreateDbContextAsync(ct);
                var tile = await db.BuildingDatasetTiles.FindAsync([id], ct);
                if (!force && tile?.AttemptedAt > DateTimeOffset.UtcNow.AddMinutes(-60)) {
                     skipped++; continue; 
                }
                if (tile is null) { tile = new() { Id = id, Bounds = bounds.Polygon }; db.BuildingDatasetTiles.Add(tile); }
                tile.AttemptedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, osm.Value.RequestTimeoutSeconds * 3)));
                    var document = await source.DownloadAsync(bounds, deadline.Token);
                    var buildings = OsmBuildingDataSource.Parse(document, id, osm.Value).ToArray();
                    var positions = buildings.Select(b => new GeoCoordinate(b.Footprint.Centroid.Y, b.Footprint.Centroid.X)).ToArray();
                    var elevations = await terrain.SampleAsync(positions, deadline.Token);
                    if (elevations.Count != buildings.Length || elevations.Any(e => !double.IsFinite(e.EllipsoidHeightMeters)))
                        throw new InvalidOperationException("Building ground elevation profile is incomplete.");
                    for (var i = 0; i < buildings.Length; i++) buildings[i].GroundEllipsoidHeightMeters = elevations[i].EllipsoidHeightMeters;
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    await db.StoredBuildings.Where(b => b.TileId == id).ExecuteDeleteAsync(ct);
                    db.StoredBuildings.AddRange(buildings);
                    tile.SourceXml = document.ToString(SaveOptions.DisableFormatting);
                    tile.SyncedAt = DateTimeOffset.UtcNow; tile.LastError = null;
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    updated++;
                    logger.LogInformation("Building tile {TileId} synchronized: {BuildingCount} buildings, {SyncedAt}", id, buildings.Length, tile.SyncedAt);
                }
                catch (Exception exception) when (!ct.IsCancellationRequested)
                {
                    // Reset tracking after a rolled-back replacement; preserve the last complete snapshot.
                    db.ChangeTracker.Clear();
                    await db.BuildingDatasetTiles.Where(t => t.Id == id).ExecuteUpdateAsync(set => set.SetProperty(t => t.LastError, exception.Message), ct);
                    failed++;
                    logger.LogWarning(exception, "Building tile {TileId} synchronization failed; previous data was kept", id);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // A shutdown is not a completed daily attempt; retry this tile after restart.
                    await db.BuildingDatasetTiles.Where(t => t.Id == id).ExecuteUpdateAsync(set => set.SetProperty(t => t.AttemptedAt, (DateTimeOffset?)null), CancellationToken.None);
                    throw;
                }
            }
            return new(updated, failed, skipped);
        }
        finally { await gate.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(479201134)", CancellationToken.None); }
    }
}

public sealed class BuildingDataSyncWorker(IServiceProvider services, IOptions<BuildingDataOptions> options,
    ILogger<BuildingDataSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.SyncEnabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await services.GetRequiredService<BuildingDataSynchronizer>().SyncAsync(false, stoppingToken); }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning(e, "Daily building synchronization could not run"); }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); // Due timestamps persist across restarts; HTTP is used only once per 24 h/tile.
        }
    }
}
