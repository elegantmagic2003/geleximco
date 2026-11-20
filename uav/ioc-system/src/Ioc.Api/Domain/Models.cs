namespace Ioc.Api.Domain;

public enum VehicleFlightState
{
    Standby,
    Armed,
    TakingOff,
    Mission,
    Holding,
    Returning,
    Landing,
    Docked,
    Charging,
    Fault
}

public enum AltitudeReference
{
    // Legacy tags are retained solely to identify and migrate persisted historical data.
    RelativeToHome,
    RelativeToTerrain,
    MeanSeaLevel,
    Wgs84Ellipsoid
}

public enum CommandStatus
{
    Created,
    Accepted,
    Executing,
    Completed,
    Cancelled,
    Rejected,
    Failed,
    Unknown
}

public enum DockOperationalState
{
    Offline,
    Idle,
    Preparing,
    ReadyForTakeoff,
    WaitingForReturn,
    Recovering,
    Charging,
    Fault
}

public enum DeviceHealthState
{
    Healthy,
    Warning,
    Critical,
    Unknown
}

public enum DeviceAvailabilityState
{
    Unknown,
    Available,
    Busy,
    Maintenance,
    Disabled
}

public enum ConnectivityState
{
    Unknown,
    Connected,
    Degraded,
    Disconnected
}

public enum ControlAuthority
{
    Unknown,
    Autopilot,
    LocalController,
    Ioc,
    Failsafe
}

public enum DockDoorState
{
    Unknown,
    Closed,
    Opening,
    Open,
    Closing,
    Jammed
}

public enum DockChargingState
{
    Unknown,
    Idle,
    Connecting,
    Charging,
    Completed,
    Fault
}

public enum DockPowerState
{
    Unknown,
    Grid,
    Backup,
    Offline,
    Fault
}

public enum DockVehiclePositionState
{
    Unknown,
    Empty,
    Landing,
    Aligned,
    Misaligned
}

public sealed record VehicleSummary(
    string Id,
    string DisplayName,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    bool Online,
    DeviceHealthState Health,
    DeviceAvailabilityState Availability,
    VehicleFlightState FlightState,
    double BatteryPercent,
    int LinkQualityPercent,
    DateTimeOffset LastSeenAt,
    string HomeDockId);

public sealed record DockSummary(
    string Id,
    string DisplayName,
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    bool Online,
    DeviceHealthState Health,
    DockOperationalState State,
    DateTimeOffset LastSeenAt,
    double Latitude,
    double Longitude,
    double EllipsoidHeightMeters,
    string PairedVehicleId,
    string? OccupiedVehicleId);

public sealed record LandingTarget(double Latitude, double Longitude, double AltitudeMeters, string Source);

public sealed record VehicleTelemetry
{
    public required string VehicleId { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required VehicleFlightState FlightState { get; init; }
    public required bool Armed { get; init; }
    public required bool InAir { get; init; }
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
    public required double AltitudeMeters { get; init; }
    public AltitudeReference AltitudeReference { get; init; } = AltitudeReference.Wgs84Ellipsoid;
    public double? EllipsoidHeightMeters { get; init; }
    public double? AmslAltitudeMeters { get; init; }
    public double? TerrainElevationMeters { get; init; }
    public double? TerrainClearanceMeters { get; init; }
    public LandingTarget? LandingTarget { get; init; }
    public double? VerticalSpeedMetersPerSecond { get; init; }
    public double? PitchDegrees { get; init; }
    public double? RollDegrees { get; init; }
    public double? HorizontalAccuracyMeters { get; init; }
    public double? VerticalAccuracyMeters { get; init; }
    public required double GroundSpeedMetersPerSecond { get; init; }
    public required double HeadingDegrees { get; init; }
    public required double BatteryPercent { get; init; }
    public double? BatteryVoltage { get; init; }
    public double? BatteryCurrent { get; init; }
    public IReadOnlyList<double>? BatteryCellVoltages { get; init; }
    public int? RemainingFlightTimeSeconds { get; init; }
    public double? DistanceToHomeMeters { get; init; }
    public int? EstimatedTimeToHomeSeconds { get; init; }
    public required string RtkStatus { get; init; }
    public required int SatelliteCount { get; init; }
    public required int LinkQualityPercent { get; init; }
    public required ConnectivityState ControlLinkState { get; init; }
    public required ConnectivityState DataLinkState { get; init; }
    public required DeviceHealthState FlightControllerHealth { get; init; }
    public required DeviceHealthState MotorHealth { get; init; }
    public required ControlAuthority ControlAuthority { get; init; }
    public required bool FailsafeActive { get; init; }
    public string? FailsafeReason { get; init; }
    public Guid? ActiveMissionExecutionId { get; init; }
    public int? CurrentWaypointSequence { get; init; }
    public double? MissionProgressPercent { get; init; }
    public required string HomeDockId { get; init; }
}

public sealed record DockTelemetry
{
    public required string DockId { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required DockOperationalState State { get; init; }
    public required DockDoorState DoorState { get; init; }
    public required DockChargingState ChargingState { get; init; }
    public required DockPowerState PowerState { get; init; }
    public required ConnectivityState NetworkState { get; init; }
    public required DeviceHealthState ControllerHealth { get; init; }
    public required DockVehiclePositionState VehiclePositionState { get; init; }
    public double? InputVoltage { get; init; }
    public double? BackupBatteryPercent { get; init; }
    public double? ChargingVoltage { get; init; }
    public double? ChargingCurrent { get; init; }
    public required bool PadClear { get; init; }
    public required bool WeatherSafe { get; init; }
    public required double InternalTemperatureCelsius { get; init; }
    public required double InternalHumidityPercent { get; init; }
    public required double WindSpeedMetersPerSecond { get; init; }
    public required bool Raining { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public string? OccupiedVehicleId { get; init; }
}

public sealed record CreateCommandRequest(string Type, string? IdempotencyKey);

public sealed record AvailableCommand(
    string Type,
    string DisplayName,
    bool RequiresConfirmation);

public sealed record VehicleCommand(
    Guid Id,
    string VehicleId,
    string Type,
    string IdempotencyKey,
    CommandStatus Status,
    Guid? MissionExecutionId,
    string? Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

