using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed record AltitudeNormalizationReport(int DefinitionWaypoints, int ExecutionWaypoints, int LivePlans, int VehicleSnapshots);

// Offline, idempotent conversion. Reference tags are the per-value migration markers.
public sealed class AltitudeDatumNormalizer(IDbContextFactory<IocDbContext> contexts, ITerrainElevationProvider terrain)
{
    public static double ConvertHeight(double value, AltitudeReference reference, double homeHeight, double? terrainHeight = null) =>
        reference switch
        {
            AltitudeReference.Wgs84Ellipsoid => value,
            AltitudeReference.RelativeToHome => value + homeHeight,
            AltitudeReference.RelativeToTerrain when terrainHeight.HasValue => value + terrainHeight.Value,
            AltitudeReference.MeanSeaLevel => throw new InvalidOperationException("Legacy MSL altitude needs a geoid model; no heights were changed."),
            _ => throw new InvalidOperationException("Legacy altitude cannot be converted without its terrain/datum. No heights were changed.")
        };

    public async Task<AltitudeNormalizationReport> NormalizeAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await DockTerrainSynchronizer.RequireOfflineAsync(db, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var terminal = new[] { MissionExecutionStatus.Completed, MissionExecutionStatus.Cancelled, MissionExecutionStatus.Failed, MissionExecutionStatus.Aborted };
        if (await db.MissionExecutions.AnyAsync(e => !terminal.Contains(e.Status), cancellationToken) ||
            await db.VehicleCommands.AnyAsync(c => c.Status == CommandStatus.Accepted || c.Status == CommandStatus.Executing, cancellationToken))
            throw new InvalidOperationException("Finish active executions and commands before converting altitude datums.");
        var homes = await db.Docks.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.EllipsoidHeightMeters, cancellationToken);
        var vehicles = await db.VehicleTelemetrySnapshots.ToArrayAsync(cancellationToken);
        foreach (var snapshot in vehicles)
        {
            var t = ReadSnapshot(snapshot.Payload);
            DockTerrainSynchronizer.AlignGroundedTelemetry(t, homes[t.HomeDockId], homes[t.HomeDockId]);
        }
        var definitions = await db.MissionDefinitions.Include(m => m.Waypoints).ToArrayAsync(cancellationToken);
        var executions = await db.MissionExecutions.Include(e => e.WaypointSnapshot).ToArrayAsync(cancellationToken);
        var coordinates = definitions.SelectMany(m => m.Waypoints.Select(w => (w.AltitudeReference, new GeoCoordinate(w.Location.Y, w.Location.X))))
            .Concat(executions.SelectMany(e => e.WaypointSnapshot.Select(w => (w.AltitudeReference, new GeoCoordinate(w.Location.Y, w.Location.X)))))
            .Where(w => w.AltitudeReference == AltitudeReference.RelativeToTerrain).Select(w => w.Item2).ToList();
        foreach (var execution in executions.Where(e => e.LivePlanJson is not null))
        {
            var plan = JsonSerializer.Deserialize<ExecutionRouteState>(execution.LivePlanJson!)!;
            coordinates.AddRange(plan.Waypoints.Concat(plan.Changes.SelectMany(c => c.Waypoints))
                .Where(w => w.AltitudeReference == AltitudeReference.RelativeToTerrain).Select(w => new GeoCoordinate(w.Latitude, w.Longitude)));
        }
        coordinates.AddRange(vehicles.Select(snapshot => ReadSnapshot(snapshot.Payload))
            .Where(t => t.AltitudeReference == AltitudeReference.RelativeToTerrain).Select(t => new GeoCoordinate(t.Latitude, t.Longitude)));
        var positions = coordinates.Distinct().ToArray();
        var heights = new Dictionary<GeoCoordinate, double>();
        if (positions.Length > 0)
        {
            var samples = await terrain.SampleAsync(positions, cancellationToken);
            if (samples.Count != positions.Length) throw new InvalidOperationException("Incomplete legacy terrain profile. No heights were changed.");
            for (var i = 0; i < positions.Length; i++)
            {
                if (!double.IsFinite(samples[i].EllipsoidHeightMeters) || samples[i].Latitude != positions[i].Latitude || samples[i].Longitude != positions[i].Longitude)
                    throw new InvalidOperationException("Invalid legacy terrain profile. No heights were changed.");
                heights[positions[i]] = samples[i].EllipsoidHeightMeters;
            }
        }
        double Height(double value, AltitudeReference reference, string home, GeoCoordinate position)
        {
            var converted = ConvertHeight(value, reference, homes[home], heights.GetValueOrDefault(position, double.NaN));
            if (!double.IsFinite(converted)) throw new InvalidOperationException("Altitude normalization returned a non-finite value. No heights were changed.");
            return converted;
        }
        var definitionCount = 0; var executionCount = 0; var liveCount = 0; var vehicleCount = 0;
        foreach (var mission in definitions)
            foreach (var point in mission.Waypoints.Where(p => p.AltitudeReference != AltitudeReference.Wgs84Ellipsoid))
            {
                point.AltitudeMeters = Height(point.AltitudeMeters, point.AltitudeReference, mission.HomeDockId, new(point.Location.Y, point.Location.X));
                point.AltitudeReference = AltitudeReference.Wgs84Ellipsoid; definitionCount++;
            }
        foreach (var execution in executions)
        {
            foreach (var point in execution.WaypointSnapshot.Where(p => p.AltitudeReference != AltitudeReference.Wgs84Ellipsoid))
            {
                point.AltitudeMeters = Height(point.AltitudeMeters, point.AltitudeReference, execution.HomeDockId, new(point.Location.Y, point.Location.X));
                point.AltitudeReference = AltitudeReference.Wgs84Ellipsoid; executionCount++;
            }
            if (execution.LivePlanJson is null) continue;
            var plan = JsonSerializer.Deserialize<ExecutionRouteState>(execution.LivePlanJson)!;
            MissionWaypoint ConvertPoint(MissionWaypoint point) => point with {
                AltitudeMeters = Height(point.AltitudeMeters, point.AltitudeReference, execution.HomeDockId, new(point.Latitude, point.Longitude)),
                AltitudeReference = AltitudeReference.Wgs84Ellipsoid };
            var updated = plan with { Waypoints = plan.Waypoints.Select(ConvertPoint).ToArray(),
                Changes = plan.Changes.Select(c => c with { Waypoints = c.Waypoints.Select(ConvertPoint).ToArray() }).ToArray() };
            var json = JsonSerializer.Serialize(updated);
            if (!EquivalentJson(json, execution.LivePlanJson)) { execution.LivePlanJson = json; liveCount++; }
        }
        foreach (var snapshot in vehicles)
        {
            var t = ReadSnapshot(snapshot.Payload);
            var height = Height(t.AltitudeMeters, t.AltitudeReference, t.HomeDockId, new(t.Latitude, t.Longitude));
            var updated = t with { AltitudeMeters = height, AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
                EllipsoidHeightMeters = height, AmslAltitudeMeters = null };
            var json = DatabaseSimulatorStateStore.Serialize(updated);
            if (!EquivalentJson(json, snapshot.Payload)) { snapshot.Payload = json; vehicleCount++; }
        }
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE docks, mission_definitions, mission_waypoints, mission_executions, mission_execution_waypoints, vehicle_commands, vehicle_telemetry_snapshots IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
        await DockTerrainSynchronizer.RequireOfflineAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(definitionCount, executionCount, liveCount, vehicleCount);
    }

    private static VehicleTelemetry ReadSnapshot(string json)
    {
        var snapshot = DatabaseSimulatorStateStore.Deserialize<VehicleTelemetry>(json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("altitudeReference", out _) ? snapshot
            : snapshot with { AltitudeReference = AltitudeReference.RelativeToHome };
    }

    public static bool EquivalentJson(string first, string second) => JsonNode.DeepEquals(JsonNode.Parse(first), JsonNode.Parse(second));

    public static async Task RequireCanonicalAsync(IocDbContext db, CancellationToken cancellationToken)
    {
        if (await db.MissionWaypoints.AnyAsync(w => w.AltitudeReference != AltitudeReference.Wgs84Ellipsoid, cancellationToken) ||
            await db.MissionExecutionWaypoints.AnyAsync(w => w.AltitudeReference != AltitudeReference.Wgs84Ellipsoid, cancellationToken))
            throw new InvalidOperationException("Run --normalize-altitudes offline before using legacy mission data.");
        foreach (var payload in await db.VehicleTelemetrySnapshots.Select(s => s.Payload).ToArrayAsync(cancellationToken))
            if (ReadSnapshot(payload).AltitudeReference != AltitudeReference.Wgs84Ellipsoid)
                throw new InvalidOperationException("Run --normalize-altitudes offline before using legacy telemetry.");
        foreach (var json in await db.MissionExecutions.Where(e => e.LivePlanJson != null).Select(e => e.LivePlanJson!).ToArrayAsync(cancellationToken))
        {
            var plan = JsonSerializer.Deserialize<ExecutionRouteState>(json)!;
            if (plan.Waypoints.Concat(plan.Changes.SelectMany(c => c.Waypoints)).Any(w => w.AltitudeReference != AltitudeReference.Wgs84Ellipsoid))
                throw new InvalidOperationException("Run --normalize-altitudes offline before using legacy execution plan history.");
        }
    }
}
