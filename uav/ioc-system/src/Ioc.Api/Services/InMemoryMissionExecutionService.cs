using System.Collections.Concurrent;
using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed class InMemoryMissionExecutionService : IMissionExecutionService
{
    private static readonly HashSet<MissionExecutionStatus> TerminalStatuses =
    [
        MissionExecutionStatus.Completed,
        MissionExecutionStatus.Cancelled,
        MissionExecutionStatus.Failed,
        MissionExecutionStatus.Aborted
    ];

    private readonly ConcurrentDictionary<Guid, MissionExecution> _executions = new();
    private readonly object _createSync = new();

    public IReadOnlyCollection<MissionExecution> GetExecutions(string? vehicleId = null) =>
        _executions.Values
            .Where(execution => vehicleId is null ||
                execution.VehicleId.Equals(vehicleId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(execution => execution.CreatedAt)
            .ToArray();

    public MissionExecution? GetExecution(Guid executionId) =>
        _executions.GetValueOrDefault(executionId);

    public MissionExecution? GetActiveExecution(string vehicleId) =>
        _executions.Values
            .Where(execution => execution.VehicleId.Equals(vehicleId, StringComparison.OrdinalIgnoreCase))
            .Where(execution => !TerminalStatuses.Contains(execution.Status))
            .OrderByDescending(execution => execution.CreatedAt)
            .FirstOrDefault();

    public MissionExecution Create(MissionDefinition definition)
    {
        lock (_createSync)
        {
            if (GetActiveExecution(definition.VehicleId) is not null)
            {
                throw new InvalidOperationException(
                    $"Vehicle '{definition.VehicleId}' already has an active mission execution.");
            }

            var now = DateTimeOffset.UtcNow;
            var execution = new MissionExecution(
                Guid.NewGuid(),
                definition.Id,
                definition.Version,
                definition.Type,
                definition.VehicleId,
                definition.HomeDockId,
                definition.Waypoints.Select(waypoint => waypoint with { Id = Guid.NewGuid() }).ToArray(),
                MissionExecutionStatus.Created,
                null,
                null,
                0,
                now,
                now,
                null,
                null,
                null,
                null);
            _executions[execution.Id] = execution;
            return execution;
        }
    }

    public MissionExecution AttachCommand(Guid executionId, Guid commandId) =>
        Update(executionId, current => current with
        {
            CommandId = commandId,
            Status = current.Status is MissionExecutionStatus.Created or MissionExecutionStatus.Uploading
                ? MissionExecutionStatus.Ready
                : current.Status,
            UpdatedAt = DateTimeOffset.UtcNow
        });

    public MissionExecution UpdateProgress(
        Guid executionId,
        MissionExecutionStatus status,
        int? currentWaypointSequence = null,
        double? progressPercent = null) =>
        Update(executionId, current =>
        {
            if (TerminalStatuses.Contains(current.Status))
            {
                return current;
            }

            if (current.Status == MissionExecutionStatus.Aborting &&
                status is not MissionExecutionStatus.Aborted and not MissionExecutionStatus.Failed)
            {
                return current;
            }

            var now = DateTimeOffset.UtcNow;
            var isStarted = status is MissionExecutionStatus.Starting or
                MissionExecutionStatus.Executing or
                MissionExecutionStatus.Paused or
                MissionExecutionStatus.Returning or
                MissionExecutionStatus.Landing;
            var isCompleted = TerminalStatuses.Contains(status);
            return current with
            {
                Status = status,
                CurrentWaypointSequence = currentWaypointSequence ?? current.CurrentWaypointSequence,
                ProgressPercent = Math.Clamp(progressPercent ?? current.ProgressPercent, 0, 100),
                StartedAt = current.StartedAt ?? (isStarted ? now : null),
                CompletedAt = isCompleted ? now : current.CompletedAt,
                UpdatedAt = now
            };
        });

    public MissionExecution Fail(Guid executionId, string failureCode, string failureMessage) =>
        Update(executionId, current => current with
        {
            Status = MissionExecutionStatus.Failed,
            FailureCode = failureCode,
            FailureMessage = failureMessage,
            CompletedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });

    public MissionExecution SaveLivePlan(Guid executionId, int expectedRevision, ExecutionRouteState plan, MissionExecutionStatus? status = null) =>
        Update(executionId, current =>
        {
            if ((current.LivePlan?.Revision ?? 1) != expectedRevision || TerminalStatuses.Contains(current.Status))
                throw new InvalidOperationException("Execution plan changed or ended. Reload before editing.");
            return current with { LivePlan = plan, Status = status ?? current.Status,
                CurrentWaypointSequence = plan.Waypoints.FirstOrDefault(p => p.Id == plan.CurrentWaypointId)?.Sequence,
                UpdatedAt = DateTimeOffset.UtcNow };
        });

    private MissionExecution Update(
        Guid executionId,
        Func<MissionExecution, MissionExecution> update)
    {
        while (true)
        {
            if (!_executions.TryGetValue(executionId, out var current))
            {
                throw new KeyNotFoundException($"Mission execution '{executionId}' was not found.");
            }

            var updated = update(current);
            if (_executions.TryUpdate(executionId, updated, current))
            {
                return updated;
            }
        }
    }
}
