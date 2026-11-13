using System.Collections.Concurrent;
using Ioc.Api.Domain;
using Ioc.Api.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed class SimulatedUaGateway : BackgroundService, IUaGateway
{
    private const double ClimbSpeedMetersPerSecond = 8;
    private const double DescentSpeedMetersPerSecond = 5;
    private const double TakeoffAltitudeMeters = 80;

    private sealed class MissionRunContext(Guid executionId)
    {
        public Guid ExecutionId { get; } = executionId;
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string AbortReason { get; set; } = "Mission execution was interrupted by an operator command.";
    }

    private readonly IHubContext<TelemetryHub> _hub;
    private readonly IMissionExecutionService _missionExecutions;
    private readonly IVehicleCommandStore _commandStore;
    private readonly ISimulatorStateStore _stateStore;
    private readonly SimulatorOptions _options;
    private readonly ConcurrentDictionary<string, VehicleTelemetry> _vehicleTelemetry =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DockTelemetry> _dockTelemetry =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _commandLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MissionRunContext> _missionRuns =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly IReadOnlyDictionary<string, (double Latitude, double Longitude)> _dockPositions;
    private readonly IReadOnlyDictionary<string, SimulatorVehicleRegistration> _vehicles;
    private readonly IReadOnlyDictionary<string, SimulatorDockRegistration> _docks;

    public SimulatedUaGateway(
        IHubContext<TelemetryHub> hub,
        IMissionExecutionService missionExecutions,
        IVehicleCommandStore commandStore,
        ISimulatorStateStore stateStore,
        IOptions<SimulatorOptions> options)
    {
        _hub = hub;
        _missionExecutions = missionExecutions;
        _commandStore = commandStore;
        _stateStore = stateStore;
        _options = options.Value;
        _vehicles = stateStore.GetVehicles().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _docks = stateStore.GetDocks().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _dockPositions = _docks.Values.ToDictionary(
            item => item.Id,
            item => (item.Latitude, item.Longitude),
            StringComparer.OrdinalIgnoreCase);

        foreach (var telemetry in stateStore.GetVehicleTelemetry())
        {
            var ellipsoidHeight = _docks.Values
                .SingleOrDefault(dock => dock.Id.Equals(telemetry.HomeDockId, StringComparison.OrdinalIgnoreCase))
                ?.EllipsoidHeightMeters;
            _vehicleTelemetry[telemetry.VehicleId] = telemetry with
            {
                EllipsoidHeightMeters = telemetry.EllipsoidHeightMeters ??
                    ((ellipsoidHeight ?? 0) + telemetry.AltitudeMeters),
                TerrainClearanceMeters = telemetry.TerrainClearanceMeters ?? telemetry.AltitudeMeters,
                VerticalSpeedMetersPerSecond = telemetry.VerticalSpeedMetersPerSecond ?? 0,
                PitchDegrees = telemetry.PitchDegrees ?? 0,
                RollDegrees = telemetry.RollDegrees ?? 0,
                HorizontalAccuracyMeters = telemetry.HorizontalAccuracyMeters ??
                    (telemetry.RtkStatus == "FIXED" ? 0.05 : 2.5),
                VerticalAccuracyMeters = telemetry.VerticalAccuracyMeters ??
                    (telemetry.RtkStatus == "FIXED" ? 0.08 : 4)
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

    public IReadOnlyCollection<AvailableCommand> GetAvailableCommands(string vehicleId)
    {
        var vehicle = GetVehicle(vehicleId)
            ?? throw new KeyNotFoundException($"Vehicle '{vehicleId}' was not found.");

        if (!vehicle.Online)
        {
            return [];
        }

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
                [new("HOLD", "Giữ vị trí", false), new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)],
            VehicleFlightState.Holding =>
                [new("RTH", "Về Dock", true), new("LAND", "Hạ cánh", true)],
            VehicleFlightState.Returning =>
                [new("HOLD", "Giữ vị trí", false), new("LAND", "Hạ cánh", true)],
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

        var commandLock = _commandLocks.GetOrAdd(vehicleId, _ => new SemaphoreSlim(1, 1));
        await commandLock.WaitAsync(cancellationToken);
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

            if (normalizedType is "RTH" or "LAND" or "HOLD")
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
            if (!_missionRuns.TryAdd(vehicle.Id, context))
            {
                context.Cancellation.Dispose();
                context = null;
                throw new InvalidOperationException(
                    $"Vehicle '{vehicle.Id}' already has a mission task running.");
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
                await _hub.Clients.All.SendAsync("telemetryUpdated", updated, stoppingToken);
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
                await _hub.Clients.All.SendAsync("dockTelemetryUpdated", updated, stoppingToken);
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
                case "HOLD":
                    UpdateVehicle(command.VehicleId, telemetry => telemetry with
                    {
                        FlightState = VehicleFlightState.Holding,
                        GroundSpeedMetersPerSecond = 0
                    });
                    break;
                case "RTH":
                    await SimulateReturnHomeAsync(command.VehicleId, cancellationToken);
                    break;
                case "LAND":
                    await SimulateLandingAsync(command.VehicleId, cancellationToken);
                    break;
            }

            await Task.Delay(650, cancellationToken);
            command = UpdateCommand(command, CommandStatus.Completed, "UA simulator confirmed the requested state change.");
            await PublishCommandAsync(command, cancellationToken);
        }
        catch (Exception exception)
        {
            command = UpdateCommand(command, CommandStatus.Failed, exception.Message);
            await PublishCommandAsync(command, CancellationToken.None);
        }
    }

    private async Task ExecuteCommandWithLockAsync(
        VehicleCommand command,
        SemaphoreSlim commandLock)
    {
        try
        {
            await ExecuteCommandAsync(command, CancellationToken.None);
        }
        finally
        {
            commandLock.Release();
        }
    }

    private async Task RunMissionAsync(
        VehicleCommand command,
        MissionDefinition mission,
        MissionRunContext context)
    {
        try
        {
            await ExecuteMissionAsync(command, mission, context.Cancellation.Token);
        }
        finally
        {
            if (_missionRuns.TryGetValue(command.VehicleId, out var current) &&
                ReferenceEquals(current, context))
            {
                _missionRuns.TryRemove(command.VehicleId, out _);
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
        await context.Completion.Task;
    }

    private async Task ExecuteMissionAsync(
        VehicleCommand command,
        MissionDefinition mission,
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
            await SimulateTakeoffAsync(command.VehicleId, cancellationToken);

            var orderedWaypoints = mission.Waypoints.OrderBy(waypoint => waypoint.Sequence).ToArray();
            foreach (var waypoint in orderedWaypoints)
            {
                var progress = orderedWaypoints.Length == 0
                    ? 0
                    : (waypoint.Sequence - 1) * 80d / orderedWaypoints.Length;
                _missionExecutions.UpdateProgress(
                    executionId,
                    MissionExecutionStatus.Executing,
                    waypoint.Sequence,
                    progress);
                UpdateVehicle(command.VehicleId, telemetry => telemetry with
                {
                    CurrentWaypointSequence = waypoint.Sequence,
                    MissionProgressPercent = progress
                });
                await FlyToAsync(
                    command.VehicleId,
                    waypoint.Latitude,
                    waypoint.Longitude,
                    ResolveTelemetryAltitude(command.VehicleId, waypoint.AltitudeMeters, waypoint.AltitudeReference),
                    waypoint.SpeedMetersPerSecond,
                    cancellationToken);
                if (waypoint.HoldSeconds > 0)
                {
                    UpdateVehicle(command.VehicleId, telemetry => telemetry with
                    {
                        FlightState = VehicleFlightState.Holding,
                        GroundSpeedMetersPerSecond = 0
                    });
                    await DelaySimulatedAsync(
                        TimeSpan.FromSeconds(waypoint.HoldSeconds),
                        cancellationToken);
                    UpdateVehicle(command.VehicleId, telemetry => telemetry with
                    {
                        FlightState = VehicleFlightState.Mission,
                        GroundSpeedMetersPerSecond = waypoint.SpeedMetersPerSecond
                    });
                }

                var completedProgress = waypoint.Sequence * 80d / orderedWaypoints.Length;
                _missionExecutions.UpdateProgress(
                    executionId,
                    MissionExecutionStatus.Executing,
                    waypoint.Sequence,
                    completedProgress);
                UpdateVehicle(command.VehicleId, telemetry => telemetry with
                {
                    CurrentWaypointSequence = waypoint.Sequence,
                    MissionProgressPercent = completedProgress
                });
            }

            _missionExecutions.UpdateProgress(
                executionId,
                MissionExecutionStatus.Returning,
                progressPercent: 85);
            UpdateVehicle(command.VehicleId, telemetry => telemetry with
            {
                MissionProgressPercent = 85
            });
            await SimulateReturnHomeAsync(command.VehicleId, cancellationToken, executionId);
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
            var reason = _missionRuns.TryGetValue(command.VehicleId, out var context)
                ? context.AbortReason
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
            await PublishCommandAsync(command, CancellationToken.None);
        }
    }

    private async Task FlyToAsync(
        string vehicleId,
        double targetLatitude,
        double targetLongitude,
        double targetAltitude,
        double speed,
        CancellationToken cancellationToken)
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
            ? ClimbSpeedMetersPerSecond
            : DescentSpeedMetersPerSecond;
        var verticalDurationSeconds = Math.Abs(targetAltitude - start.AltitudeMeters) / verticalSpeed;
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
            var progress = step / (double)steps;
            UpdateVehicle(vehicleId, telemetry => telemetry with
            {
                FlightState = telemetry.FlightState == VehicleFlightState.Returning
                    ? VehicleFlightState.Returning
                    : VehicleFlightState.Mission,
                Latitude = start.Latitude + deltaLatitude * progress,
                Longitude = start.Longitude + deltaLongitude * progress,
                AltitudeMeters = start.AltitudeMeters + (targetAltitude - start.AltitudeMeters) * progress,
                GroundSpeedMetersPerSecond = speed,
                VerticalSpeedMetersPerSecond = verticalSpeedMetersPerSecond,
                HeadingDegrees = heading
            });
            if (stepDelay > TimeSpan.Zero)
            {
                await Task.Delay(stepDelay, cancellationToken);
            }
        }
        UpdateVehicle(vehicleId, telemetry => telemetry with { VerticalSpeedMetersPerSecond = 0 });
    }

    private async Task SimulateTakeoffAsync(string vehicleId, CancellationToken cancellationToken)
    {
        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Armed,
            Armed = true
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.Preparing,
            DoorState = DockDoorState.Opening,
            ChargingState = DockChargingState.Idle,
            VehiclePositionState = DockVehiclePositionState.Aligned
        });
        await DelaySimulatedAsync(TimeSpan.FromSeconds(5), cancellationToken);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.TakingOff,
            InAir = true,
            GroundSpeedMetersPerSecond = 0
        });
        await ChangeAltitudeAsync(
            vehicleId,
            TakeoffAltitudeMeters,
            ClimbSpeedMetersPerSecond,
            VehicleFlightState.TakingOff,
            cancellationToken);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Mission,
            AltitudeMeters = TakeoffAltitudeMeters,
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

    private async Task SimulateLandingAsync(string vehicleId, CancellationToken cancellationToken)
    {
        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Landing,
            GroundSpeedMetersPerSecond = 0
        });
        await ChangeAltitudeAsync(
            vehicleId,
            0,
            DescentSpeedMetersPerSecond,
            VehicleFlightState.Landing,
            cancellationToken);

        UpdateVehicle(vehicleId, telemetry => telemetry with
        {
            FlightState = VehicleFlightState.Charging,
            Armed = false,
            InAir = false,
            AltitudeMeters = 0,
            VerticalSpeedMetersPerSecond = 0,
            GroundSpeedMetersPerSecond = 0
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.Charging,
            DoorState = DockDoorState.Closed,
            ChargingState = DockChargingState.Charging,
            VehiclePositionState = DockVehiclePositionState.Aligned,
            OccupiedVehicleId = vehicleId
        });
    }

    private async Task SimulateReturnHomeAsync(
        string vehicleId,
        CancellationToken cancellationToken,
        Guid? missionExecutionId = null)
    {
        var telemetry = GetTelemetry(vehicleId)
            ?? throw new KeyNotFoundException($"Telemetry for '{vehicleId}' was not found.");
        var homeDock = GetDock(telemetry.HomeDockId)
            ?? throw new KeyNotFoundException($"Home Dock '{telemetry.HomeDockId}' was not found.");
        var returnAltitude = Math.Max(telemetry.AltitudeMeters, 60);

        UpdateVehicle(vehicleId, current => current with
        {
            FlightState = VehicleFlightState.Returning,
            GroundSpeedMetersPerSecond = 12.5,
            AltitudeMeters = returnAltitude
        });
        UpdateHomeDock(vehicleId, dock => dock with
        {
            State = DockOperationalState.Recovering,
            DoorState = DockDoorState.Opening,
            ChargingState = DockChargingState.Idle,
            VehiclePositionState = DockVehiclePositionState.Landing
        });

        await FlyToAsync(
            vehicleId,
            homeDock.Latitude,
            homeDock.Longitude,
            returnAltitude,
            12.5,
            cancellationToken);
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
        await SimulateLandingAsync(vehicleId, cancellationToken);
    }

    private async Task ChangeAltitudeAsync(
        string vehicleId,
        double targetAltitudeMeters,
        double verticalSpeedMetersPerSecond,
        VehicleFlightState flightState,
        CancellationToken cancellationToken)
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
            var progress = step / (double)steps;
            UpdateVehicle(vehicleId, telemetry => telemetry with
            {
                FlightState = flightState,
                AltitudeMeters = start.AltitudeMeters + altitudeDelta * progress,
                VerticalSpeedMetersPerSecond = Math.Sign(altitudeDelta) * verticalSpeedMetersPerSecond,
                GroundSpeedMetersPerSecond = 0
            });
            if (stepDelay > TimeSpan.Zero)
            {
                await Task.Delay(stepDelay, cancellationToken);
            }
        }
    }

    private double ResolveTelemetryAltitude(
        string vehicleId,
        double altitudeMeters,
        AltitudeReference altitudeReference)
    {
        var telemetry = GetTelemetry(vehicleId)
            ?? throw new KeyNotFoundException($"Telemetry for '{vehicleId}' was not found.");
        var homeEllipsoidHeight = _docks.TryGetValue(telemetry.HomeDockId, out var dock)
            ? dock.EllipsoidHeightMeters
            : 0;
        return altitudeReference switch
        {
            AltitudeReference.RelativeToHome or AltitudeReference.RelativeToTerrain => altitudeMeters,
            AltitudeReference.MeanSeaLevel or AltitudeReference.Wgs84Ellipsoid =>
                Math.Max(0, altitudeMeters - homeEllipsoidHeight),
            _ => altitudeMeters
        };
    }

    private Task DelaySimulatedAsync(TimeSpan realDuration, CancellationToken cancellationToken)
    {
        var scaledDuration = TimeSpan.FromTicks(
            (long)(realDuration.Ticks / Math.Max(_options.TimeScale, 1)));
        return scaledDuration > TimeSpan.Zero
            ? Task.Delay(scaledDuration, cancellationToken)
            : Task.CompletedTask;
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
            (_, current) => update(current) with { Timestamp = DateTimeOffset.UtcNow });
        if (_docks.TryGetValue(updated.HomeDockId, out var homeDock))
        {
            updated = updated with
            {
                AltitudeReference = AltitudeReference.RelativeToHome,
                EllipsoidHeightMeters = homeDock.EllipsoidHeightMeters + updated.AltitudeMeters,
                TerrainClearanceMeters = updated.AltitudeMeters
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

    private Task PublishCommandAsync(VehicleCommand command, CancellationToken cancellationToken) =>
        _hub.Clients.All.SendAsync("commandStatusChanged", command, cancellationToken);
}
