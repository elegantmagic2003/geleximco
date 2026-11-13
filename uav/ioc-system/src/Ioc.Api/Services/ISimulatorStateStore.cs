using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed record SimulatorVehicleRegistration(
    string Id,
    string DisplayName,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    string HomeDockId,
    bool Online);

public sealed record SimulatorDockRegistration(
    string Id,
    string DisplayName,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    string PairedVehicleId,
    double Latitude,
    double Longitude,
    double EllipsoidHeightMeters,
    bool Online);

public interface ISimulatorStateStore
{
    IReadOnlyCollection<SimulatorVehicleRegistration> GetVehicles();
    IReadOnlyCollection<SimulatorDockRegistration> GetDocks();
    IReadOnlyCollection<VehicleTelemetry> GetVehicleTelemetry();
    IReadOnlyCollection<DockTelemetry> GetDockTelemetry();
    void SaveVehicleTelemetry(VehicleTelemetry telemetry);
    void SaveDockTelemetry(DockTelemetry telemetry);
}
