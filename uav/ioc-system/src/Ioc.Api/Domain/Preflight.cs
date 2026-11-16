namespace Ioc.Api.Domain;

public enum PreflightDecision
{
    Accepted,
    Rejected
}

public enum PreflightCheckSource
{
    Ioc,
    Ua
}

public enum PreflightCheckStatus
{
    Passed,
    Warning,
    Failed
}

public sealed record PreflightCheck(
    string Code,
    string Name,
    PreflightCheckSource Source,
    PreflightCheckStatus Status,
    string Message,
    double? ActualValue = null,
    double? RequiredValue = null,
    string? Unit = null);

public sealed record UaPreflightResult(
    PreflightDecision Decision,
    DateTimeOffset CheckedAt,
    string? Message);

public sealed record MissionPreflightAssessment(
    Guid Id,
    string VehicleId,
    Guid MissionDefinitionId,
    int MissionDefinitionVersion,
    PreflightDecision Decision,
    DateTimeOffset CheckedAt,
    DateTimeOffset ExpiresAt,
    double EstimatedDistanceMeters,
    int EstimatedFlightTimeSeconds,
    double CurrentBatteryPercent,
    double EstimatedBatteryUsePercent,
    double ProjectedLandingBatteryPercent,
    double RequiredReserveBatteryPercent,
    double? MinimumTerrainClearanceMeters,
    int TerrainSampleCount,
    double? MinimumObstacleClearanceMeters,
    int MappedObstacleCount,
    IReadOnlyList<PreflightCheck> Checks,
    UaPreflightResult UaResult);

public sealed class PreflightRejectedException(MissionPreflightAssessment assessment)
    : InvalidOperationException("Mission preflight was rejected.")
{
    public MissionPreflightAssessment Assessment { get; } = assessment;
}
