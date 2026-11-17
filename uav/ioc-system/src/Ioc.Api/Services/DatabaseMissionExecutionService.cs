using Ioc.Api.Domain;
using System.Text.Json;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class DatabaseMissionExecutionService(
    IDbContextFactory<IocDbContext> contextFactory) : IMissionExecutionService
{
    private static readonly HashSet<MissionExecutionStatus> TerminalStatuses =
    [
        MissionExecutionStatus.Completed,
        MissionExecutionStatus.Cancelled,
        MissionExecutionStatus.Failed,
        MissionExecutionStatus.Aborted
    ];

    public IReadOnlyCollection<MissionExecution> GetExecutions(string? vehicleId = null)
    {
        using var db = contextFactory.CreateDbContext();
        var query = db.MissionExecutions.AsNoTracking()
            .Include(item => item.WaypointSnapshot).AsQueryable();
        if (vehicleId is not null) query = query.Where(item => item.VehicleId == vehicleId);
        return query.OrderByDescending(item => item.CreatedAt)
            .AsEnumerable().Select(item => item.ToDomain()).ToArray();
    }

    public MissionExecution? GetExecution(Guid executionId)
    {
        using var db = contextFactory.CreateDbContext();
        return db.MissionExecutions.AsNoTracking()
            .Include(item => item.WaypointSnapshot)
            .SingleOrDefault(item => item.Id == executionId)
            ?.ToDomain();
    }

    public MissionExecution? GetActiveExecution(string vehicleId)
    {
        using var db = contextFactory.CreateDbContext();
        return db.MissionExecutions.AsNoTracking()
            .Include(item => item.WaypointSnapshot)
            .Where(item => item.VehicleId == vehicleId && !TerminalStatuses.Contains(item.Status))
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefault()
            ?.ToDomain();
    }

    public MissionExecution Create(MissionDefinition definition)
    {
        var now = DateTimeOffset.UtcNow;
        var entity = new MissionExecutionEntity
        {
            Id = Guid.NewGuid(),
            MissionDefinitionId = definition.Id,
            MissionDefinitionVersion = definition.Version,
            Type = definition.Type,
            VehicleId = definition.VehicleId,
            HomeDockId = definition.HomeDockId,
            Status = MissionExecutionStatus.Created,
            ProgressPercent = 0,
            CreatedAt = now,
            UpdatedAt = now,
            WaypointSnapshot = definition.Waypoints.Select(item => new MissionExecutionWaypointEntity
            {
                Id = Guid.NewGuid(),
                Sequence = item.Sequence,
                Location = PersistenceMapper.Point(item.Latitude, item.Longitude),
                AltitudeMeters = item.AltitudeMeters,
                AltitudeReference = item.AltitudeReference,
                SpeedMetersPerSecond = item.SpeedMetersPerSecond,
                HoldSeconds = item.HoldSeconds
            }).ToList()
        };

        using var db = contextFactory.CreateDbContext();
        db.MissionExecutions.Add(entity);
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException exception)
        {
            throw new InvalidOperationException(
                $"Vehicle '{definition.VehicleId}' already has an active mission execution.", exception);
        }
        return entity.ToDomain();
    }

    public MissionExecution AttachCommand(Guid executionId, Guid commandId) =>
        Update(executionId, entity =>
        {
            entity.CommandId = commandId;
            if (entity.Status is MissionExecutionStatus.Created or MissionExecutionStatus.Uploading)
                entity.Status = MissionExecutionStatus.Ready;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
        });

    public MissionExecution UpdateProgress(
        Guid executionId,
        MissionExecutionStatus status,
        int? currentWaypointSequence = null,
        double? progressPercent = null) =>
        Update(executionId, entity =>
        {
            if (TerminalStatuses.Contains(entity.Status)) return;
            if (entity.Status == MissionExecutionStatus.Aborting &&
                status is not MissionExecutionStatus.Aborted and not MissionExecutionStatus.Failed) return;

            var now = DateTimeOffset.UtcNow;
            var isStarted = status is MissionExecutionStatus.Starting or
                MissionExecutionStatus.Executing or MissionExecutionStatus.Paused or
                MissionExecutionStatus.Returning or
                MissionExecutionStatus.Landing;
            entity.Status = status;
            if (currentWaypointSequence.HasValue) entity.CurrentWaypointSequence = currentWaypointSequence;
            if (progressPercent.HasValue) entity.ProgressPercent = Math.Clamp(progressPercent.Value, 0, 100);
            if (entity.StartedAt is null && isStarted) entity.StartedAt = now;
            if (TerminalStatuses.Contains(status)) entity.CompletedAt = now;
            entity.UpdatedAt = now;
        });

    public MissionExecution Fail(Guid executionId, string failureCode, string failureMessage) =>
        Update(executionId, entity =>
        {
            if (TerminalStatuses.Contains(entity.Status)) return;
            var now = DateTimeOffset.UtcNow;
            entity.Status = MissionExecutionStatus.Failed;
            entity.FailureCode = failureCode;
            entity.FailureMessage = failureMessage;
            entity.CompletedAt = now;
            entity.UpdatedAt = now;
        });

    public MissionExecution SaveLivePlan(Guid executionId, int expectedRevision, ExecutionRouteState plan, MissionExecutionStatus? status = null) =>
        Update(executionId, entity =>
        {
            var previous = entity.LivePlanJson is null ? null : JsonSerializer.Deserialize<ExecutionRouteState>(entity.LivePlanJson);
            if ((previous?.Revision ?? 1) != expectedRevision || TerminalStatuses.Contains(entity.Status))
                throw new InvalidOperationException("Execution plan changed or ended. Reload before editing.");
            entity.LivePlanJson = JsonSerializer.Serialize(plan);
            entity.Status = status ?? entity.Status;
            entity.CurrentWaypointSequence = plan.Waypoints.FirstOrDefault(p => p.Id == plan.CurrentWaypointId)?.Sequence;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
        });

    private MissionExecution Update(Guid executionId, Action<MissionExecutionEntity> change)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var db = contextFactory.CreateDbContext();
            var entity = db.MissionExecutions.Include(item => item.WaypointSnapshot)
                .SingleOrDefault(item => item.Id == executionId)
                ?? throw new KeyNotFoundException($"Mission execution '{executionId}' was not found.");
            change(entity);
            try
            {
                db.SaveChanges();
                return entity.ToDomain();
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                // Reload through a new context and reapply the state transition.
            }
        }

        throw new InvalidOperationException("Mission execution was updated concurrently. Please retry.");
    }
}
