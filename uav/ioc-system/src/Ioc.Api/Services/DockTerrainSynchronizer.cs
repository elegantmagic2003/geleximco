using System.Data;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed record DockTerrainSyncResult(string DockId, double PreviousHeightMeters, double TerrainEllipsoidHeightMeters);

// Offline maintenance operation: a running simulator caches Dock metadata and must be stopped first.
public sealed class DockTerrainSynchronizer(IDbContextFactory<IocDbContext> contexts, ITerrainElevationProvider terrain)
{
    public async Task<IReadOnlyList<DockTerrainSyncResult>> SynchronizeAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await RequireOfflineAsync(db, cancellationToken);
        await RequireStationaryAsync(db, cancellationToken);
        var docks = await db.Docks.OrderBy(d => d.Id).ToArrayAsync(cancellationToken);
        if (docks.Length == 0) throw new InvalidOperationException("No seeded Docks were found. Initialize the database before synchronizing terrain.");
        var positions = docks.Select(d => new GeoCoordinate(d.Location.Y, d.Location.X)).ToArray();
        var samples = await terrain.SampleAsync(positions, cancellationToken);
        if (samples.Count != docks.Length) throw new InvalidOperationException("Terrain returned an incomplete Dock elevation profile. No Dock was changed.");
        for (var index = 0; index < samples.Count; index++)
            if (!double.IsFinite(samples[index].EllipsoidHeightMeters) ||
                !double.IsFinite(samples[index].Latitude) || !double.IsFinite(samples[index].Longitude) ||
                Math.Abs(samples[index].Latitude - positions[index].Latitude) > 1e-8 ||
                Math.Abs(samples[index].Longitude - positions[index].Longitude) > 1e-8)
                throw new InvalidOperationException("Terrain returned an invalid Dock elevation. No Dock was changed.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        // Recheck under table locks after network requests; do not change a datum underneath a new flight/command.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE docks, mission_executions, vehicle_commands, vehicle_telemetry_snapshots IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
        await RequireOfflineAsync(db, cancellationToken);
        await RequireStationaryAsync(db, cancellationToken);
        foreach (var dock in docks)
        {
            var originalPosition = new GeoCoordinate(dock.Location.Y, dock.Location.X);
            await db.Entry(dock).ReloadAsync(cancellationToken);
            if (originalPosition != new GeoCoordinate(dock.Location.Y, dock.Location.X))
                throw new InvalidOperationException("A Dock moved during terrain sampling. No Dock was changed; retry.");
        }
        var report = docks.Select((d, i) => new DockTerrainSyncResult(d.Id, d.EllipsoidHeightMeters, samples[i].EllipsoidHeightMeters)).ToArray();
        var heights = report.ToDictionary(d => d.DockId, d => d.TerrainEllipsoidHeightMeters);
        foreach (var dock in docks) dock.EllipsoidHeightMeters = heights[dock.Id];
        var snapshots = await db.VehicleTelemetrySnapshots.ToArrayAsync(cancellationToken);
        foreach (var snapshot in snapshots)
        {
            var telemetry = DatabaseSimulatorStateStore.Deserialize<VehicleTelemetry>(snapshot.Payload);
            if (!heights.TryGetValue(telemetry.HomeDockId, out var height))
                throw new InvalidOperationException($"Home Dock '{telemetry.HomeDockId}' was not found. No Dock was changed.");
            snapshot.Payload = DatabaseSimulatorStateStore.Serialize(AlignGroundedTelemetry(telemetry, height,
                report.Single(d => d.DockId == telemetry.HomeDockId).PreviousHeightMeters));
            snapshot.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return report;
    }

    public static VehicleTelemetry AlignGroundedTelemetry(VehicleTelemetry telemetry, double terrainHeight, double previousHomeHeight)
    {
        var groundAltitude = telemetry.AltitudeReference == AltitudeReference.Wgs84Ellipsoid ? previousHomeHeight : 0;
        if (telemetry.InAir || Math.Abs(telemetry.AltitudeMeters - groundAltitude) > 0.01 || telemetry.FlightState is
            VehicleFlightState.Mission or VehicleFlightState.Holding or VehicleFlightState.Returning or
            VehicleFlightState.TakingOff or VehicleFlightState.Landing || !double.IsFinite(terrainHeight))
            throw new InvalidOperationException("Dock terrain cannot be synchronized while a UAV is airborne or its state is uncertain.");
        return telemetry with { AltitudeReference = AltitudeReference.Wgs84Ellipsoid, AltitudeMeters = terrainHeight,
            EllipsoidHeightMeters = terrainHeight, TerrainElevationMeters = terrainHeight,
            TerrainClearanceMeters = 0, AmslAltitudeMeters = null };
    }

    private static async Task RequireStationaryAsync(IocDbContext db, CancellationToken cancellationToken)
    {
        var terminal = new[] { MissionExecutionStatus.Completed, MissionExecutionStatus.Cancelled, MissionExecutionStatus.Failed, MissionExecutionStatus.Aborted };
        if (await db.MissionExecutions.AnyAsync(e => !terminal.Contains(e.Status), cancellationToken) ||
            await db.VehicleCommands.AnyAsync(c => c.Status == CommandStatus.Accepted || c.Status == CommandStatus.Executing, cancellationToken))
            throw new InvalidOperationException("Finish active executions/commands before synchronizing Dock terrain.");
        var heights = await db.Docks.ToDictionaryAsync(d => d.Id, d => d.EllipsoidHeightMeters, cancellationToken);
        foreach (var payload in await db.VehicleTelemetrySnapshots.Select(t => t.Payload).ToArrayAsync(cancellationToken))
        {
            var telemetry = DatabaseSimulatorStateStore.Deserialize<VehicleTelemetry>(payload);
            AlignGroundedTelemetry(telemetry, heights[telemetry.HomeDockId], heights[telemetry.HomeDockId]);
        }
    }

    internal static async Task RequireOfflineAsync(IocDbContext db, CancellationToken cancellationToken)
    {
        var application = new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()).ApplicationName;
        var connections = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid() AND backend_type='client backend' AND application_name <> {0}", application ?? "").SingleAsync(cancellationToken);
        if (connections != 0) throw new InvalidOperationException("Stop the API and close other database sessions before synchronizing Dock terrain. Cached runtimes must not use the previous datum.");
    }
}
