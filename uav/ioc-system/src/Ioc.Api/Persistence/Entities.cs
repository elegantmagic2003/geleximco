using Ioc.Api.Domain;
using NetTopologySuite.Geometries;

namespace Ioc.Api.Persistence;

public sealed class BuildingDatasetTile
{
    public required string Id { get; set; }
    public required Polygon Bounds { get; set; }
    public string? SourceXml { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public DateTimeOffset? AttemptedAt { get; set; }
    public string? LastError { get; set; }
}

public sealed class StoredBuilding
{
    public required string TileId { get; set; }
    public required string OsmId { get; set; }
    public required Geometry Footprint { get; set; }
    public double HeightMeters { get; set; }
    public bool HeightEstimated { get; set; }
    public double GroundEllipsoidHeightMeters { get; set; }
}

public sealed class VehicleEntity
{
    public required string Id { get; set; }
    public required string DisplayName { get; set; }
    public required string Model { get; set; }
    public required string SerialNumber { get; set; }
    public required string FirmwareVersion { get; set; }
    public required string HomeDockId { get; set; }
    public bool Enabled { get; set; }
}

public sealed class DockEntity
{
    public required string Id { get; set; }
    public required string DisplayName { get; set; }
    public required string Model { get; set; }
    public required string SerialNumber { get; set; }
    public required string FirmwareVersion { get; set; }
    public required string PairedVehicleId { get; set; }
    public required Point Location { get; set; }
    public double EllipsoidHeightMeters { get; set; }
    public bool Enabled { get; set; }
}

public sealed class VehicleTelemetrySnapshotEntity
{
    public required string VehicleId { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class DockTelemetrySnapshotEntity
{
    public required string DockId { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MissionDefinitionEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string VehicleId { get; set; }
    public required string HomeDockId { get; set; }
    public MissionType Type { get; set; }
    public int Version { get; set; }
    public MissionDefinitionStatus Status { get; set; }
    public double EstimatedDistanceMeters { get; set; }
    public int EstimatedDurationSeconds { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint ConcurrencyToken { get; set; }
    public List<MissionWaypointEntity> Waypoints { get; set; } = [];
}

public sealed class MissionWaypointEntity
{
    public Guid Id { get; set; }
    public Guid MissionDefinitionId { get; set; }
    public int Sequence { get; set; }
    public required Point Location { get; set; }
    public double AltitudeMeters { get; set; }
    public AltitudeReference AltitudeReference { get; set; } = AltitudeReference.Wgs84Ellipsoid;
    public double SpeedMetersPerSecond { get; set; }
    public int HoldSeconds { get; set; }
}

public sealed class MissionExecutionEntity
{
    public string? LivePlanJson { get; set; }
    public Guid Id { get; set; }
    public Guid MissionDefinitionId { get; set; }
    public int MissionDefinitionVersion { get; set; }
    public MissionType Type { get; set; }
    public required string VehicleId { get; set; }
    public required string HomeDockId { get; set; }
    public MissionExecutionStatus Status { get; set; }
    public Guid? CommandId { get; set; }
    public int? CurrentWaypointSequence { get; set; }
    public double ProgressPercent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public uint ConcurrencyToken { get; set; }
    public List<MissionExecutionWaypointEntity> WaypointSnapshot { get; set; } = [];
}

public sealed class MissionExecutionWaypointEntity
{
    public Guid Id { get; set; }
    public Guid MissionExecutionId { get; set; }
    public int Sequence { get; set; }
    public required Point Location { get; set; }
    public double AltitudeMeters { get; set; }
    public AltitudeReference AltitudeReference { get; set; } = AltitudeReference.Wgs84Ellipsoid;
    public double SpeedMetersPerSecond { get; set; }
    public int HoldSeconds { get; set; }
}

public sealed class VehicleCommandEntity
{
    public Guid Id { get; set; }
    public required string VehicleId { get; set; }
    public required string Type { get; set; }
    public required string IdempotencyKey { get; set; }
    public CommandStatus Status { get; set; }
    public Guid? MissionExecutionId { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint ConcurrencyToken { get; set; }
}

public sealed class TrafficAlertEntity
{
    public Guid Id { get; set; }
    public required string Code { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public TrafficAlertType Type { get; set; }
    public AlertSeverity Severity { get; set; }
    public TrafficAlertStatus Status { get; set; }
    public required Point Location { get; set; }
    public string? RoadSegment { get; set; }
    public string? Direction { get; set; }
    public string? Lane { get; set; }
    public string? KilometerMarker { get; set; }
    public AlertSourceType SourceType { get; set; }
    public string? SourceId { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public uint ConcurrencyToken { get; set; }
}
