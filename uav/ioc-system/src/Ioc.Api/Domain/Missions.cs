namespace Ioc.Api.Domain;

public enum MissionDefinitionStatus
{
    Draft,
    Active,
    Inactive,
    Deleted
}

public enum MissionType
{
    Patrol,
    IncidentResponse
}

public enum MissionExecutionStatus
{
    Created,
    Uploading,
    Ready,
    Starting,
    Executing,
    Paused,
    Aborting,
    Returning,
    Landing,
    Completed,
    Cancelled,
    Failed,
    Aborted
}

public sealed record MissionWaypointInput(
    double Latitude,
    double Longitude,
    double AltitudeMeters,
    AltitudeReference AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
    double SpeedMetersPerSecond = 12,
    int HoldSeconds = 0);

public sealed record MissionWaypoint(
    int Sequence,
    double Latitude,
    double Longitude,
    double AltitudeMeters,
    AltitudeReference AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
    double SpeedMetersPerSecond = 12,
    int HoldSeconds = 0,
    Guid Id = default);

public sealed record SaveMissionDefinitionRequest(
    string Name,
    string VehicleId,
    MissionType Type,
    IReadOnlyList<MissionWaypointInput> Waypoints);

public sealed record MissionDefinition(
    Guid Id,
    string Name,
    string VehicleId,
    string HomeDockId,
    MissionType Type,
    int Version,
    MissionDefinitionStatus Status,
    IReadOnlyList<MissionWaypoint> Waypoints,
    double EstimatedDistanceMeters,
    int EstimatedDurationSeconds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record MissionExecution(
    Guid Id,
    Guid MissionDefinitionId,
    int MissionDefinitionVersion,
    MissionType Type,
    string VehicleId,
    string HomeDockId,
    IReadOnlyList<MissionWaypoint> WaypointSnapshot,
    MissionExecutionStatus Status,
    Guid? CommandId,
    int? CurrentWaypointSequence,
    double ProgressPercent,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FailureCode,
    string? FailureMessage)
{
    public ExecutionRouteState? LivePlan { get; init; }
}

public sealed record ExecutionPlanChange(int Revision, string IdempotencyKey, DateTimeOffset AppliedAt,
    IReadOnlyList<MissionWaypoint> Waypoints);

public sealed record ExecutionRouteState(int Revision, IReadOnlyList<MissionWaypoint> Waypoints,
    IReadOnlyList<Guid> CompletedWaypointIds, Guid? CurrentWaypointId, string Phase,
    double ObservedSeconds, IReadOnlyList<ExecutionPlanChange> Changes);

public sealed record AmendExecutionRequest(int ExpectedRevision, string IdempotencyKey,
    IReadOnlyList<MissionWaypoint> Waypoints);

public sealed record MissionValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    double EstimatedDistanceMeters,
    int EstimatedDurationSeconds);

public sealed record StartMissionRequest(string? IdempotencyKey, Guid? MissionDefinitionId = null, int? MissionDefinitionVersion = null);

public sealed record StartMissionResult(
    MissionExecution Execution,
    VehicleCommand Command,
    MissionPreflightAssessment? Preflight);
