using System.Collections.Concurrent;
using Ioc.Api.Domain;
using Ioc.Api.Hubs;
using Ioc.Api.Security;
using Ioc.Api.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed partial class SimulatedUaGateway : BackgroundService, IUaGateway
{
    private class FlightOperationContext(Guid? executionId)
    {
        private readonly object _pauseSync = new();
        private TaskCompletionSource _resumeSignal = CompletedSignal();

        public Guid? ExecutionId { get; } = executionId;
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsPaused { get; private set; }
        public volatile bool ReplanReturnHome;
        public VehicleFlightState ResumeFlightState { get; private set; } = VehicleFlightState.Mission;
        public MissionExecutionStatus ResumeExecutionStatus { get; private set; } = MissionExecutionStatus.Executing;

        public void SetPhase(VehicleFlightState flightState, MissionExecutionStatus executionStatus)
        {
            lock (_pauseSync)
            {
                if (IsPaused) return;
                ResumeFlightState = flightState;
                ResumeExecutionStatus = executionStatus;
            }
        }

        public bool Pause()
        {
            lock (_pauseSync)
            {
                if (IsPaused || Completion.Task.IsCompleted) return false;
                IsPaused = true;
                _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return true;
            }
        }

        public bool Resume()
        {
            TaskCompletionSource signal;
            lock (_pauseSync)
            {
                if (!IsPaused || Completion.Task.IsCompleted) return false;
                IsPaused = false;
                signal = _resumeSignal;
            }

            signal.TrySetResult();
            return true;
        }

        public async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
        {
            Task signal;
            lock (_pauseSync) signal = _resumeSignal.Task;
            await signal.WaitAsync(cancellationToken);
        }

        public bool TryMove(Action update)
        {
            lock (_pauseSync)
            {
                if (IsPaused || ReplanReturnHome) return false;
                update();
                return true;
            }
        }

        private static TaskCompletionSource CompletedSignal()
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal.SetResult();
            return signal;
        }
    }

    private sealed class MissionRunContext(Guid executionId) : FlightOperationContext(executionId)
    {
        public readonly object Sync = new();
        public ExecutionRouteState Plan = null!;
        public volatile bool IsEditing;
        public int ControlVersion;
        public int TargetRevision;
        public new Guid ExecutionId { get; } = executionId;
        public string AbortReason { get; set; } = "Mission execution was interrupted by an operator command.";
    }

    private readonly IHubContext<TelemetryHub> _hub;
    private readonly IMissionExecutionService _missionExecutions;
    private readonly IVehicleCommandStore _commandStore;
    private readonly ISimulatorStateStore _stateStore;
    private readonly ITerrainElevationProvider _terrain;
    private readonly SimulatorOptions _options;
    private readonly PreflightOptions _preflightOptions;
    private readonly IReturnHomeRoutePlanner _returnHomePlanner;
    private readonly IExecutionRoutePreflight? _executionPreflight;
    private readonly IEmergencyLandingPlanner? _landingPlanner;
    private readonly ILogger<SimulatedUaGateway> _logger;
    private readonly ConcurrentDictionary<string, byte> _returnHomePlanning = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VehicleTelemetry> _vehicleTelemetry =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DockTelemetry> _dockTelemetry =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _commandLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _interruptibleCommands =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MissionRunContext> _missionRuns =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FlightOperationContext> _flightOperations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _interruptLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _resetLock = new(1, 1);

    private readonly IReadOnlyDictionary<string, (double Latitude, double Longitude)> _dockPositions;
    private readonly IReadOnlyDictionary<string, SimulatorVehicleRegistration> _vehicles;
    private readonly IReadOnlyDictionary<string, SimulatorDockRegistration> _docks;

    public SimulatedUaGateway(
        IHubContext<TelemetryHub> hub,
        IMissionExecutionService missionExecutions,
        IVehicleCommandStore commandStore,
        ISimulatorStateStore stateStore,
        ITerrainElevationProvider terrain,
        IOptions<SimulatorOptions> options,
        IOptions<PreflightOptions> preflightOptions,
        IReturnHomeRoutePlanner returnHomePlanner,
        IExecutionRoutePreflight? executionPreflight = null,
        IEmergencyLandingPlanner? landingPlanner = null,
        ILogger<SimulatedUaGateway>? logger = null)
    {
        _hub = hub;
        _missionExecutions = missionExecutions;
        _commandStore = commandStore;
        _stateStore = stateStore;
        _terrain = terrain;
        _options = options.Value;
        _preflightOptions = preflightOptions.Value;
        _returnHomePlanner = returnHomePlanner;
        _executionPreflight = executionPreflight;
        _landingPlanner = landingPlanner;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<SimulatedUaGateway>.Instance;
        _vehicles = stateStore.GetVehicles().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _docks = stateStore.GetDocks().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _dockPositions = _docks.Values.ToDictionary(
            item => item.Id,
            item => (item.Latitude, item.Longitude),
            StringComparer.OrdinalIgnoreCase);

        foreach (var telemetry in stateStore.GetVehicleTelemetry())
        {
            if (telemetry.AltitudeReference != AltitudeReference.Wgs84Ellipsoid || !double.IsFinite(telemetry.AltitudeMeters))
                throw new InvalidOperationException("Stored telemetry needs offline altitude normalization before startup.");
            _vehicleTelemetry[telemetry.VehicleId] = telemetry with
            {
                EllipsoidHeightMeters = telemetry.AltitudeMeters,
                TerrainClearanceMeters = telemetry.TerrainElevationMeters is double ground ? telemetry.AltitudeMeters - ground : null,
                VerticalSpeedMetersPerSecond = telemetry.VerticalSpeedMetersPerSecond ?? 0,
                PitchDegrees = telemetry.PitchDegrees ?? 0,
                RollDegrees = telemetry.RollDegrees ?? 0,
                HorizontalAccuracyMeters = telemetry.HorizontalAccuracyMeters ??
                    (telemetry.RtkStatus == "FIXED" ? 0.05 : 2.5),
                VerticalAccuracyMeters = telemetry.VerticalAccuracyMeters ??
                    (telemetry.RtkStatus == "FIXED" ? 0.08 : 4),
                RemainingFlightTimeSeconds = telemetry.RemainingFlightTimeSeconds ??
                    (_vehicles.TryGetValue(telemetry.VehicleId, out var vehicle) && vehicle.Online
                        ? Math.Max(0, (int)(telemetry.BatteryPercent * 12))
                        : null)
            };
        }

        foreach (var telemetry in stateStore.GetDockTelemetry())
        {
            _dockTelemetry[telemetry.DockId] = telemetry;
        }

        var missingVehicles = _vehicles.Keys.Where(id => !_vehicleTelemetry.ContainsKey(id)).ToArray();
        var missingDocks = _docks.Keys.Where(id => !_dockTelemetry.ContainsKey(id)).ToArray();
        if (missingVehicles.Length > 0 || missingDocks.Length > 0)
        {
            throw new InvalidOperationException(
                $"Simulator snapshots are incomplete. Missing vehicles: [{string.Join(", ", missingVehicles)}]; " +
                $"missing docks: [{string.Join(", ", missingDocks)}].");
        }
    }

    public IReadOnlyCollection<VehicleSummary> GetVehicles() =>
        _vehicles.Keys
            .Select(GetVehicle)
            .Where(vehicle => vehicle is not null)
            .Cast<VehicleSummary>()
            .OrderBy(vehicle => vehicle.Id)
            .ToArray();

    public VehicleSummary? GetVehicle(string vehicleId)
    {
        if (!_vehicles.TryGetValue(vehicleId, out var metadata) ||
            !_vehicleTelemetry.TryGetValue(vehicleId, out var telemetry))
        {
            return null;
        }

        return new VehicleSummary(
            vehicleId,
            metadata.DisplayName,
            metadata.Model,
            metadata.SerialNumber,
            metadata.FirmwareVersion,
            metadata.Online,
            GetVehicleHealth(metadata.Online, telemetry),
            GetVehicleAvailability(metadata.Online, telemetry),
            telemetry.FlightState,
            telemetry.BatteryPercent,
            telemetry.LinkQualityPercent,
            telemetry.Timestamp,
            telemetry.HomeDockId);
    }

    public VehicleTelemetry? GetTelemetry(string vehicleId) =>
        _vehicleTelemetry.GetValueOrDefault(vehicleId);

    public IReadOnlyCollection<DockSummary> GetDocks() =>
        _docks.Keys
            .Select(GetDock)
            .Where(dock => dock is not null)
            .Cast<DockSummary>()
            .OrderBy(dock => dock.Id)
            .ToArray();

    public DockSummary? GetDock(string dockId)
    {
        if (!_docks.TryGetValue(dockId, out var metadata) ||
            !_dockTelemetry.TryGetValue(dockId, out var telemetry) ||
            !_dockPositions.TryGetValue(dockId, out var position))
        {
            return null;
        }

        return new DockSummary(
            dockId,
            metadata.DisplayName,
            metadata.Model,
            metadata.SerialNumber,
            metadata.FirmwareVersion,
            metadata.Online,
            GetDockHealth(metadata.Online, telemetry),
            telemetry.State,
            telemetry.Timestamp,
            position.Latitude,
            position.Longitude,
            metadata.EllipsoidHeightMeters,
            GetPairedVehicleId(dockId),
            telemetry.OccupiedVehicleId);
    }

    public DockTelemetry? GetDockTelemetry(string dockId) =>
        _dockTelemetry.GetValueOrDefault(dockId);

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _resetLock.WaitAsync(cancellationToken);
        try
        {
            var operations = _flightOperations.Values.Distinct().ToArray();
            foreach (var mission in _missionRuns.Values)
                mission.AbortReason = "Mission execution was aborted by a simulator reset.";
            foreach (var operation in operations)
            {
                operation.Cancellation.Cancel();
                operation.Resume();
            }
            await Task.WhenAll(operations.Select(operation => operation.Completion.Task))
                .WaitAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow;
            foreach (var telemetry in SimulatorSeedData.Vehicles(now))
            {
                var homeHeight = _docks.TryGetValue(telemetry.HomeDockId, out var dock)
                    ? dock.EllipsoidHeightMeters
                    : 0;
                var reset = telemetry with
                {
                    AltitudeMeters = homeHeight,
                    AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
                    EllipsoidHeightMeters = homeHeight,
                    TerrainElevationMeters = homeHeight,
                    TerrainClearanceMeters = 0
                };
                _vehicleTelemetry[reset.VehicleId] = reset;
                _stateStore.SaveVehicleTelemetry(reset);
                await _hub.Clients.Group(Permissions.DevicesRead).SendAsync("telemetryUpdated", reset, cancellationToken);
            }

            foreach (var telemetry in SimulatorSeedData.Docks(now))
            {
                _dockTelemetry[telemetry.DockId] = telemetry;
                _stateStore.SaveDockTelemetry(telemetry);
                await _hub.Clients.Group(Permissions.DevicesRead).SendAsync("dockTelemetryUpdated", telemetry, cancellationToken);
            }
        }
        finally
        {
            _resetLock.Release();
        }
    }

    public IReadOnlyCollection<AvailableCommand> GetAvailableCommands(string vehicleId)
    {
        var vehicle = GetVehicle(vehicleId)
            ?? throw new KeyNotFoundException($"Vehicle '{vehicleId}' was not found.");

        if (!vehicle.Online)
        {
            return [];
        }

        if (_returnHomePlanning.ContainsKey(vehicleId)) return [new("LAND", "Hạ cánh khẩn cấp", true)];
        if (_missionRuns.TryGetValue(vehicleId, out var editing) && editing.IsEditing)
            return [new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)];

        _flightOperations.TryGetValue(vehicleId, out var operation);
        return vehicle.FlightState switch
        {
            VehicleFlightState.Docked =>
                [new("TAKEOFF", "Cất cánh", true)],
            VehicleFlightState.Standby =>
                [new("TAKEOFF", "Cất cánh", true)],
            VehicleFlightState.Charging =>
                [new("TAKEOFF", "Cất cánh", true)],
            VehicleFlightState.Armed =>
                [new("TAKEOFF", "Cất cánh", true), new("LAND", "Hạ cánh", true)],
            VehicleFlightState.TakingOff =>
                [new("LAND", "Hạ cánh", true)],
            VehicleFlightState.Mission =>
                operation is null
                    ? [new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)]
                    : [new("HOLD", "Giữ vị trí", false), new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)],
            VehicleFlightState.Holding =>
                operation?.IsPaused == true
                    ? operation.ExecutionId is null
                        ? [new("RESUME", "Tiếp tục RTH", false), new("LAND", "Hạ cánh khẩn cấp", true)]
                        : [new("RESUME", "Tiếp tục", false), new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)]
                    : operation is MissionRunContext
                        ? [new("HOLD", "Tạm dừng quan sát", false), new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)]
                        : [new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)],
            VehicleFlightState.Returning =>
                operation is null
                    ? [new("LAND", "Hạ cánh", true)]
                    : [new("HOLD", "Giữ vị trí", false), new("LAND", "Hạ cánh", true)],
            _ => []
        };
    }

    public IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null) =>
        _commandStore.GetCommands(vehicleId);

    public VehicleCommand? GetCommandByIdempotency(
        string vehicleId,
        string type,
        string idempotencyKey) =>
        _commandStore.GetByIdempotency(vehicleId, type.Trim().ToUpperInvariant(), idempotencyKey.Trim());

    public Task<UaPreflightResult> CheckPreflightAsync(
        MissionDefinition mission,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new UaPreflightResult(
            PreflightDecision.Accepted,
            DateTimeOffset.UtcNow,
            "UA simulator accepted the preflight request."));
    }

    public async Task<VehicleCommand> SendCommandAsync(
        string vehicleId,
        string commandType,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var normalizedType = commandType.Trim().ToUpperInvariant();
        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : idempotencyKey.Trim();
        var existingBeforeLock = _commandStore.GetByIdempotency(vehicleId, normalizedType, key);
        if (existingBeforeLock is not null)
        {
            return existingBeforeLock;
        }

        if (normalizedType is "HOLD" or "RESUME")
        {
            return await SendInterruptCommandAsync(
                vehicleId, normalizedType, key, cancellationToken);
        }

        var commandLock = _commandLocks.GetOrAdd(vehicleId, _ => new SemaphoreSlim(1, 1));
        if (normalizedType == "LAND")
        {
            if (!GetAvailableCommands(vehicleId).Any(command => command.Type == "LAND"))
                throw new ArgumentException("LAND is not available in the current vehicle state.");
            // Cancel the TAKEOFF/RTH owner before waiting for its lock, including a request
            // that acquired the lock but has not registered its cancellation source yet.
            while (!await commandLock.WaitAsync(TimeSpan.FromMilliseconds(25), cancellationToken))
                if (_interruptibleCommands.TryGetValue(vehicleId, out var returning))
                    lock (returning)
                        if (_interruptibleCommands.TryGetValue(vehicleId, out var current) && ReferenceEquals(current, returning))
                            returning.Cancel();
        }
        else await commandLock.WaitAsync(cancellationToken);
        var lockTransferredToExecution = false;
        try
        {
            var existingCommand = _commandStore.GetByIdempotency(vehicleId, normalizedType, key);
            if (existingCommand is not null)
            {
                return existingCommand;
            }

            if (GetVehicle(vehicleId) is null)
            {
                throw new KeyNotFoundException($"Vehicle '{vehicleId}' was not found.");
            }

            if (!GetAvailableCommands(vehicleId).Any(available => available.Type == normalizedType))
            {
                var state = GetTelemetry(vehicleId)?.FlightState.ToString() ?? "Unknown";
                throw new ArgumentException(
                    $"Command '{normalizedType}' is not allowed while {vehicleId} is in state '{state}'.");
            }

            if (normalizedType is "RTH" or "LAND" && _missionRuns.TryGetValue(vehicleId, out var controlled))
                lock (controlled.Sync) controlled.ControlVersion++;

            if (normalizedType == "TAKEOFF" && _missionRuns.ContainsKey(vehicleId))
            {
                throw new ArgumentException(
                    $"Command 'TAKEOFF' is not allowed while {vehicleId} has an active mission task.");
            }

            var now = DateTimeOffset.UtcNow;
            var command = new VehicleCommand(
                Guid.NewGuid(),
                vehicleId,
                normalizedType,
                key,
                CommandStatus.Accepted,
                null,
                "IOC simulator accepted the command request.",
                now,
                now);

            command = _commandStore.Create(command);
            await PublishCommandAsync(command, CancellationToken.None);

            if (normalizedType == "LAND")
            {
                await AbortActiveMissionAsync(
                    vehicleId,
                    $"Mission interrupted by {normalizedType} command.");
            }

            lockTransferredToExecution = true;
            _ = ExecuteCommandWithLockAsync(command, commandLock);
            return command;
        }
        finally
        {
            if (!lockTransferredToExecution)
            {
                commandLock.Release();
            }
        }
    }

    private async Task<VehicleCommand> SendInterruptCommandAsync(
        string vehicleId,
        string commandType,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var interruptLock = _interruptLocks.GetOrAdd(vehicleId, _ => new SemaphoreSlim(1, 1));
        await interruptLock.WaitAsync(cancellationToken);
        try
        {
            var existing = _commandStore.GetByIdempotency(vehicleId, commandType, idempotencyKey);
            if (existing is not null) return existing;
            if (!GetAvailableCommands(vehicleId).Any(command => command.Type == commandType))
            {
                var state = GetTelemetry(vehicleId)?.FlightState.ToString() ?? "Unknown";
                throw new ArgumentException(
                    $"Command '{commandType}' is not allowed while {vehicleId} is in state '{state}'.");
            }

            if (!_flightOperations.TryGetValue(vehicleId, out var operation))
                throw new InvalidOperationException($"Vehicle '{vehicleId}' has no pausable flight operation.");

            var now = DateTimeOffset.UtcNow;
            var command = _commandStore.Create(new VehicleCommand(
                Guid.NewGuid(),
                vehicleId,
                commandType,
                idempotencyKey,
                CommandStatus.Accepted,
                operation.ExecutionId,
                "IOC simulator accepted the interrupt command.",
                now,
                now));
            await PublishCommandAsync(command, CancellationToken.None);

            lock (operation is MissionRunContext missionOperation ? missionOperation.Sync : operation)
            {
                if (operation is MissionRunContext changed) changed.ControlVersion++;
                if (commandType == "HOLD")
                {
                    if (!operation.Pause())
                        throw new InvalidOperationException($"Vehicle '{vehicleId}' is already paused.");
                    if (operation.ExecutionId is Guid executionId)
                    {
                        _missionExecutions.UpdateProgress(executionId, MissionExecutionStatus.Paused);
                    }
                    UpdateVehicle(vehicleId, telemetry => telemetry with
                    {
                        FlightState = VehicleFlightState.Holding,
                        GroundSpeedMetersPerSecond = 0,
                        VerticalSpeedMetersPerSecond = 0
                    });
                }
                else
                {
                    if (operation.ResumeFlightState == VehicleFlightState.Returning)
                        operation.ReplanReturnHome = true;
                    if (!operation.Resume())
                        throw new InvalidOperationException($"Vehicle '{vehicleId}' is not paused.");
                    if (operation.ExecutionId is Guid executionId)
                    {
                        _missionExecutions.UpdateProgress(executionId, operation.ResumeExecutionStatus);
                    }
                    UpdateVehicle(vehicleId, telemetry => telemetry with
                    {
                        FlightState = operation.ResumeFlightState,
                        GroundSpeedMetersPerSecond = 0,
                        VerticalSpeedMetersPerSecond = 0
                    });
                }

            }
            command = UpdateCommand(
                command,
                CommandStatus.Completed,
                commandType == "HOLD"
                    ? "UA simulator paused the active flight operation."
                    : "UA simulator resumed the active flight operation.");
            await PublishCommandAsync(command, CancellationToken.None);
            return command;
        }
        finally
        {
            interruptLock.Release();
        }
    }

    public async Task<VehicleCommand> StartMissionAsync(
        MissionDefinition mission,
        Guid missionExecutionId,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : idempotencyKey.Trim();
        var existingBeforeLock = _commandStore.GetByIdempotency(
            mission.VehicleId,
            "START_MISSION",
            key);
        if (existingBeforeLock is not null)
        {
            return existingBeforeLock;
        }

        var commandLock = _commandLocks.GetOrAdd(mission.VehicleId, _ => new SemaphoreSlim(1, 1));
        await commandLock.WaitAsync(cancellationToken);
        MissionRunContext? context = null;
        var runStarted = false;
        try
        {
            var existingCommand = _commandStore.GetByIdempotency(
                mission.VehicleId,
                "START_MISSION",
                key);
            if (existingCommand is not null)
            {
                return existingCommand;
            }

            var vehicle = GetVehicle(mission.VehicleId)
                ?? throw new KeyNotFoundException($"Vehicle '{mission.VehicleId}' was not found.");
            if (mission.Status != MissionDefinitionStatus.Active)
            {
                throw new ArgumentException("Only an active mission definition can be started.");
            }

            if (!vehicle.Online || vehicle.FlightState is not (
                    VehicleFlightState.Docked or
                    VehicleFlightState.Charging or
                    VehicleFlightState.Standby))
            {
                throw new ArgumentException(
                    $"Mission cannot start while {vehicle.Id} is in state '{vehicle.FlightState}'.");
            }

            context = new MissionRunContext(missionExecutionId);
            var storedExecution = _missionExecutions.GetExecution(missionExecutionId)
                ?? throw new KeyNotFoundException("Mission execution was not found.");
            context.Plan = new ExecutionRouteState(1, storedExecution.WaypointSnapshot, [], null, "Navigating", 0, []);
            _missionExecutions.SaveLivePlan(missionExecutionId, 1, context.Plan);
            if (!_missionRuns.TryAdd(vehicle.Id, context))
            {
                context.Cancellation.Dispose();
                context = null;
                throw new InvalidOperationException(
                    $"Vehicle '{vehicle.Id}' already has a mission task running.");
            }
            if (!_flightOperations.TryAdd(vehicle.Id, context))
            {
                _missionRuns.TryRemove(vehicle.Id, out _);
                context.Cancellation.Dispose();
                context = null;
                throw new InvalidOperationException(
                    $"Vehicle '{vehicle.Id}' already has a flight operation running.");
            }

            var now = DateTimeOffset.UtcNow;
            var command = new VehicleCommand(
                Guid.NewGuid(),
                vehicle.Id,
                "START_MISSION",
                key,
                CommandStatus.Accepted,
                missionExecutionId,
                $"Simulator accepted active route '{mission.Name}' v{mission.Version}.",
                now,
                now);
            command = _commandStore.Create(command);
            await PublishCommandAsync(command, CancellationToken.None);
            UpdateVehicle(vehicle.Id, telemetry => telemetry with
            {
                FlightState = VehicleFlightState.TakingOff,
                Armed = true,
                ActiveMissionExecutionId = missionExecutionId,
                CurrentWaypointSequence = null,
                MissionProgressPercent = 0
            });
            _ = RunMissionAsync(command, mission, context);
            runStarted = true;
            return command;
        }
        catch
        {
            if (context is not null && !runStarted &&
                _missionRuns.TryGetValue(mission.VehicleId, out var current) &&
                ReferenceEquals(current, context))
            {
                _missionRuns.TryRemove(mission.VehicleId, out _);
                _flightOperations.TryRemove(mission.VehicleId, out _);
                context.Completion.TrySetResult();
                context.Cancellation.Dispose();
            }

            throw;
        }
        finally
        {
            commandLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (vehicleId, metadata) in _vehicles)
            {
                if (!metadata.Online || !_vehicleTelemetry.TryGetValue(vehicleId, out var current))
                {
                    continue;
                }

                var timeScale = Math.Max(_options.TimeScale, 1);
                var batteryChange = current.InAir
                    ? -0.08 * timeScale
                    : current.FlightState == VehicleFlightState.Charging
                        ? 0.12 * timeScale
                        : -0.01;
                var updated = current with
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    BatteryPercent = Math.Clamp(current.BatteryPercent + batteryChange, 0, 100),
                    RemainingFlightTimeSeconds = current.InAir
                        ? Math.Max(0, (int)(current.BatteryPercent * 12))
                        : current.RemainingFlightTimeSeconds,
                    LinkQualityPercent = Math.Clamp(current.LinkQualityPercent + Random.Shared.Next(-2, 3), 45, 99),
                    ControlLinkState = GetConnectivityState(current.LinkQualityPercent),
                    DataLinkState = GetConnectivityState(current.LinkQualityPercent),
                    SatelliteCount = Math.Clamp(current.SatelliteCount + Random.Shared.Next(-1, 2), 10, 24)
                };
                _vehicleTelemetry[vehicleId] = updated;
                _stateStore.SaveVehicleTelemetry(updated);
                await _hub.Clients.Group(Permissions.DevicesRead).SendAsync("telemetryUpdated", updated, stoppingToken);
            }

            foreach (var (dockId, metadata) in _docks)
            {
                if (!metadata.Online || !_dockTelemetry.TryGetValue(dockId, out var current))
                {
                    continue;
                }

                var updated = current with
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    InternalTemperatureCelsius = Math.Clamp(current.InternalTemperatureCelsius + (Random.Shared.NextDouble() - 0.5) * 0.2, 18, 38),
                    InternalHumidityPercent = Math.Clamp(current.InternalHumidityPercent + (Random.Shared.NextDouble() - 0.5) * 0.4, 35, 85),
                    WindSpeedMetersPerSecond = Math.Clamp(current.WindSpeedMetersPerSecond + (Random.Shared.NextDouble() - 0.5) * 0.5, 0, 12)
                };
                _dockTelemetry[dockId] = updated;
                _stateStore.SaveDockTelemetry(updated);
                await _hub.Clients.Group(Permissions.DevicesRead).SendAsync("dockTelemetryUpdated", updated, stoppingToken);
            }
        }
    }

    private async Task ExecuteCommandAsync(VehicleCommand command, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(650, cancellationToken);
            command = UpdateCommand(command, CommandStatus.Executing, "UA simulator is executing the command.");
            await PublishCommandAsync(command, cancellationToken);

            switch (command.Type)
            {
                case "TAKEOFF":
                    await SimulateTakeoffAsync(command.VehicleId, cancellationToken);
                    break;
                case "RTH":
                    // Freeze the current mission while checking an emergency return corridor.
                    // Keep it paused if planning fails; only abort once a validated return exists.
                    if (_flightOperations.TryGetValue(command.VehicleId, out var activeOperation))
                    {
                        activeOperation.Pause();
                        if (activeOperation.ExecutionId is Guid activeExecutionId)
                            _missionExecutions.UpdateProgress(activeExecutionId, MissionExecutionStatus.Paused);
                    }
                    command = UpdateCommand(command, CommandStatus.Executing, "RTH preflight: holding position while finding a terrain/building-safe return corridor.");
                    await PublishCommandAsync(command, cancellationToken);
                    var plan = await PlanReturnHomeAsync(command.VehicleId, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    await AbortActiveMissionAsync(command.VehicleId, "Mission interrupted by validated RTH command.");
                    command = UpdateCommand(command, CommandStatus.Executing,
                        $"RTH preflight passed. Following {(plan.IsDetour ? "detour" : "direct")} corridor at {plan.Legs[0].AltitudeMeters:F1} m WGS84 ellipsoid.");
                    await PublishCommandAsync(command, cancellationToken);
                    await ExecuteManualReturnHomeAsync(command.VehicleId, plan, cancellationToken);
                    break;
                case "LAND":
                    UpdateVehicle(command.VehicleId, t => t with { FlightState = VehicleFlightState.Holding,
                        GroundSpeedMetersPerSecond = 0, VerticalSpeedMetersPerSecond = 0, LandingTarget = null });
                    command = UpdateCommand(command, CommandStatus.Executing, "LAND: searching for the nearest suitable landing area; holding position.");
                    await PublishCommandAsync(command, cancellationToken);
                    if (_landingPlanner is null) throw new InvalidOperationException("Emergency landing site checks are not configured. UAV remains holding.");
                    using (var landingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        landingTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                        var position = GetTelemetry(command.VehicleId)!;
                        var target = await _landingPlanner.PlanAsync(position, GetDock(position.HomeDockId)!, landingTimeout.Token).WaitAsync(landingTimeout.Token);
                        landingTimeout.Token.ThrowIfCancellationRequested();
                        UpdateVehicle(command.VehicleId, t => t with { LandingTarget = target, FlightState = VehicleFlightState.Landing });
                        command = UpdateCommand(command, CommandStatus.Executing,
                            $"LAND: selected {target.Latitude:F6},{target.Longitude:F6} ({target.Source}); approaching verified landing area.");
                        await PublishCommandAsync(command, cancellationToken);
                        await FlyToAsync(command.VehicleId, target.Latitude, target.Longitude, position.AltitudeMeters,
                            _preflightOptions.EmergencyLandingSpeedMetersPerSecond, cancellationToken);
                        await SimulateLandingAsync(command.VehicleId, cancellationToken, groundHeight: target.AltitudeMeters);
                    }
                    break;
            }

            await Task.Delay(650, cancellationToken);
            command = UpdateCommand(command, CommandStatus.Completed, "UA simulator confirmed the requested state change.");
            await PublishCommandAsync(command, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            command = UpdateCommand(command, CommandStatus.Cancelled, $"{command.Type} interrupted by emergency LAND.");
            await PublishCommandAsync(command, CancellationToken.None);
        }
        catch (OperationCanceledException) when (command.Type == "LAND")
        {
            command = UpdateCommand(command, CommandStatus.Failed, "Landing site checks timed out or surface data was unavailable. No descent was started; UAV remains holding.");
            await PublishCommandAsync(command, CancellationToken.None);
        }
        catch (Exception exception)
        {
            command = UpdateCommand(command, CommandStatus.Failed, exception.Message);
            await PublishCommandAsync(command, CancellationToken.None, exception);
        }
    }

    private async Task ExecuteManualReturnHomeAsync(
        string vehicleId,
        ReturnHomePlan plan,
        CancellationToken cancellationToken)
    {
        var operation = new FlightOperationContext(null);
        operation.SetPhase(VehicleFlightState.Returning, MissionExecutionStatus.Returning);
        if (!_flightOperations.TryAdd(vehicleId, operation))
            throw new InvalidOperationException($"Vehicle '{vehicleId}' already has a flight operation running.");

        try
        {
            using var interruption = cancellationToken.Register(operation.Cancellation.Cancel);
            await SimulateReturnHomeAsync(vehicleId, operation.Cancellation.Token, operation: operation, initialPlan: plan);
        }
        finally
        {
            if (_flightOperations.TryGetValue(vehicleId, out var current) &&
                ReferenceEquals(current, operation))
            {
                _flightOperations.TryRemove(vehicleId, out _);
            }
            operation.Completion.TrySetResult();
            operation.Cancellation.Dispose();
        }
    }

    private async Task ExecuteCommandWithLockAsync(
        VehicleCommand command,
        SemaphoreSlim commandLock)
    {
        using var scope = CommandLogScope(command);
        var interruption = new CancellationTokenSource();
        if (command.Type is "TAKEOFF" or "RTH") _interruptibleCommands[command.VehicleId] = interruption;
        try
        {
            await ExecuteCommandAsync(command, interruption.Token);
        }
        finally
        {
            lock (interruption)
            {
                if (command.Type is "TAKEOFF" or "RTH") _interruptibleCommands.TryRemove(command.VehicleId, out _);
                interruption.Dispose();
            }
            commandLock.Release();
        }
    }

    private async Task RunMissionAsync(
        VehicleCommand command,
        MissionDefinition mission,
        MissionRunContext context)
    {
        using var scope = CommandLogScope(command);
        try
        {
            await ExecuteMissionAsync(command, mission, context, context.Cancellation.Token);
        }
        finally
        {
            if (_missionRuns.TryGetValue(command.VehicleId, out var current) &&
                ReferenceEquals(current, context))
            {
                _missionRuns.TryRemove(command.VehicleId, out _);
            }
            if (_flightOperations.TryGetValue(command.VehicleId, out var operation) &&
                ReferenceEquals(operation, context))
            {
                _flightOperations.TryRemove(command.VehicleId, out _);
            }

            context.Completion.TrySetResult();
            context.Cancellation.Dispose();
        }
    }

    private async Task AbortActiveMissionAsync(string vehicleId, string reason)
    {
        if (!_missionRuns.TryGetValue(vehicleId, out var context))
        {
            return;
        }

        var execution = _missionExecutions.GetExecution(context.ExecutionId);
        if (execution?.Status is MissionExecutionStatus.Completed or
            MissionExecutionStatus.Cancelled or
            MissionExecutionStatus.Failed or
            MissionExecutionStatus.Aborted)
        {
            await context.Completion.Task;
            return;
        }

        context.AbortReason = reason;
        _missionExecutions.UpdateProgress(
            context.ExecutionId,
            MissionExecutionStatus.Aborting);
        context.Cancellation.Cancel();
        context.Resume();
        await context.Completion.Task;
    }

    private async Task ExecuteMissionAsync(
        VehicleCommand command,
        MissionDefinition mission,
        MissionRunContext context,
        CancellationToken cancellationToken)
    {
        var executionId = command.MissionExecutionId
            ?? throw new InvalidOperationException("Mission command is missing its execution identifier.");

        try
        {
            _missionExecutions.UpdateProgress(executionId, MissionExecutionStatus.Starting, progressPercent: 0);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                ActiveMissionExecutionId = executionId,
                CurrentWaypointSequence = null,
                MissionProgressPercent = 0
            });
            await Task.Delay(500, cancellationToken);
            command = UpdateCommand(command, CommandStatus.Executing, "Simulator is flying the active patrol route.");
            await PublishCommandAsync(command, cancellationToken);
            await SimulateTakeoffAsync(command.VehicleId, cancellationToken, context);

            await ExecuteEditableRouteAsync(command.VehicleId, context, cancellationToken);

            _missionExecutions.UpdateProgress(
                executionId,
                MissionExecutionStatus.Returning,
                progressPercent: 85);
            context.SetPhase(VehicleFlightState.Returning, MissionExecutionStatus.Returning);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                MissionProgressPercent = 85
            });
            await SimulateReturnHomeAsync(command.VehicleId, cancellationToken, executionId, context);
            cancellationToken.ThrowIfCancellationRequested();

            _missionExecutions.UpdateProgress(
                executionId,
                MissionExecutionStatus.Completed,
                progressPercent: 100);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                ActiveMissionExecutionId = null,
                CurrentWaypointSequence = null,
                MissionProgressPercent = null
            });
            command = UpdateCommand(command, CommandStatus.Completed, "Patrol route completed and UAV returned to Home Dock.");
            await PublishCommandAsync(command, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var reason = _missionRuns.TryGetValue(command.VehicleId, out var activeContext)
                ? activeContext.AbortReason
                : "Mission execution was aborted.";
            _missionExecutions.UpdateProgress(
                executionId,
                MissionExecutionStatus.Aborted);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                ActiveMissionExecutionId = null,
                CurrentWaypointSequence = null,
                MissionProgressPercent = null
            });
            command = UpdateCommand(command, CommandStatus.Cancelled, reason);
            await PublishCommandAsync(command, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _missionExecutions.Fail(executionId, "SIMULATION_FAILED", exception.Message);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                ActiveMissionExecutionId = null,
                CurrentWaypointSequence = null,
                MissionProgressPercent = null
            });
            command = UpdateCommand(command, CommandStatus.Failed, exception.Message);
            await PublishCommandAsync(command, CancellationToken.None, exception);
        }
    }

    private async Task FlyToAsync(
        string vehicleId,
        double targetLatitude,
        double targetLongitude,
        double targetAltitude,
        double speed,
        CancellationToken cancellationToken,
        FlightOperationContext? operation = null)
    {
        var start = GetTelemetry(vehicleId)
            ?? throw new KeyNotFoundException($"Telemetry for '{vehicleId}' was not found.");
        var deltaLatitude = targetLatitude - start.Latitude;
        var deltaLongitude = targetLongitude - start.Longitude;
        var heading = (Math.Atan2(deltaLongitude, deltaLatitude) * 180 / Math.PI + 360) % 360;
        var distanceMeters = HaversineMeters(
            start.Latitude,
            start.Longitude,
            targetLatitude,
            targetLongitude);
        var horizontalDurationSeconds = distanceMeters / Math.Max(speed, 1);
        var verticalSpeed = targetAltitude >= start.AltitudeMeters
            ? _preflightOptions.ClimbSpeedMetersPerSecond
            : _preflightOptions.DescentSpeedMetersPerSecond;
        var verticalDurationSeconds = Math.Abs(targetAltitude - start.AltitudeMeters) / Math.Max(verticalSpeed, 0.1);
        var realDurationSeconds = Math.Max(horizontalDurationSeconds, verticalDurationSeconds);
        var verticalSpeedMetersPerSecond = realDurationSeconds <= 0
            ? 0
            : (targetAltitude - start.AltitudeMeters) / realDurationSeconds;
        var simulatedDurationSeconds = realDurationSeconds / Math.Max(_options.TimeScale, 1);
        var updateIntervalSeconds = Math.Max(
            _options.PositionUpdateIntervalMilliseconds,
            50) / 1000d;
        var steps = Math.Max(1, (int)Math.Ceiling(simulatedDurationSeconds / updateIntervalSeconds));
        var stepDelay = TimeSpan.FromSeconds(simulatedDurationSeconds / steps);

        for (var step = 1; step <= steps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation is not null) await operation.WaitWhilePausedAsync(cancellationToken);
            if (operation?.ReplanReturnHome == true) return;
            if (operation is MissionRunContext missionContext && missionContext.TargetRevision != missionContext.Plan.Revision) return;
            var progress = step / (double)steps;
            void Move() => UpdateVehicle(vehicleId, telemetry => telemetry with
            {
                FlightState = telemetry.FlightState is VehicleFlightState.Returning or VehicleFlightState.Landing
                    ? telemetry.FlightState
                    : VehicleFlightState.Mission,
                Latitude = start.Latitude + deltaLatitude * progress,
                Longitude = start.Longitude + deltaLongitude * progress,
                AltitudeMeters = start.AltitudeMeters + (targetAltitude - start.AltitudeMeters) * progress,
                GroundSpeedMetersPerSecond = speed,
                VerticalSpeedMetersPerSecond = verticalSpeedMetersPerSecond,
                HeadingDegrees = heading
            });
            if (operation is null) Move();
            else if (!operation.TryMove(Move)) { step--; continue; }
            if (stepDelay > TimeSpan.Zero)
            {
                await Task.Delay(stepDelay, cancellationToken);
            }
        }
        UpdateVehicle(vehicleId, telemetry => telemetry with { VerticalSpeedMetersPerSecond = 0 });
    }

    private async Task SimulateTakeoffAsync(
        string vehicleId,
        CancellationToken cancellationToken,
        FlightOperationContext? operation = null)
    {
        var groundHeight = await GroundHeightAtVehicleAsync(vehicleId, cancellationToken);
        var takeoffAltitude = Math.Max(_preflightOptions.TakeoffAltitudeMeters, groundHeight + _preflightOptions.MinimumTerrainClearanceMeters);
        if (!AltitudeDatum.IsValid(takeoffAltitude)) throw new InvalidOperationException("Takeoff exceeds the simulator absolute altitude envelope.");
        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Armed,
            LandingTarget = null,
            Armed = true
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.Preparing,
            DoorState = DockDoorState.Opening,
            ChargingState = DockChargingState.Idle,
            VehiclePositionState = DockVehiclePositionState.Aligned
        });
        await DelaySimulatedAsync(TimeSpan.FromSeconds(5), cancellationToken, operation);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.TakingOff,
            InAir = true,
            GroundSpeedMetersPerSecond = 0
        });
        await ChangeAltitudeAsync(
            vehicleId,
            takeoffAltitude,
            _preflightOptions.ClimbSpeedMetersPerSecond,
            VehicleFlightState.TakingOff,
            cancellationToken,
            operation);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Mission,
            AltitudeMeters = takeoffAltitude,
            VerticalSpeedMetersPerSecond = 0,
            GroundSpeedMetersPerSecond = 0
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.WaitingForReturn,
            DoorState = DockDoorState.Closed,
            VehiclePositionState = DockVehiclePositionState.Empty,
            OccupiedVehicleId = null
        });
    }

    private async Task SimulateLandingAsync(
        string vehicleId,
        CancellationToken cancellationToken,
        FlightOperationContext? operation = null,
        double? groundHeight = null)
    {
        var start = GetTelemetry(vehicleId)!;
        var home = GetDock(start.HomeDockId)!;
        var atHome = HaversineMeters(start.Latitude, start.Longitude, home.Latitude, home.Longitude) < 1;
        var homeHeight = groundHeight ?? await GroundHeightAtVehicleAsync(vehicleId, cancellationToken);
        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Landing,
            GroundSpeedMetersPerSecond = 0
        });
        await ChangeAltitudeAsync(
            vehicleId,
            homeHeight,
            _preflightOptions.DescentSpeedMetersPerSecond,
            VehicleFlightState.Landing,
            cancellationToken,
            operation);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = atHome ? VehicleFlightState.Charging : VehicleFlightState.Standby,
            Armed = false,
            InAir = false,
            AltitudeMeters = homeHeight,
            TerrainElevationMeters = homeHeight,
            VerticalSpeedMetersPerSecond = 0,
            GroundSpeedMetersPerSecond = 0
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = atHome ? DockOperationalState.Charging : DockOperationalState.WaitingForReturn,
            DoorState = DockDoorState.Closed,
            ChargingState = atHome ? DockChargingState.Charging : DockChargingState.Idle,
            VehiclePositionState = atHome ? DockVehiclePositionState.Aligned : DockVehiclePositionState.Empty,
            OccupiedVehicleId = atHome ? vehicleId : null
        });
    }

    private async Task<double> GroundHeightAtVehicleAsync(string vehicleId, CancellationToken cancellationToken)
    {
        var telemetry = GetTelemetry(vehicleId)!;
        var home = GetDock(telemetry.HomeDockId)!;
        if (HaversineMeters(telemetry.Latitude, telemetry.Longitude, home.Latitude, home.Longitude) < 1)
            return home.EllipsoidHeightMeters;
        var samples = await _terrain.SampleAsync([new(telemetry.Latitude, telemetry.Longitude)], cancellationToken);
        if (samples.Count != 1 || !double.IsFinite(samples[0].EllipsoidHeightMeters))
            throw new InvalidOperationException("Current terrain altitude is unavailable; no vertical movement was started.");
        return samples[0].EllipsoidHeightMeters;
    }

    private async Task<ReturnHomePlan> PlanReturnHomeAsync(string vehicleId, CancellationToken cancellationToken)
    {
        _returnHomePlanning[vehicleId] = 0;
        UpdateVehicle(vehicleId, current => current with
        {
            FlightState = VehicleFlightState.Holding,
            LandingTarget = null,
            GroundSpeedMetersPerSecond = 0,
            VerticalSpeedMetersPerSecond = 0
        });
        try
        {
            var telemetry = GetTelemetry(vehicleId)!;
            var home = GetDock(telemetry.HomeDockId)
                ?? throw new InvalidOperationException("Home Dock was not found. UAV remains holding.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { return await _returnHomePlanner.PlanAsync(telemetry, home, timeout.Token).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new InvalidOperationException("RTH preflight timed out. UAV remains holding; retry when data is available."); }
        }
        finally { _returnHomePlanning.TryRemove(vehicleId, out _); }
    }

    private async Task SimulateReturnHomeAsync(
        string vehicleId,
        CancellationToken cancellationToken,
        Guid? missionExecutionId = null,
        FlightOperationContext? operation = null,
        ReturnHomePlan? initialPlan = null)
    {
        var telemetry = GetTelemetry(vehicleId)
            ?? throw new KeyNotFoundException($"Telemetry for '{vehicleId}' was not found.");
        var homeDock = GetDock(telemetry.HomeDockId)
            ?? throw new KeyNotFoundException($"Home Dock '{telemetry.HomeDockId}' was not found.");
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.Recovering,
            DoorState = DockDoorState.Opening,
            ChargingState = DockChargingState.Idle,
            VehiclePositionState = DockVehiclePositionState.Landing
        });

        while (true)
        {
            if (operation is not null)
            {
                await operation.WaitWhilePausedAsync(cancellationToken);
                operation.ReplanReturnHome = false;
            }
            var plan = initialPlan ?? await PlanReturnHomeAsync(vehicleId, cancellationToken);
            initialPlan = null;
            if (plan.Legs.Count == 0) throw new InvalidOperationException("RTH planner returned an empty route.");
            operation?.SetPhase(VehicleFlightState.Returning, MissionExecutionStatus.Returning);
            UpdateVehicle(vehicleId, current => current with { FlightState = VehicleFlightState.Returning });
            var returnAltitude = plan.Legs[0].AltitudeMeters;
            if (GetTelemetry(vehicleId)!.AltitudeMeters < returnAltitude)
                await ChangeAltitudeAsync(vehicleId, returnAltitude, _preflightOptions.ClimbSpeedMetersPerSecond,
                    VehicleFlightState.Returning, cancellationToken, operation);
            foreach (var leg in plan.Legs)
            {
                if (operation?.ReplanReturnHome == true) break;
                await FlyToAsync(vehicleId, leg.Latitude, leg.Longitude, leg.AltitudeMeters,
                    _preflightOptions.ReturnToHomeSpeedMetersPerSecond, cancellationToken, operation);
            }
            if (operation is not null) await operation.WaitWhilePausedAsync(cancellationToken);
            if (operation?.ReplanReturnHome == true) continue;
            break;
        }
        if (missionExecutionId is not null)
        {
            _missionExecutions.UpdateProgress(
                missionExecutionId.Value,
                MissionExecutionStatus.Landing,
                progressPercent: 95);
            UpdateVehicle(vehicleId, current => current with
            {
                MissionProgressPercent = 95
            });
        }
        await SimulateLandingAsync(vehicleId, cancellationToken, operation);
    }

    private async Task ChangeAltitudeAsync(
        string vehicleId,
        double targetAltitudeMeters,
        double verticalSpeedMetersPerSecond,
        VehicleFlightState flightState,
        CancellationToken cancellationToken,
        FlightOperationContext? operation = null)
    {
        var start = GetTelemetry(vehicleId)
            ?? throw new KeyNotFoundException($"Telemetry for '{vehicleId}' was not found.");
        var altitudeDelta = targetAltitudeMeters - start.AltitudeMeters;
        var realDurationSeconds = Math.Abs(altitudeDelta) /
            Math.Max(verticalSpeedMetersPerSecond, 0.1);
        var simulatedDurationSeconds = realDurationSeconds / Math.Max(_options.TimeScale, 1);
        var updateIntervalSeconds = Math.Max(
            _options.PositionUpdateIntervalMilliseconds,
            50) / 1000d;
        var steps = Math.Max(1, (int)Math.Ceiling(simulatedDurationSeconds / updateIntervalSeconds));
        var stepDelay = TimeSpan.FromSeconds(simulatedDurationSeconds / steps);

        for (var step = 1; step <= steps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation is not null) await operation.WaitWhilePausedAsync(cancellationToken);
            if (operation?.ReplanReturnHome == true) return;
            var progress = step / (double)steps;
            void Move() => UpdateVehicle(vehicleId, telemetry => telemetry with
            {
                FlightState = flightState,
                AltitudeMeters = start.AltitudeMeters + altitudeDelta * progress,
                VerticalSpeedMetersPerSecond = Math.Sign(altitudeDelta) * verticalSpeedMetersPerSecond,
                GroundSpeedMetersPerSecond = 0
            });
            if (operation is null) Move();
            else if (!operation.TryMove(Move)) { step--; continue; }
            if (stepDelay > TimeSpan.Zero)
            {
                await Task.Delay(stepDelay, cancellationToken);
            }
        }
    }

    private Task<double> ResolveTelemetryAltitudeAsync(
        string vehicleId, double latitude, double longitude, double altitudeMeters,
        AltitudeReference altitudeReference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (altitudeReference != AltitudeReference.Wgs84Ellipsoid || !AltitudeDatum.IsValid(altitudeMeters))
            throw new InvalidOperationException("Waypoint altitude must be an absolute WGS84 ellipsoid height.");
        return Task.FromResult(altitudeMeters);
    }

    private async Task DelaySimulatedAsync(
        TimeSpan realDuration,
        CancellationToken cancellationToken,
        FlightOperationContext? operation = null)
    {
        var scaledDuration = TimeSpan.FromTicks(
            (long)(realDuration.Ticks / Math.Max(_options.TimeScale, 1)));
        var remaining = scaledDuration;
        var slice = TimeSpan.FromMilliseconds(Math.Max(_options.PositionUpdateIntervalMilliseconds, 50));
        while (remaining > TimeSpan.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation is not null) await operation.WaitWhilePausedAsync(cancellationToken);
            var delay = remaining < slice ? remaining : slice;
            await Task.Delay(delay, cancellationToken);
            remaining -= delay;
        }
    }

    private static double HaversineMeters(
        double fromLatitude,
        double fromLongitude,
        double toLatitude,
        double toLongitude)
    {
        const double earthRadiusMeters = 6_371_000;
        var latitudeDelta = DegreesToRadians(toLatitude - fromLatitude);
        var longitudeDelta = DegreesToRadians(toLongitude - fromLongitude);
        var fromLatitudeRadians = DegreesToRadians(fromLatitude);
        var toLatitudeRadians = DegreesToRadians(toLatitude);
        var a = Math.Sin(latitudeDelta / 2) * Math.Sin(latitudeDelta / 2) +
            Math.Cos(fromLatitudeRadians) * Math.Cos(toLatitudeRadians) *
            Math.Sin(longitudeDelta / 2) * Math.Sin(longitudeDelta / 2);
        return earthRadiusMeters * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;

    private void UpdateVehicle(string vehicleId, Func<VehicleTelemetry, VehicleTelemetry> update)
    {
        var updated = _vehicleTelemetry.AddOrUpdate(
            vehicleId,
            _ => throw new KeyNotFoundException($"Vehicle '{vehicleId}' was not found."),
            (_, current) =>
            {
                var next = update(current);
                if (next.Latitude != current.Latitude || next.Longitude != current.Longitude)
                    next = next with { TerrainElevationMeters = null, TerrainClearanceMeters = null };
                return next with { Timestamp = DateTimeOffset.UtcNow };
            });
        if (_docks.TryGetValue(updated.HomeDockId, out var homeDock))
        {
            updated = updated with
            {
                AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
                EllipsoidHeightMeters = updated.AltitudeMeters,
                AmslAltitudeMeters = null,
                TerrainClearanceMeters = updated.TerrainElevationMeters is double ground ? updated.AltitudeMeters - ground : null
            };
            _vehicleTelemetry[vehicleId] = updated;
        }
        _stateStore.SaveVehicleTelemetry(updated);
    }

    private void UpdateHomeDock(string vehicleId, Func<DockTelemetry, DockTelemetry> update)
    {
        var dockId = GetTelemetry(vehicleId)?.HomeDockId
            ?? throw new KeyNotFoundException($"Home Dock for vehicle '{vehicleId}' was not found.");

        var updated = _dockTelemetry.AddOrUpdate(
            dockId,
            _ => throw new KeyNotFoundException($"Dock '{dockId}' was not found."),
            (_, current) => update(current) with { Timestamp = DateTimeOffset.UtcNow });
        _stateStore.SaveDockTelemetry(updated);
    }

    private string GetPairedVehicleId(string dockId) =>
        _docks.TryGetValue(dockId, out var dock)
            ? dock.PairedVehicleId
            : throw new KeyNotFoundException($"Dock '{dockId}' was not found.");

    private VehicleCommand UpdateCommand(VehicleCommand command, CommandStatus status, string message)
    {
        var updated = command with
        {
            Status = status,
            Message = message,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        return _commandStore.Update(updated);
    }

    private static ConnectivityState GetConnectivityState(int qualityPercent) => qualityPercent switch
    {
        <= 0 => ConnectivityState.Disconnected,
        < 60 => ConnectivityState.Degraded,
        _ => ConnectivityState.Connected
    };

    private static DeviceAvailabilityState GetVehicleAvailability(
        bool online,
        VehicleTelemetry telemetry)
    {
        if (!online || telemetry.FlightState == VehicleFlightState.Fault)
        {
            return DeviceAvailabilityState.Disabled;
        }

        return telemetry.FlightState is VehicleFlightState.Docked or
            VehicleFlightState.Charging or
            VehicleFlightState.Standby
            ? DeviceAvailabilityState.Available
            : DeviceAvailabilityState.Busy;
    }

    private static DeviceHealthState GetVehicleHealth(bool online, VehicleTelemetry telemetry)
    {
        if (!online || telemetry.FlightState == VehicleFlightState.Fault)
        {
            return DeviceHealthState.Critical;
        }

        return telemetry.BatteryPercent < 30 || telemetry.LinkQualityPercent < 60 || telemetry.RtkStatus == "NONE"
            ? DeviceHealthState.Warning
            : DeviceHealthState.Healthy;
    }

    private static DeviceHealthState GetDockHealth(bool online, DockTelemetry telemetry)
    {
        if (!online ||
            telemetry.State == DockOperationalState.Fault ||
            telemetry.PowerState is DockPowerState.Offline or DockPowerState.Fault ||
            telemetry.ControllerHealth == DeviceHealthState.Critical)
        {
            return DeviceHealthState.Critical;
        }

        return telemetry.InternalTemperatureCelsius > 35 || telemetry.Raining
            ? DeviceHealthState.Warning
            : DeviceHealthState.Healthy;
    }

    private IDisposable? CommandLogScope(VehicleCommand command) => _logger.BeginScope(new Dictionary<string, object?>
    {
        ["VehicleId"] = command.VehicleId, ["ExecutionId"] = command.MissionExecutionId,
        ["CommandId"] = command.Id, ["CommandType"] = command.Type
    });

    private Task PublishCommandAsync(VehicleCommand command, CancellationToken cancellationToken, Exception? exception = null)
    {
        var expected = exception is InvalidOperationException or ArgumentException or OperationCanceledException;
        var level = command.Status is CommandStatus.Failed or CommandStatus.Rejected
            ? exception is not null && !expected ? LogLevel.Error : LogLevel.Warning : LogLevel.Information;
        _logger.Log(level, expected ? null : exception,
            "Command {CommandType} {CommandStatus}: {Reason}. Vehicle {VehicleId}, execution {ExecutionId}, command {CommandId}, elapsed {ElapsedMs} ms",
            command.Type, command.Status, command.Message, command.VehicleId, command.MissionExecutionId,
            command.Id, (command.UpdatedAt - command.CreatedAt).TotalMilliseconds);
        return _hub.Clients.Group(Permissions.CommandsRead).SendAsync("commandStatusChanged", command, cancellationToken);
    }
}
