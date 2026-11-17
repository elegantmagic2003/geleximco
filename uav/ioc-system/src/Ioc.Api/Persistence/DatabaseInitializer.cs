using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Persistence;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<IocDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        await db.MissionExecutions
            .Where(item => item.Status != MissionExecutionStatus.Completed &&
                item.Status != MissionExecutionStatus.Cancelled &&
                item.Status != MissionExecutionStatus.Failed &&
                item.Status != MissionExecutionStatus.Aborted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, MissionExecutionStatus.Failed)
                .SetProperty(item => item.FailureCode, "SIMULATOR_RESTARTED")
                .SetProperty(item => item.FailureMessage,
                    "The IOC simulator restarted before the execution reached a terminal state.")
                .SetProperty(item => item.CompletedAt, now)
                .SetProperty(item => item.UpdatedAt, now),
                cancellationToken);
        await db.VehicleCommands
            .Where(item => item.Status == CommandStatus.Created ||
                item.Status == CommandStatus.Accepted ||
                item.Status == CommandStatus.Executing)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, CommandStatus.Unknown)
                .SetProperty(item => item.Message,
                    "The IOC simulator restarted before reporting a terminal command status.")
                .SetProperty(item => item.UpdatedAt, now),
                cancellationToken);

        if (!await db.Vehicles.AnyAsync(cancellationToken))
        {
            db.Vehicles.AddRange(
                Vehicle("Q20N-01", "Q20N Alpha", "Q20N-GX-0001", "2.4.1-sim", "Q20-DOCK-01", true),
                Vehicle("Q20N-02", "Q20N Bravo", "Q20N-GX-0002", "2.4.1-sim", "Q20-DOCK-02", true),
                Vehicle("Q20N-03", "Q20N Charlie", "Q20N-GX-0003", "2.3.8-sim", "Q20-DOCK-03", true),
                Vehicle("Q20N-04", "Q20N Delta", "Q20N-GX-0004", "2.3.8-sim", "Q20-DOCK-04", false));
        }

        if (!await db.Docks.AnyAsync(cancellationToken))
        {
            DockEntity[] docks = [
                Dock("Q20-DOCK-01", "Dock North", "DOCK-GX-0001", "1.9.0-sim", "Q20N-01", 20.99120, 105.86140, true),
                Dock("Q20-DOCK-02", "Dock East", "DOCK-GX-0002", "1.9.0-sim", "Q20N-02", 20.99450, 105.86600, true),
                Dock("Q20-DOCK-03", "Dock South", "DOCK-GX-0003", "1.9.0-sim", "Q20N-03", 20.98831, 105.85472, true),
                Dock("Q20-DOCK-04", "Dock Maintenance", "DOCK-GX-0004", "1.8.4-sim", "Q20N-04", 20.98390, 105.84810, false)
            ];
            // Seed ground-level demo Docks from real terrain, never a placeholder height.
            var terrain = services.GetRequiredService<ITerrainElevationProvider>();
            var samples = await terrain.SampleAsync(docks.Select(d => new GeoCoordinate(d.Location.Y, d.Location.X)).ToArray(), cancellationToken);
            if (samples.Count != docks.Length || samples.Where((sample, i) =>
                    !double.IsFinite(sample.EllipsoidHeightMeters) ||
                    sample.Latitude != docks[i].Location.Y || sample.Longitude != docks[i].Location.X).Any())
                throw new InvalidOperationException("Cannot initialize demo Docks without valid terrain at their coordinates.");
            for (var i = 0; i < docks.Length; i++) docks[i].EllipsoidHeightMeters = samples[i].EllipsoidHeightMeters;
            db.Docks.AddRange(docks);
        }

        if (!await db.VehicleTelemetrySnapshots.AnyAsync(cancellationToken))
        {
            var homes = await db.Docks.ToDictionaryAsync(d => d.Id, cancellationToken);
            foreach (var dock in db.Docks.Local) homes[dock.Id] = dock;
            db.VehicleTelemetrySnapshots.AddRange(SimulatorSeedData.Vehicles(now).Select(item => item with {
                Latitude = homes[item.HomeDockId].Location.Y, Longitude = homes[item.HomeDockId].Location.X,
                AltitudeMeters = homes[item.HomeDockId].EllipsoidHeightMeters,
                EllipsoidHeightMeters = homes[item.HomeDockId].EllipsoidHeightMeters,
                TerrainElevationMeters = homes[item.HomeDockId].EllipsoidHeightMeters
            }).Select(item =>
                new VehicleTelemetrySnapshotEntity
                {
                    VehicleId = item.VehicleId,
                    Payload = DatabaseSimulatorStateStore.Serialize(item),
                    UpdatedAt = item.Timestamp
                }));
        }

        if (!await db.DockTelemetrySnapshots.AnyAsync(cancellationToken))
        {
            db.DockTelemetrySnapshots.AddRange(SimulatorSeedData.Docks(now).Select(item =>
                new DockTelemetrySnapshotEntity
                {
                    DockId = item.DockId,
                    Payload = DatabaseSimulatorStateStore.Serialize(item),
                    UpdatedAt = item.Timestamp
                }));
        }

        if (!await db.TrafficAlerts.AnyAsync(cancellationToken))
        {
            db.TrafficAlerts.AddRange(
                Alert(
                    "ALT-DEMO-0001",
                    "Xe dừng bất thường trên làn đường",
                    "Cảnh báo demo từ camera cố định.",
                    TrafficAlertType.StoppedVehicle,
                    AlertSeverity.High,
                    TrafficAlertStatus.New,
                    20.99610,
                    105.86820,
                    "CAM-PVCG-012",
                    now.AddMinutes(-8)),
                Alert(
                    "ALT-DEMO-0002",
                    "Ùn tắc cục bộ",
                    "Cảnh báo demo phục vụ hiển thị GIS.",
                    TrafficAlertType.Congestion,
                    AlertSeverity.Medium,
                    TrafficAlertStatus.Acknowledged,
                    20.98720,
                    105.85280,
                    "CAM-PVCG-018",
                    now.AddMinutes(-21)));
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var snapshot in await db.VehicleTelemetrySnapshots.ToArrayAsync(cancellationToken))
        {
            var telemetry = DatabaseSimulatorStateStore.Deserialize<VehicleTelemetry>(snapshot.Payload);
            var interruptedInFlightState = telemetry.FlightState is
                VehicleFlightState.TakingOff or
                VehicleFlightState.Mission or
                VehicleFlightState.Returning or
                VehicleFlightState.Landing;
            if (!interruptedInFlightState && telemetry.ActiveMissionExecutionId is null)
            {
                continue;
            }

            var reconciled = telemetry with
            {
                Timestamp = now,
                FlightState = telemetry.InAir ? VehicleFlightState.Holding : VehicleFlightState.Standby,
                GroundSpeedMetersPerSecond = 0,
                ActiveMissionExecutionId = null,
                CurrentWaypointSequence = null,
                MissionProgressPercent = null
            };
            snapshot.Payload = DatabaseSimulatorStateStore.Serialize(reconciled);
            snapshot.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static VehicleEntity Vehicle(
        string id, string name, string serialNumber, string firmware, string dockId, bool enabled) => new()
    {
        Id = id,
        DisplayName = name,
        Model = "United Aircraft Q20N",
        SerialNumber = serialNumber,
        FirmwareVersion = firmware,
        HomeDockId = dockId,
        Enabled = enabled
    };

    private static DockEntity Dock(
        string id, string name, string serialNumber, string firmware, string vehicleId,
        double latitude, double longitude, bool enabled) => new()
    {
        Id = id,
        DisplayName = name,
        Model = "United Aircraft Q20 Dock",
        SerialNumber = serialNumber,
        FirmwareVersion = firmware,
        PairedVehicleId = vehicleId,
        Location = PersistenceMapper.Point(latitude, longitude),
        EllipsoidHeightMeters = 0,
        Enabled = enabled
    };

    private static TrafficAlertEntity Alert(
        string code,
        string title,
        string description,
        TrafficAlertType type,
        AlertSeverity severity,
        TrafficAlertStatus status,
        double latitude,
        double longitude,
        string sourceId,
        DateTimeOffset detectedAt) => new()
    {
        Id = Guid.NewGuid(),
        Code = code,
        Title = title,
        Description = description,
        Type = type,
        Severity = severity,
        Status = status,
        Location = PersistenceMapper.Point(latitude, longitude),
        RoadSegment = "Pháp Vân - Cầu Giẽ",
        SourceType = AlertSourceType.FixedCamera,
        SourceId = sourceId,
        DetectedAt = detectedAt,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };
}
