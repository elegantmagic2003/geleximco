using Ioc.Api.Domain;

namespace Ioc.Api.Persistence;

internal static class SimulatorSeedData
{
    public static IReadOnlyCollection<VehicleTelemetry> Vehicles(DateTimeOffset now) =>
    [
        Vehicle("Q20N-01", "Q20-DOCK-01", now, VehicleFlightState.Docked,
            20.99120, 105.86140, 96, 94, "FIXED", 19),
        Vehicle("Q20N-02", "Q20-DOCK-02", now, VehicleFlightState.Charging,
            20.99450, 105.86600, 67, 88, "FIXED", 18),
        Vehicle("Q20N-03", "Q20-DOCK-03", now, VehicleFlightState.Charging,
            20.98831, 105.85472, 41, 86, "FIXED", 17),
        Vehicle("Q20N-04", "Q20-DOCK-04", now.AddMinutes(-18), VehicleFlightState.Fault,
            20.98390, 105.84810, 12, 0, "NONE", 0)
    ];

    public static IReadOnlyCollection<DockTelemetry> Docks(DateTimeOffset now) =>
    [
        Dock("Q20-DOCK-01", now, DockOperationalState.ReadyForTakeoff,
            DockDoorState.Closed, DockChargingState.Completed, 24.5, 58, 2.1, "Q20N-01"),
        Dock("Q20-DOCK-02", now, DockOperationalState.Charging,
            DockDoorState.Closed, DockChargingState.Charging, 25.2, 61, 3.4, "Q20N-02"),
        Dock("Q20-DOCK-03", now, DockOperationalState.Charging,
            DockDoorState.Closed, DockChargingState.Charging, 25.0, 60, 2.8, "Q20N-03"),
        Dock("Q20-DOCK-04", now.AddMinutes(-18), DockOperationalState.Fault,
            DockDoorState.Jammed, DockChargingState.Fault, 31.8, 72, 0, "Q20N-04")
    ];

    private static VehicleTelemetry Vehicle(
        string vehicleId,
        string homeDockId,
        DateTimeOffset timestamp,
        VehicleFlightState flightState,
        double latitude,
        double longitude,
        double batteryPercent,
        int linkQualityPercent,
        string rtkStatus,
        int satelliteCount)
    {
        var online = flightState != VehicleFlightState.Fault;
        var health = online ? DeviceHealthState.Healthy : DeviceHealthState.Critical;
        return new VehicleTelemetry
        {
            VehicleId = vehicleId,
            Timestamp = timestamp,
            FlightState = flightState,
            Armed = false,
            InAir = false,
            Latitude = latitude,
            Longitude = longitude,
            AltitudeMeters = 0,
            AltitudeReference = AltitudeReference.Wgs84Ellipsoid,
            EllipsoidHeightMeters = 0,
            AmslAltitudeMeters = null,
            TerrainElevationMeters = 0,
            TerrainClearanceMeters = 0,
            VerticalSpeedMetersPerSecond = 0,
            PitchDegrees = 0,
            RollDegrees = 0,
            HorizontalAccuracyMeters = online ? 0.05 : null,
            VerticalAccuracyMeters = online ? 0.08 : null,
            GroundSpeedMetersPerSecond = 0,
            HeadingDegrees = 0,
            BatteryPercent = batteryPercent,
            BatteryVoltage = null,
            BatteryCurrent = null,
            BatteryCellVoltages = null,
            RemainingFlightTimeSeconds = online ? Math.Max(0, (int)(batteryPercent * 12)) : null,
            DistanceToHomeMeters = 0,
            EstimatedTimeToHomeSeconds = 0,
            RtkStatus = rtkStatus,
            SatelliteCount = satelliteCount,
            LinkQualityPercent = linkQualityPercent,
            ControlLinkState = online ? ConnectivityState.Connected : ConnectivityState.Disconnected,
            DataLinkState = online ? ConnectivityState.Connected : ConnectivityState.Disconnected,
            FlightControllerHealth = health,
            MotorHealth = health,
            ControlAuthority = online ? ControlAuthority.Autopilot : ControlAuthority.Unknown,
            FailsafeActive = false,
            FailsafeReason = null,
            ActiveMissionExecutionId = null,
            CurrentWaypointSequence = null,
            MissionProgressPercent = null,
            HomeDockId = homeDockId
        };
    }

    private static DockTelemetry Dock(
        string dockId,
        DateTimeOffset timestamp,
        DockOperationalState state,
        DockDoorState doorState,
        DockChargingState chargingState,
        double temperature,
        double humidity,
        double windSpeed,
        string? occupiedVehicleId)
    {
        var faulted = state == DockOperationalState.Fault;
        return new DockTelemetry
        {
            DockId = dockId,
            Timestamp = timestamp,
            State = state,
            DoorState = doorState,
            ChargingState = chargingState,
            PowerState = faulted ? DockPowerState.Fault : DockPowerState.Grid,
            NetworkState = faulted ? ConnectivityState.Disconnected : ConnectivityState.Connected,
            ControllerHealth = faulted ? DeviceHealthState.Critical : DeviceHealthState.Healthy,
            VehiclePositionState = occupiedVehicleId is null
                ? DockVehiclePositionState.Empty
                : DockVehiclePositionState.Aligned,
            InputVoltage = faulted ? null : 220,
            BackupBatteryPercent = null,
            ChargingVoltage = chargingState == DockChargingState.Charging ? 52 : null,
            ChargingCurrent = chargingState == DockChargingState.Charging ? 8.5 : null,
            PadClear = !faulted,
            WeatherSafe = true,
            InternalTemperatureCelsius = temperature,
            InternalHumidityPercent = humidity,
            WindSpeedMetersPerSecond = windSpeed,
            Raining = false,
            ErrorCode = faulted ? "DOCK_SIM_FAULT" : null,
            ErrorMessage = faulted ? "Simulated Dock fault." : null,
            OccupiedVehicleId = occupiedVehicleId
        };
    }
}
