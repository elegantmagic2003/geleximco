using System.Text.Json;
using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed partial class SimulatedUaGateway
{
    public ExecutionRouteState? GetExecutionPlan(Guid executionId) =>
        _missionRuns.Values.FirstOrDefault(context => context.ExecutionId == executionId)?.Plan
        ?? _missionExecutions.GetExecution(executionId)?.LivePlan;

    public async Task<MissionExecution> AmendExecutionAsync(Guid executionId, AmendExecutionRequest request,
        CancellationToken cancellationToken)
    {
        if (_executionPreflight is null) throw new InvalidOperationException("Live route preflight is not configured.");
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
            throw new ArgumentException("A valid idempotency key is required.");
        ExecutionRoutePreflight.ValidateWaypoints(request.Waypoints);
        var execution = _missionExecutions.GetExecution(executionId)
            ?? throw new KeyNotFoundException("Mission execution was not found.");
        var waypoints = request.Waypoints.Select((p, i) => p with { Sequence = i + 1 }).ToArray();
        var context = _missionRuns.GetValueOrDefault(execution.VehicleId);
        if (context?.ExecutionId != executionId) context = null;
        var previousPlan = context?.Plan ?? execution.LivePlan;
        var replay = previousPlan?.Changes.FirstOrDefault(c => c.IdempotencyKey == request.IdempotencyKey);
        if (replay is not null)
        {
            if (JsonSerializer.Serialize(replay.Waypoints) != JsonSerializer.Serialize(waypoints))
                throw new ArgumentException("Idempotency key was already used for a different route.");
            return execution with { LivePlan = previousPlan };
        }
        if (context is null || context.ExecutionId != executionId)
            throw new InvalidOperationException("Execution is not running in the simulator.");
        var previousCommand = _commandStore.GetByIdempotency(execution.VehicleId, "AMEND_MISSION", request.IdempotencyKey);
        if (previousCommand is not null && (previousCommand.MissionExecutionId != executionId || previousCommand.Status == CommandStatus.Failed))
            throw new ArgumentException("This amendment key was already used. Review the route and use a new key.");
        bool wasPaused;
        int controlVersion;
        ExecutionRouteState candidate;
        lock (context.Sync)
        {
            execution = _missionExecutions.GetExecution(executionId)!;
            if (execution.Status is not (MissionExecutionStatus.Executing or MissionExecutionStatus.Paused) ||
                context.ResumeFlightState == VehicleFlightState.Returning || context.Plan.Phase == "Returning" || context.IsEditing ||
                _returnHomePlanning.ContainsKey(execution.VehicleId) || context.Cancellation.IsCancellationRequested)
                throw new InvalidOperationException("This execution phase does not allow route changes.");
            if (context.Plan.Revision != request.ExpectedRevision)
                throw new InvalidOperationException("Execution revision changed. Reload the current route before applying.");
            var completed = context.Plan.Waypoints.Where(p => context.Plan.CompletedWaypointIds.Contains(p.Id)).ToArray();
            if (!waypoints.Take(completed.Length).SequenceEqual(completed))
                throw new ArgumentException("Completed waypoints cannot be removed, moved, reordered or edited.");
            wasPaused = context.IsPaused;
            context.Pause();
            controlVersion = ++context.ControlVersion;
            var pending = waypoints.Where(p => !context.Plan.CompletedWaypointIds.Contains(p.Id)).ToArray();
            var oldCurrent = context.Plan.Waypoints.FirstOrDefault(p => p.Id == context.Plan.CurrentWaypointId);
            var current = pending.FirstOrDefault();
            var sameObservation = oldCurrent is not null && current is not null && oldCurrent.Id == current.Id &&
                oldCurrent.Latitude == current.Latitude && oldCurrent.Longitude == current.Longitude &&
                oldCurrent.AltitudeMeters == current.AltitudeMeters && oldCurrent.AltitudeReference == current.AltitudeReference;
            candidate = context.Plan with { Revision = context.Plan.Revision + 1, Waypoints = waypoints,
                CurrentWaypointId = current?.Id, ObservedSeconds = sameObservation ? context.Plan.ObservedSeconds : 0,
                Phase = pending.Length == 0 ? "AwaitingInstructions" : sameObservation ? context.Plan.Phase : "Navigating" };
            UpdateVehicle(execution.VehicleId, t => t with { FlightState = VehicleFlightState.Holding,
                GroundSpeedMetersPerSecond = 0, VerticalSpeedMetersPerSecond = 0 });
            _missionExecutions.UpdateProgress(executionId, MissionExecutionStatus.Paused);
            context.IsEditing = true;
        }
        var now = DateTimeOffset.UtcNow;
        var command = new VehicleCommand(Guid.NewGuid(), execution.VehicleId, "AMEND_MISSION", request.IdempotencyKey,
            CommandStatus.Accepted, executionId, "Validating remaining route, observation time and return battery reserve.", now, now);
        using var scope = CommandLogScope(command);
        try
        {
            command = _commandStore.Create(command);
            if (command.Status == CommandStatus.Failed)
                throw new InvalidOperationException("This amendment already failed. Review it and use a new request key.");
            await PublishCommandAsync(command, cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.Cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await _executionPreflight.CheckAsync(GetTelemetry(execution.VehicleId)!, GetDock(execution.HomeDockId)!, candidate, timeout.Token);
            lock (context.Sync)
            {
                if (context.ControlVersion != controlVersion || context.Cancellation.IsCancellationRequested ||
                    context.Plan.Revision != request.ExpectedRevision || _returnHomePlanning.ContainsKey(execution.VehicleId))
                    throw new InvalidOperationException("A newer control command superseded this amendment. The route was not applied.");
                candidate = candidate with { Changes = [.. context.Plan.Changes,
                    new(candidate.Revision, request.IdempotencyKey, DateTimeOffset.UtcNow, waypoints)] };
                // Persistence is the simulator's acknowledgement boundary. On failure it keeps the old plan and stays paused.
                _missionExecutions.SaveLivePlan(executionId, request.ExpectedRevision, candidate,
                    wasPaused || candidate.Phase == "AwaitingInstructions" ? MissionExecutionStatus.Paused : MissionExecutionStatus.Executing);
                context.Plan = candidate;
                UpdateVehicle(execution.VehicleId, t => t with {
                    CurrentWaypointSequence = candidate.Waypoints.FirstOrDefault(p => p.Id == candidate.CurrentWaypointId)?.Sequence });
                context.IsEditing = false;
                if (!wasPaused && candidate.Phase != "AwaitingInstructions")
                {
                    context.Resume();
                }
            }
            command = UpdateCommand(command, CommandStatus.Completed, $"Execution route revision {candidate.Revision} applied.");
            await PublishCommandAsync(command, CancellationToken.None);
            return _missionExecutions.GetExecution(executionId)! with { LivePlan = context.Plan };
        }
        catch (Exception exception)
        {
            command = UpdateCommand(command, CommandStatus.Failed,
                exception is OperationCanceledException ? "Route checks were cancelled or timed out. The new route was not applied." : exception.Message);
            await PublishCommandAsync(command, CancellationToken.None, exception);
            if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                throw new InvalidOperationException(command.Message);
            throw;
        }
        finally { lock (context.Sync) context.IsEditing = false; }
    }

    private async Task ExecuteEditableRouteAsync(string vehicleId, MissionRunContext context, CancellationToken cancellationToken)
    {
        context.SetPhase(VehicleFlightState.Mission, MissionExecutionStatus.Executing);
        while (true)
        {
            await context.WaitWhilePausedAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MissionWaypoint waypoint;
            int revision;
            lock (context.Sync)
            {
                if (context.IsPaused) continue;
                var next = context.Plan.Waypoints.FirstOrDefault(p => !context.Plan.CompletedWaypointIds.Contains(p.Id));
                if (next is null)
                {
                    if (context.Plan.Phase == "AwaitingInstructions")
                    {
                        context.Pause();
                        _missionExecutions.UpdateProgress(context.ExecutionId, MissionExecutionStatus.Paused);
                        UpdateVehicle(vehicleId, t => t with { FlightState = VehicleFlightState.Holding, GroundSpeedMetersPerSecond = 0 });
                        continue;
                    }
                    context.Plan = context.Plan with { CurrentWaypointId = null, Phase = "Returning" };
                    _missionExecutions.SaveLivePlan(context.ExecutionId, context.Plan.Revision, context.Plan);
                    return;
                }
                waypoint = next;
                if (context.Plan.CurrentWaypointId != waypoint.Id)
                    context.Plan = context.Plan with { CurrentWaypointId = waypoint.Id, Phase = "Navigating", ObservedSeconds = 0 };
                revision = context.TargetRevision = context.Plan.Revision;
                _missionExecutions.UpdateProgress(context.ExecutionId, MissionExecutionStatus.Executing, waypoint.Sequence);
                UpdateVehicle(vehicleId, t => t with { CurrentWaypointSequence = waypoint.Sequence });
            }
            if (context.Plan.Phase != "Observing")
            {
                var targetAltitude = await ResolveTelemetryAltitudeAsync(vehicleId, waypoint.Latitude, waypoint.Longitude,
                    waypoint.AltitudeMeters, waypoint.AltitudeReference, cancellationToken);
                await FlyToAsync(vehicleId, waypoint.Latitude, waypoint.Longitude, targetAltitude,
                    waypoint.SpeedMetersPerSecond, cancellationToken, context);
                await context.WaitWhilePausedAsync(cancellationToken);
                lock (context.Sync)
                {
                    if (context.IsPaused || context.Plan.Revision != revision) continue;
                    context.Plan = context.Plan with { Phase = "Observing" };
                    UpdateVehicle(vehicleId, t => t with { FlightState = VehicleFlightState.Holding,
                        GroundSpeedMetersPerSecond = 0, VerticalSpeedMetersPerSecond = 0 });
                }
            }
            while (context.Plan.Revision == revision && context.Plan.ObservedSeconds < waypoint.HoldSeconds)
            {
                await context.WaitWhilePausedAsync(cancellationToken);
                var seconds = Math.Min(0.1 * Math.Max(_options.TimeScale, 1), waypoint.HoldSeconds - context.Plan.ObservedSeconds);
                if (seconds <= 0) break;
                await Task.Delay(TimeSpan.FromSeconds(seconds / Math.Max(_options.TimeScale, 1)), cancellationToken);
                lock (context.Sync)
                {
                    if (context.Plan.Revision != revision) break;
                    context.TryMove(() => context.Plan = context.Plan with { ObservedSeconds = context.Plan.ObservedSeconds + seconds });
                }
            }
            await context.WaitWhilePausedAsync(cancellationToken);
            lock (context.Sync)
            {
                if (context.IsPaused || context.Plan.Revision != revision) continue;
                context.Plan = context.Plan with { CompletedWaypointIds = [.. context.Plan.CompletedWaypointIds, waypoint.Id],
                    CurrentWaypointId = null, Phase = "Navigating", ObservedSeconds = 0 };
                _missionExecutions.SaveLivePlan(context.ExecutionId, revision, context.Plan);
                var progress = context.Plan.CompletedWaypointIds.Count * 80d / Math.Max(1, context.Plan.Waypoints.Count);
                _missionExecutions.UpdateProgress(context.ExecutionId, MissionExecutionStatus.Executing, waypoint.Sequence, progress);
                UpdateVehicle(vehicleId, t => t with { MissionProgressPercent = progress });
            }
        }
    }
}
