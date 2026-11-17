using Ioc.Api.Domain;
using System.Text.Json;
using NetTopologySuite.Geometries;

namespace Ioc.Api.Persistence;

internal static class PersistenceMapper
{
    public static Point Point(double latitude, double longitude) =>
        new(longitude, latitude) { SRID = 4326 };

    public static MissionDefinition ToDomain(this MissionDefinitionEntity entity) => new(
        entity.Id,
        entity.Name,
        entity.VehicleId,
        entity.HomeDockId,
        entity.Type,
        entity.Version,
        entity.Status,
        entity.Waypoints.OrderBy(item => item.Sequence).Select(item => new MissionWaypoint(
            item.Sequence,
            item.Location.Y,
            item.Location.X,
            item.AltitudeMeters,
            item.AltitudeReference,
            item.SpeedMetersPerSecond,
            item.HoldSeconds, item.Id)).ToArray(),
        entity.EstimatedDistanceMeters,
        entity.EstimatedDurationSeconds,
        entity.CreatedAt,
        entity.UpdatedAt);

    public static MissionExecution ToDomain(this MissionExecutionEntity entity) => new(
        entity.Id,
        entity.MissionDefinitionId,
        entity.MissionDefinitionVersion,
        entity.Type,
        entity.VehicleId,
        entity.HomeDockId,
        entity.WaypointSnapshot.OrderBy(item => item.Sequence).Select(item => new MissionWaypoint(
            item.Sequence,
            item.Location.Y,
            item.Location.X,
            item.AltitudeMeters,
            item.AltitudeReference,
            item.SpeedMetersPerSecond,
            item.HoldSeconds, item.Id)).ToArray(),
        entity.Status,
        entity.CommandId,
        entity.CurrentWaypointSequence,
        entity.ProgressPercent,
        entity.CreatedAt,
        entity.UpdatedAt,
        entity.StartedAt,
        entity.CompletedAt,
        entity.FailureCode,
        entity.FailureMessage)
    {
        LivePlan = entity.LivePlanJson is null ? null : JsonSerializer.Deserialize<ExecutionRouteState>(entity.LivePlanJson)
    };

    public static VehicleCommand ToDomain(this VehicleCommandEntity entity) => new(
        entity.Id,
        entity.VehicleId,
        entity.Type,
        entity.IdempotencyKey,
        entity.Status,
        entity.MissionExecutionId,
        entity.Message,
        entity.CreatedAt,
        entity.UpdatedAt);

    public static TrafficAlert ToDomain(this TrafficAlertEntity entity) => new(
        entity.Id,
        entity.Code,
        entity.Title,
        entity.Description,
        entity.Type,
        entity.Severity,
        entity.Status,
        entity.Location.Y,
        entity.Location.X,
        entity.RoadSegment,
        entity.Direction,
        entity.Lane,
        entity.KilometerMarker,
        entity.SourceType,
        entity.SourceId,
        entity.DetectedAt,
        entity.CreatedAt,
        entity.UpdatedAt,
        entity.ResolvedAt);
}
