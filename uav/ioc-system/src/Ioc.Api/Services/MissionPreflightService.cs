using Ioc.Api.Domain;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed class MissionPreflightService(
    IMissionService missions,
    IUaGateway gateway,
    ITerrainElevationProvider terrain,
    IObstacleDataProvider obstacles,
    IOptions<PreflightOptions> options,
    ILogger<MissionPreflightService> logger) : IMissionPreflightService
{
    private readonly PreflightOptions _options = options.Value;

    public Task<MissionPreflightAssessment> AssessActiveMissionAsync(
        string vehicleId,
        CancellationToken cancellationToken = default)
    {
        var mission = missions.GetActiveMission(vehicleId)
            ?? throw new ArgumentException($"Vehicle '{vehicleId}' has no active mission definition.");
        return AssessAsync(mission, cancellationToken);
    }

    public async Task<MissionPreflightAssessment> AssessAsync(
        MissionDefinition mission,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var checks = new List<PreflightCheck>();
        var vehicle = gateway.GetVehicle(mission.VehicleId);
        var telemetry = gateway.GetTelemetry(mission.VehicleId);
        var dock = gateway.GetDock(mission.HomeDockId);
        var dockTelemetry = gateway.GetDockTelemetry(mission.HomeDockId);

        AddCheck(checks, "MISSION_ACTIVE", "Active mission", mission.Status == MissionDefinitionStatus.Active,
            "Mission definition is active.", "Only an active mission definition can be started.");
        AddCheck(checks, "VEHICLE_EXISTS", "Vehicle registration", vehicle is not null,
            "Vehicle is registered.", "Vehicle is not registered in IOC.");
        AddCheck(checks, "TELEMETRY_AVAILABLE", "Vehicle telemetry", telemetry is not null,
            "Vehicle telemetry is available.", "Vehicle telemetry is unavailable.");
        AddCheck(checks, "HOME_DOCK_EXISTS", "Home Dock registration", dock is not null,
            "Home Dock is registered.", "Home Dock is not registered in IOC.");
        AddCheck(checks, "DOCK_TELEMETRY_AVAILABLE", "Home Dock telemetry", dockTelemetry is not null,
            "Home Dock telemetry is available.", "Home Dock telemetry is unavailable.");

        if (vehicle is not null)
        {
            AddCheck(checks, "VEHICLE_ONLINE", "Vehicle connection", vehicle.Online,
                "Vehicle is online.", "Vehicle is offline.");
            var stateReady = vehicle.FlightState is VehicleFlightState.Docked or
                VehicleFlightState.Charging or VehicleFlightState.Standby;
            AddCheck(checks, "VEHICLE_STATE", "Vehicle flight state", stateReady,
                $"Vehicle state '{vehicle.FlightState}' permits mission start.",
                $"Vehicle state '{vehicle.FlightState}' does not permit mission start.");
        }

        if (telemetry is not null)
        {
            var ageSeconds = Math.Max(0, (now - telemetry.Timestamp).TotalSeconds);
            AddCheck(checks, "TELEMETRY_FRESH", "Telemetry freshness",
                ageSeconds <= _options.MaximumTelemetryAgeSeconds,
                "Vehicle telemetry is current.",
                $"Vehicle telemetry is {ageSeconds:F1} seconds old.",
                ageSeconds, _options.MaximumTelemetryAgeSeconds, "s");
            AddCheck(checks, "FLIGHT_CONTROLLER_HEALTH", "Flight controller",
                telemetry.FlightControllerHealth is not DeviceHealthState.Critical and not DeviceHealthState.Unknown,
                $"Flight controller health is {telemetry.FlightControllerHealth}.",
                $"Flight controller health is {telemetry.FlightControllerHealth}.");
            AddCheck(checks, "MOTOR_HEALTH", "Motors",
                telemetry.MotorHealth is not DeviceHealthState.Critical and not DeviceHealthState.Unknown,
                $"Motor health is {telemetry.MotorHealth}.",
                $"Motor health is {telemetry.MotorHealth}.");
            AddCheck(checks, "CONTROL_LINK", "Control link",
                telemetry.ControlLinkState is ConnectivityState.Connected or ConnectivityState.Degraded,
                $"Control link is {telemetry.ControlLinkState}.",
                $"Control link is {telemetry.ControlLinkState}.");
            AddCheck(checks, "DATA_LINK", "Data link",
                telemetry.DataLinkState is ConnectivityState.Connected or ConnectivityState.Degraded,
                $"Data link is {telemetry.DataLinkState}.",
                $"Data link is {telemetry.DataLinkState}.");
            AddCheck(checks, "FAILSAFE_CLEAR", "Failsafe", !telemetry.FailsafeActive,
                "No failsafe is active.", telemetry.FailsafeReason ?? "Vehicle failsafe is active.");
        }

        if (dock is not null)
        {
            AddCheck(checks, "DOCK_ONLINE", "Home Dock connection", dock.Online,
                "Home Dock is online.", "Home Dock is offline.");
        }

        if (dockTelemetry is not null)
        {
            AddCheck(checks, "DOCK_CONTROLLER", "Dock controller",
                dockTelemetry.ControllerHealth is not DeviceHealthState.Critical and not DeviceHealthState.Unknown,
                $"Dock controller health is {dockTelemetry.ControllerHealth}.",
                $"Dock controller health is {dockTelemetry.ControllerHealth}.");
            AddCheck(checks, "DOCK_POWER", "Dock power",
                dockTelemetry.PowerState is DockPowerState.Grid or DockPowerState.Backup,
                $"Dock power is {dockTelemetry.PowerState}.",
                $"Dock power is {dockTelemetry.PowerState}.");
            AddCheck(checks, "DOCK_NETWORK", "Dock network",
                dockTelemetry.NetworkState is ConnectivityState.Connected or ConnectivityState.Degraded,
                $"Dock network is {dockTelemetry.NetworkState}.",
                $"Dock network is {dockTelemetry.NetworkState}.");
            AddCheck(checks, "TAKEOFF_PAD_CLEAR", "Takeoff pad", dockTelemetry.PadClear,
                "Takeoff pad is clear.", "Takeoff pad is not clear.");
            AddCheck(checks, "WEATHER_SAFE", "Dock weather", dockTelemetry.WeatherSafe && !dockTelemetry.Raining,
                "Dock weather sensors report safe conditions.",
                dockTelemetry.Raining ? "Dock reports rain." : "Dock weather is unsafe.");
        }

        if (dock is not null && telemetry is not null && dockTelemetry is not null)
        {
            var atDock = !telemetry.InAir && telemetry.HomeDockId == dock.Id &&
                dockTelemetry.OccupiedVehicleId == mission.VehicleId &&
                dockTelemetry.VehiclePositionState == DockVehiclePositionState.Aligned &&
                HaversineMeters(new(telemetry.Latitude, telemetry.Longitude), new(dock.Latitude, dock.Longitude)) <= 5;
            AddCheck(checks, "TAKEOFF_POSITION", "Takeoff position", atDock,
                "Vehicle is aligned at Home Dock.",
                "Mission start requires the vehicle to be on the ground and aligned at Home Dock.");
        }

        var estimatedFlightTime = dock is null
            ? mission.EstimatedDurationSeconds + _options.TakeoffAndLandingAllowanceSeconds
            : EstimateFlightTimeSeconds(mission, dock);
        var currentBattery = telemetry?.BatteryPercent ?? 0;
        var estimatedBatteryUse = EstimateBatteryUse(telemetry, estimatedFlightTime);
        var projectedLandingBattery = Math.Max(0, currentBattery - estimatedBatteryUse);
        if (telemetry?.RemainingFlightTimeSeconds is > 0)
        {
            AddCheck(checks, "BATTERY_RESERVE", "Projected battery reserve",
                projectedLandingBattery >= _options.RequiredBatteryReservePercent,
                $"Projected landing battery is {projectedLandingBattery:F1}%.",
                $"Projected landing battery {projectedLandingBattery:F1}% is below the required reserve.",
                projectedLandingBattery, _options.RequiredBatteryReservePercent, "%");
        }
        else
        {
            checks.Add(new PreflightCheck(
                "BATTERY_ENDURANCE_UNAVAILABLE",
                "Battery endurance",
                PreflightCheckSource.Ioc,
                PreflightCheckStatus.Failed,
                "UA telemetry does not provide remaining flight time; IOC cannot estimate mission battery use."));
        }

        double? minimumClearance = null;
        var terrainSampleCount = 0;
        if (dock is not null && mission.Waypoints.Count > 0)
        {
            try
            {
                var route = BuildTerrainRoute(mission, dock);
                var elevations = await terrain.SampleAsync(
                    route.Select(item => item.Position).ToArray(), cancellationToken);
                terrainSampleCount = elevations.Count;
                var clearances = CalculateClearances(
                    route, elevations, _options.ReturnToHomeAltitudeMeters);
                minimumClearance = clearances.Min();
                AddCheck(checks, "TERRAIN_CLEARANCE", "Terrain clearance",
                    minimumClearance + 0.01 >= _options.MinimumTerrainClearanceMeters,
                    $"Minimum terrain clearance is {minimumClearance:F1} m.",
                    $"Minimum terrain clearance {minimumClearance:F1} m is below the configured limit.",
                    minimumClearance, _options.MinimumTerrainClearanceMeters, "m");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Terrain preflight failed for mission {MissionId}.", mission.Id);
                checks.Add(new PreflightCheck(
                    "TERRAIN_UNAVAILABLE",
                    "Terrain data",
                    PreflightCheckSource.Ioc,
                    PreflightCheckStatus.Failed,
                    exception.Message));
            }
        }

        double? minimumObstacleClearance = null;
        var mappedObstacleCount = 0;
        if (dock is not null && mission.Waypoints.Count > 0)
        {
            try
            {
                var obstacleRoute = BuildTerrainRoute(
                    mission, dock, _options.ObstacleSampleSpacingMeters);
                var positions = obstacleRoute.Select(item => item.Position).ToArray();
                var (elevations, obstacleProfile) = await FlightCorridorPreflight.SampleAsync(
                    terrain, obstacles, positions, _options.ObstacleHorizontalBufferMeters, cancellationToken);
                if (obstacleProfile.Samples.Count != obstacleRoute.Count)
                    throw new InvalidOperationException("Obstacle provider returned an incomplete route profile.");

                mappedObstacleCount = obstacleProfile.ObstacleCount;
                var flightHeights = CalculateFlightHeights(
                    obstacleRoute, elevations, _options.ReturnToHomeAltitudeMeters);
                var buildingClearances = obstacleProfile.Samples
                    .Select((sample, index) => new
                    {
                        Sample = sample,
                        Clearance = flightHeights[index] - sample.MaximumEllipsoidHeightMeters!.Value
                    })
                    .Where(item => item.Sample.ObstacleIds.Count > 0)
                    .ToArray();

                if (buildingClearances.Length == 0)
                {
                    AddCheck(checks, "BUILDING_CLEARANCE", "Mapped building clearance", true,
                        "No mapped OSM building intersects the configured flight corridor.",
                        "A mapped building intersects the flight corridor.");
                }
                else
                {
                    minimumObstacleClearance = buildingClearances.Min(item => item.Clearance);
                    AddCheck(checks, "BUILDING_CLEARANCE", "Mapped building clearance",
                        minimumObstacleClearance + 0.01 >= _options.MinimumObstacleClearanceMeters,
                        $"Minimum clearance above mapped buildings is {minimumObstacleClearance:F1} m.",
                        $"Minimum mapped-building clearance {minimumObstacleClearance:F1} m is below the configured limit.",
                        minimumObstacleClearance,
                        _options.MinimumObstacleClearanceMeters,
                        "m");
                }

                checks.Add(new PreflightCheck(
                    "OBSTACLE_COVERAGE_LIMITED",
                    "Obstacle data coverage",
                    PreflightCheckSource.Ioc,
                    PreflightCheckStatus.Warning,
                    "OSM building footprints are advisory and do not guarantee coverage of vegetation, power lines, cranes or temporary obstacles."));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Building obstacle preflight failed for mission {MissionId}.", mission.Id);
                checks.Add(new PreflightCheck(
                    "BUILDING_DATA_UNAVAILABLE",
                    "Mapped building data",
                    PreflightCheckSource.Ioc,
                    PreflightCheckStatus.Failed,
                    exception.Message));
            }
        }

        UaPreflightResult uaResult;
        try
        {
            uaResult = await gateway.CheckPreflightAsync(mission, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "UA preflight failed for mission {MissionId}.", mission.Id);
            uaResult = new UaPreflightResult(PreflightDecision.Rejected, DateTimeOffset.UtcNow, exception.Message);
        }

        checks.Add(new PreflightCheck(
            "UA_PREFLIGHT",
            "UA preflight",
            PreflightCheckSource.Ua,
            uaResult.Decision == PreflightDecision.Accepted
                ? PreflightCheckStatus.Passed
                : PreflightCheckStatus.Failed,
            uaResult.Message ?? $"UA returned {uaResult.Decision}."));

        var decision = checks.Any(item => item.Status == PreflightCheckStatus.Failed)
            ? PreflightDecision.Rejected
            : PreflightDecision.Accepted;
        return new MissionPreflightAssessment(
            Guid.NewGuid(),
            mission.VehicleId,
            mission.Id,
            mission.Version,
            decision,
            now,
            now.AddSeconds(_options.AssessmentValiditySeconds),
            mission.EstimatedDistanceMeters,
            estimatedFlightTime,
            currentBattery,
            estimatedBatteryUse,
            projectedLandingBattery,
            _options.RequiredBatteryReservePercent,
            minimumClearance,
            terrainSampleCount,
            minimumObstacleClearance,
            mappedObstacleCount,
            checks,
            uaResult);
    }

    private double EstimateBatteryUse(VehicleTelemetry? telemetry, int estimatedFlightTimeSeconds)
    {
        if (telemetry?.RemainingFlightTimeSeconds is not > 0 || telemetry.BatteryPercent <= 0) return 0;
        return Math.Clamp(
            telemetry.BatteryPercent * estimatedFlightTimeSeconds / telemetry.RemainingFlightTimeSeconds.Value,
            0,
            100);
    }

    private int EstimateFlightTimeSeconds(MissionDefinition mission, DockSummary dock)
    {
        var seconds = (double)_options.TakeoffAndLandingAllowanceSeconds;
        var current = new GeoCoordinate(dock.Latitude, dock.Longitude);
        var altitude = Math.Max(_options.TakeoffAltitudeMeters,
            dock.EllipsoidHeightMeters + _options.MinimumTerrainClearanceMeters);
        var climbSpeed = Math.Max(_options.ClimbSpeedMetersPerSecond, 0.1);
        var descentSpeed = Math.Max(_options.DescentSpeedMetersPerSecond, 0.1);
        seconds += Math.Abs(altitude - dock.EllipsoidHeightMeters) / climbSpeed;
        foreach (var waypoint in mission.Waypoints.OrderBy(item => item.Sequence))
        {
            var target = new GeoCoordinate(waypoint.Latitude, waypoint.Longitude);
            var horizontalSeconds = HaversineMeters(current, target) / Math.Max(waypoint.SpeedMetersPerSecond, 1);
            var verticalSeconds = Math.Abs(waypoint.AltitudeMeters - altitude) /
                (waypoint.AltitudeMeters >= altitude ? climbSpeed : descentSpeed);
            seconds += Math.Max(horizontalSeconds, verticalSeconds);
            seconds += waypoint.HoldSeconds;
            current = target;
            altitude = waypoint.AltitudeMeters;
        }

        var home = new GeoCoordinate(dock.Latitude, dock.Longitude);
        var returnAltitude = Math.Max(altitude, Math.Max(_options.ReturnToHomeAltitudeMeters,
            dock.EllipsoidHeightMeters + _options.MinimumTerrainClearanceMeters));
        seconds += (returnAltitude - altitude) / climbSpeed;
        seconds += HaversineMeters(current, home) /
            Math.Max(_options.ReturnToHomeSpeedMetersPerSecond, 1);
        seconds += Math.Abs(returnAltitude - dock.EllipsoidHeightMeters) / descentSpeed;
        return (int)Math.Ceiling(seconds);
    }

    private IReadOnlyList<RouteSample> BuildTerrainRoute(
        MissionDefinition mission,
        DockSummary dock,
        double? requestedSpacingMeters = null)
    {
        var nodes = new List<RouteNode>
        {
            new(new GeoCoordinate(dock.Latitude, dock.Longitude),
                Math.Max(_options.TakeoffAltitudeMeters, dock.EllipsoidHeightMeters + _options.MinimumTerrainClearanceMeters), AltitudeReference.Wgs84Ellipsoid, true)
        };
        nodes.AddRange(mission.Waypoints.Select(item => new RouteNode(
            new GeoCoordinate(item.Latitude, item.Longitude),
            item.AltitudeMeters,
            item.AltitudeReference,
            false)));
        nodes.Add(new RouteNode(
            new GeoCoordinate(dock.Latitude, dock.Longitude),
            _options.ReturnToHomeAltitudeMeters,
            AltitudeReference.Wgs84Ellipsoid,
            true));

        var spacing = Math.Max(requestedSpacingMeters ?? _options.TerrainSampleSpacingMeters, 1);
        var routeDistance = nodes.Zip(nodes.Skip(1), (start, end) =>
            HaversineMeters(start.Position, end.Position)).Sum();
        if (routeDistance / spacing + 1 > _options.MaximumTerrainSamples)
            spacing = routeDistance / Math.Max(_options.MaximumTerrainSamples - 1, 1);

        var samples = new List<RouteSample>();
        for (var segment = 0; segment < nodes.Count - 1; segment++)
        {
            var start = nodes[segment];
            var end = nodes[segment + 1];
            var distance = HaversineMeters(start.Position, end.Position);
            var steps = Math.Max(1, (int)Math.Ceiling(distance / spacing));
            for (var step = 0; step <= steps; step++)
            {
                if (segment > 0 && step == 0) continue;
                var fraction = step / (double)steps;
                samples.Add(new RouteSample(
                    Interpolate(start.Position, end.Position, fraction),
                    start,
                    end,
                    fraction));
            }
        }

        return samples;
    }

    private static IReadOnlyList<double> CalculateClearances(
        IReadOnlyList<RouteSample> route,
        IReadOnlyList<TerrainElevationSample> elevations,
        double returnToHomeAltitudeMeters)
    {
        var flightHeights = CalculateFlightHeights(route, elevations, returnToHomeAltitudeMeters);
        return flightHeights
            .Select((height, index) => height - elevations[index].EllipsoidHeightMeters)
            .ToArray();
    }

    private static IReadOnlyList<double> CalculateFlightHeights(
        IReadOnlyList<RouteSample> route,
        IReadOnlyList<TerrainElevationSample> elevations,
        double returnToHomeAltitudeMeters)
    {
        if (route.Count != elevations.Count)
            throw new InvalidOperationException("Terrain provider returned an incomplete route profile.");

        var flightHeights = new double[route.Count];
        for (var index = 0; index < route.Count; index++)
        {
            var sample = route[index];
            if (sample.Start.Reference != AltitudeReference.Wgs84Ellipsoid || sample.End.Reference != AltitudeReference.Wgs84Ellipsoid)
                throw new InvalidOperationException("Mission preflight requires absolute WGS84 ellipsoid heights.");
            var startHeight = sample.Start.AltitudeMeters;
            var endHeight = sample.End.AltitudeMeters;
            if (!AltitudeDatum.IsValid(startHeight) || !AltitudeDatum.IsValid(endHeight))
                throw new InvalidOperationException("Mission exceeds the simulator absolute altitude envelope.");
            if (sample.End.IsHome)
                startHeight = endHeight = Math.Max(startHeight, returnToHomeAltitudeMeters);
            flightHeights[index] = Lerp(startHeight, endHeight, sample.Fraction);
        }

        return flightHeights;
    }

    private static void AddCheck(
        ICollection<PreflightCheck> checks,
        string code,
        string name,
        bool passed,
        string passedMessage,
        string failedMessage,
        double? actual = null,
        double? required = null,
        string? unit = null) =>
        checks.Add(new PreflightCheck(
            code,
            name,
            PreflightCheckSource.Ioc,
            passed ? PreflightCheckStatus.Passed : PreflightCheckStatus.Failed,
            passed ? passedMessage : failedMessage,
            actual,
            required,
            unit));

    private static GeoCoordinate Interpolate(GeoCoordinate start, GeoCoordinate end, double fraction) =>
        new(
            Lerp(start.Latitude, end.Latitude, fraction),
            Lerp(start.Longitude, end.Longitude, fraction));

    private static double HaversineMeters(GeoCoordinate start, GeoCoordinate end)
    {
        const double earthRadius = 6_371_000;
        var latitudeDelta = DegreesToRadians(end.Latitude - start.Latitude);
        var longitudeDelta = DegreesToRadians(end.Longitude - start.Longitude);
        var latitude1 = DegreesToRadians(start.Latitude);
        var latitude2 = DegreesToRadians(end.Latitude);
        var a = Math.Sin(latitudeDelta / 2) * Math.Sin(latitudeDelta / 2) +
            Math.Cos(latitude1) * Math.Cos(latitude2) *
            Math.Sin(longitudeDelta / 2) * Math.Sin(longitudeDelta / 2);
        return earthRadius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
    private static double Lerp(double start, double end, double fraction) => start + (end - start) * fraction;

    private sealed record RouteNode(
        GeoCoordinate Position,
        double AltitudeMeters,
        AltitudeReference Reference,
        bool IsHome);

    private sealed record RouteSample(
        GeoCoordinate Position,
        RouteNode Start,
        RouteNode End,
        double Fraction);
}
