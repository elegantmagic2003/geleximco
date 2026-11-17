using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IMissionExecutionService
{
    IReadOnlyCollection<MissionExecution> GetExecutions(string? vehicleId = null);
    MissionExecution? GetExecution(Guid executionId);
    MissionExecution? GetActiveExecution(string vehicleId);
    MissionExecution Create(MissionDefinition definition);
    MissionExecution AttachCommand(Guid executionId, Guid commandId);
    MissionExecution UpdateProgress(
        Guid executionId,
        MissionExecutionStatus status,
        int? currentWaypointSequence = null,
        double? progressPercent = null);
    MissionExecution Fail(Guid executionId, string failureCode, string failureMessage);
    MissionExecution SaveLivePlan(Guid executionId, int expectedRevision, ExecutionRouteState plan, MissionExecutionStatus? status = null);
}
