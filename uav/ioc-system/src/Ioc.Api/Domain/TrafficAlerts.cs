namespace Ioc.Api.Domain;

public enum TrafficAlertType
{
    Unknown,
    Accident,
    Congestion,
    StoppedVehicle,
    WrongWayVehicle,
    Obstacle,
    LostCargo,
    FireOrSmoke,
    Pedestrian,
    RoadDamage,
    WeatherHazard,
    Other
}

public enum AlertSeverity
{
    Low,
    Medium,
    High,
    Critical
}

public enum TrafficAlertStatus
{
    New,
    Acknowledged,
    Investigating,
    Resolved,
    Dismissed
}

public enum AlertSourceType
{
    Manual,
    FixedCamera,
    Uav,
    ExternalSystem,
    EdgeAi
}

public sealed record TrafficAlert(
    Guid Id,
    string Code,
    string Title,
    string? Description,
    TrafficAlertType Type,
    AlertSeverity Severity,
    TrafficAlertStatus Status,
    double Latitude,
    double Longitude,
    string? RoadSegment,
    string? Direction,
    string? Lane,
    string? KilometerMarker,
    AlertSourceType SourceType,
    string? SourceId,
    DateTimeOffset DetectedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt);

public sealed record SaveTrafficAlertRequest(
    string Title,
    string? Description,
    TrafficAlertType Type,
    AlertSeverity Severity,
    double Latitude,
    double Longitude,
    string? RoadSegment,
    string? Direction,
    string? Lane,
    string? KilometerMarker,
    AlertSourceType SourceType,
    string? SourceId,
    DateTimeOffset DetectedAt);

public sealed record ChangeTrafficAlertStatusRequest(TrafficAlertStatus Status);

public sealed record TrafficAlertValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

public sealed class TrafficAlertValidationException : Exception
{
    public TrafficAlertValidationException(IReadOnlyList<string> errors)
        : base(string.Join(" ", errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}
