using System.Collections.Concurrent;
using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed class InMemoryMissionStartService : IMissionStartService
{
    private readonly IMissionService _missions;
    private readonly IMissionExecutionService _executions;
    private readonly IMissionPreflightService _preflight;
    private readonly IUaGateway _gateway;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _vehicleLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<StartMissionResult>>> _operations =
        new(StringComparer.OrdinalIgnoreCase);

    public InMemoryMissionStartService(
        IMissionService missions,
        IMissionExecutionService executions,
        IMissionPreflightService preflight,
        IUaGateway gateway)
    {
        _missions = missions;
        _executions = executions;
        _preflight = preflight;
        _gateway = gateway;
    }

    public async Task<StartMissionResult> StartAsync(
        string vehicleId,
        StartMissionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            throw new ArgumentException("IdempotencyKey is required to start a mission.");
        }

        var key = request.IdempotencyKey.Trim();
        var scopedKey = $"{vehicleId}:START_MISSION:{key}";
        var candidate = new Lazy<Task<StartMissionResult>>(
            () => ExecuteStartAsync(vehicleId, key, request),
            LazyThreadSafetyMode.ExecutionAndPublication);
        var operation = _operations.GetOrAdd(scopedKey, candidate);

        try
        {
            var result = await operation.Value.WaitAsync(cancellationToken);
            RequireRequestedRoute(request, result.Execution.MissionDefinitionId, result.Execution.MissionDefinitionVersion);
            return result;
        }
        catch
        {
            if (operation.IsValueCreated && operation.Value.IsCompleted && !operation.Value.IsCompletedSuccessfully)
            {
                _operations.TryRemove(scopedKey, out _);
            }

            throw;
        }
    }

    private async Task<StartMissionResult> ExecuteStartAsync(string vehicleId, string idempotencyKey, StartMissionRequest request)
    {
        var vehicleLock = _vehicleLocks.GetOrAdd(vehicleId, _ => new SemaphoreSlim(1, 1));
        await vehicleLock.WaitAsync();
        MissionExecution? execution = null;
        try
        {
            var existingCommand = _gateway.GetCommandByIdempotency(
                vehicleId,
                "START_MISSION",
                idempotencyKey);
            if (existingCommand?.MissionExecutionId is Guid existingExecutionId)
            {
                var existingExecution = _executions.GetExecution(existingExecutionId)
                    ?? throw new InvalidOperationException(
                        "The idempotent mission command references a missing execution.");
                RequireRequestedRoute(request, existingExecution.MissionDefinitionId, existingExecution.MissionDefinitionVersion);
                if (existingExecution.CommandId != existingCommand.Id)
                {
                    existingExecution = _executions.AttachCommand(existingExecution.Id, existingCommand.Id);
                }

                return new StartMissionResult(existingExecution, existingCommand, null);
            }

            var mission = _missions.GetActiveMission(vehicleId)
                ?? throw new ArgumentException($"Vehicle '{vehicleId}' has no active mission definition.");
            RequireRequestedRoute(request, mission.Id, mission.Version);

            var preflight = await _preflight.AssessAsync(mission, CancellationToken.None);
            if (preflight.Decision != PreflightDecision.Accepted)
            {
                throw new PreflightRejectedException(preflight);
            }
            var assigned = _missions.GetActiveMission(vehicleId);
            if (assigned?.Id != mission.Id || assigned.Version != mission.Version)
                throw new InvalidOperationException("The assigned route changed during preflight. Check the route again before starting.");

            execution = _executions.Create(mission);
            _executions.UpdateProgress(execution.Id, MissionExecutionStatus.Uploading);
            var command = await _gateway.StartMissionAsync(
                mission,
                execution.Id,
                idempotencyKey,
                CancellationToken.None);

            if (command.MissionExecutionId != execution.Id)
            {
                throw new InvalidOperationException(
                    "The idempotent mission command is linked to a different execution.");
            }

            execution = _executions.AttachCommand(execution.Id, command.Id);
            return new StartMissionResult(execution, command, preflight);
        }
        catch (Exception exception) when (execution is not null)
        {
            _executions.Fail(execution.Id, "START_FAILED", exception.Message);
            throw;
        }
        finally
        {
            vehicleLock.Release();
        }
    }

    private static void RequireRequestedRoute(StartMissionRequest request, Guid id, int version)
    {
        if ((request.MissionDefinitionId is { } expectedId && expectedId != id) ||
            (request.MissionDefinitionVersion is { } expectedVersion && expectedVersion != version))
            throw new InvalidOperationException("The assigned route no longer matches the selected route/version. Reload and check the route before starting.");
    }
}
