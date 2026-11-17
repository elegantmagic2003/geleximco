using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IUaGateway
{
    ExecutionRouteState? GetExecutionPlan(Guid executionId) => null;
    Task<MissionExecution> AmendExecutionAsync(Guid executionId, AmendExecutionRequest request,
        CancellationToken cancellationToken) => throw new NotSupportedException("Live mission amendments are not supported by this gateway.");
    IReadOnlyCollection<VehicleSummary> GetVehicles();
    VehicleSummary? GetVehicle(string vehicleId);
    VehicleTelemetry? GetTelemetry(string vehicleId);
    IReadOnlyCollection<DockSummary> GetDocks();
    DockSummary? GetDock(string dockId);
    DockTelemetry? GetDockTelemetry(string dockId);
    IReadOnlyCollection<AvailableCommand> GetAvailableCommands(string vehicleId);
    IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null);
    VehicleCommand? GetCommandByIdempotency(string vehicleId, string type, string idempotencyKey);
    Task<UaPreflightResult> CheckPreflightAsync(
        MissionDefinition mission,
        CancellationToken cancellationToken);
    Task<VehicleCommand> SendCommandAsync(
        string vehicleId,
        string commandType,
        string? idempotencyKey,
        CancellationToken cancellationToken);
    Task<VehicleCommand> StartMissionAsync(
        MissionDefinition mission,
        Guid missionExecutionId,
        string? idempotencyKey,
        CancellationToken cancellationToken);
}

