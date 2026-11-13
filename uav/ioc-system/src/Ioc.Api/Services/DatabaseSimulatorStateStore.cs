using System.Text.Json;
using System.Text.Json.Serialization;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class DatabaseSimulatorStateStore(
    IDbContextFactory<IocDbContext> contextFactory) : ISimulatorStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly object _writeSync = new();

    public IReadOnlyCollection<SimulatorVehicleRegistration> GetVehicles()
    {
        using var db = contextFactory.CreateDbContext();
        return db.Vehicles.AsNoTracking().OrderBy(item => item.Id).Select(item =>
            new SimulatorVehicleRegistration(
                item.Id,
                item.DisplayName,
                item.Model,
                item.SerialNumber,
                item.FirmwareVersion,
                item.HomeDockId,
                item.Enabled)).ToArray();
    }

    public IReadOnlyCollection<SimulatorDockRegistration> GetDocks()
    {
        using var db = contextFactory.CreateDbContext();
        return db.Docks.AsNoTracking().OrderBy(item => item.Id).AsEnumerable().Select(item =>
            new SimulatorDockRegistration(
                item.Id,
                item.DisplayName,
                item.Model,
                item.SerialNumber,
                item.FirmwareVersion,
                item.PairedVehicleId,
                item.Location.Y,
                item.Location.X,
                item.EllipsoidHeightMeters,
                item.Enabled)).ToArray();
    }

    public IReadOnlyCollection<VehicleTelemetry> GetVehicleTelemetry()
    {
        using var db = contextFactory.CreateDbContext();
        return db.VehicleTelemetrySnapshots.AsNoTracking()
            .Select(item => item.Payload)
            .AsEnumerable()
            .Select(Deserialize<VehicleTelemetry>)
            .ToArray();
    }

    public IReadOnlyCollection<DockTelemetry> GetDockTelemetry()
    {
        using var db = contextFactory.CreateDbContext();
        return db.DockTelemetrySnapshots.AsNoTracking()
            .Select(item => item.Payload)
            .AsEnumerable()
            .Select(Deserialize<DockTelemetry>)
            .ToArray();
    }

    public void SaveVehicleTelemetry(VehicleTelemetry telemetry)
    {
        lock (_writeSync)
        {
            using var db = contextFactory.CreateDbContext();
            var payload = Serialize(telemetry);
            var updated = db.VehicleTelemetrySnapshots
                .Where(item => item.VehicleId == telemetry.VehicleId)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Payload, payload)
                    .SetProperty(item => item.UpdatedAt, telemetry.Timestamp));
            if (updated == 0)
            {
                db.VehicleTelemetrySnapshots.Add(new VehicleTelemetrySnapshotEntity
                {
                    VehicleId = telemetry.VehicleId,
                    Payload = payload,
                    UpdatedAt = telemetry.Timestamp
                });
                db.SaveChanges();
            }
        }
    }

    public void SaveDockTelemetry(DockTelemetry telemetry)
    {
        lock (_writeSync)
        {
            using var db = contextFactory.CreateDbContext();
            var payload = Serialize(telemetry);
            var updated = db.DockTelemetrySnapshots
                .Where(item => item.DockId == telemetry.DockId)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Payload, payload)
                    .SetProperty(item => item.UpdatedAt, telemetry.Timestamp));
            if (updated == 0)
            {
                db.DockTelemetrySnapshots.Add(new DockTelemetrySnapshotEntity
                {
                    DockId = telemetry.DockId,
                    Payload = payload,
                    UpdatedAt = telemetry.Timestamp
                });
                db.SaveChanges();
            }
        }
    }

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    internal static T Deserialize<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, JsonOptions)
        ?? throw new InvalidOperationException($"Stored simulator snapshot could not be read as {typeof(T).Name}.");
}
