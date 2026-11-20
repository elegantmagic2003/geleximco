export type FlightState =
  | "Standby"
  | "Armed"
  | "TakingOff"
  | "Mission"
  | "Holding"
  | "Returning"
  | "Landing"
  | "Docked"
  | "Charging"
  | "Fault";

export type AltitudeReference = "Wgs84Ellipsoid";

export type CommandStatus =
  | "Created"
  | "Accepted"
  | "Executing"
  | "Completed"
  | "Cancelled"
  | "Rejected"
  | "Failed"
  | "Unknown";

export type DeviceHealth = "Healthy" | "Warning" | "Critical" | "Unknown";

export type DeviceAvailability = "Unknown" | "Available" | "Busy" | "Maintenance" | "Disabled";

export type ConnectivityState = "Unknown" | "Connected" | "Degraded" | "Disconnected";

export type ControlAuthority = "Unknown" | "Autopilot" | "LocalController" | "Ioc" | "Failsafe";

export type DockState =
  | "Offline"
  | "Idle"
  | "Preparing"
  | "ReadyForTakeoff"
  | "WaitingForReturn"
  | "Recovering"
  | "Charging"
  | "Fault";

export type DockDoorState = "Unknown" | "Closed" | "Opening" | "Open" | "Closing" | "Jammed";
export type DockChargingState = "Unknown" | "Idle" | "Connecting" | "Charging" | "Completed" | "Fault";
export type DockPowerState = "Unknown" | "Grid" | "Backup" | "Offline" | "Fault";
export type DockVehiclePositionState = "Unknown" | "Empty" | "Landing" | "Aligned" | "Misaligned";

export interface VehicleSummary {
  id: string;
  displayName: string;
  model: string;
  serialNumber: string;
  firmwareVersion: string;
  online: boolean;
  health: DeviceHealth;
  availability: DeviceAvailability;
  flightState: FlightState;
  batteryPercent: number;
  linkQualityPercent: number;
  lastSeenAt: string;
  homeDockId: string;
}

export interface DockSummary {
  id: string;
  displayName: string;
  model: string;
  serialNumber: string;
  firmwareVersion: string;
  online: boolean;
  health: DeviceHealth;
  state: DockState;
  lastSeenAt: string;
  latitude: number;
  longitude: number;
  ellipsoidHeightMeters: number;
  pairedVehicleId: string;
  occupiedVehicleId?: string;
}

export interface LandingTarget {
  latitude: number;
  longitude: number;
  altitudeMeters: number;
  source: string;
}

export interface VehicleTelemetry {
  vehicleId: string;
  timestamp: string;
  flightState: FlightState;
  armed: boolean;
  inAir: boolean;
  latitude: number;
  longitude: number;
  altitudeMeters: number;
  altitudeReference: AltitudeReference;
  ellipsoidHeightMeters?: number;
  amslAltitudeMeters?: number;
  terrainElevationMeters?: number;
  terrainClearanceMeters?: number;
  landingTarget?: LandingTarget | null;
  verticalSpeedMetersPerSecond?: number;
  pitchDegrees?: number;
  rollDegrees?: number;
  horizontalAccuracyMeters?: number;
  verticalAccuracyMeters?: number;
  groundSpeedMetersPerSecond: number;
  headingDegrees: number;
  batteryPercent: number;
  batteryVoltage?: number;
  batteryCurrent?: number;
  batteryCellVoltages?: number[];
  remainingFlightTimeSeconds?: number;
  distanceToHomeMeters?: number;
  estimatedTimeToHomeSeconds?: number;
  rtkStatus: string;
  satelliteCount: number;
  linkQualityPercent: number;
  controlLinkState: ConnectivityState;
  dataLinkState: ConnectivityState;
  flightControllerHealth: DeviceHealth;
  motorHealth: DeviceHealth;
  controlAuthority: ControlAuthority;
  failsafeActive: boolean;
  failsafeReason?: string;
  activeMissionExecutionId?: string;
  currentWaypointSequence?: number;
  missionProgressPercent?: number;
  homeDockId: string;
}

export interface DockTelemetry {
  dockId: string;
  timestamp: string;
  state: DockState;
  doorState: DockDoorState;
  chargingState: DockChargingState;
  powerState: DockPowerState;
  networkState: ConnectivityState;
  controllerHealth: DeviceHealth;
  vehiclePositionState: DockVehiclePositionState;
  inputVoltage?: number;
  backupBatteryPercent?: number;
  chargingVoltage?: number;
  chargingCurrent?: number;
  padClear: boolean;
  weatherSafe: boolean;
  internalTemperatureCelsius: number;
  internalHumidityPercent: number;
  windSpeedMetersPerSecond: number;
  raining: boolean;
  errorCode?: string;
  errorMessage?: string;
  occupiedVehicleId?: string;
}

export interface AvailableCommand {
  type: string;
  displayName: string;
  requiresConfirmation: boolean;
}

export interface VehicleCommand {
  id: string;
  vehicleId: string;
  type: string;
  idempotencyKey: string;
  status: CommandStatus;
  missionExecutionId?: string;
  message?: string;
  createdAt: string;
  updatedAt: string;
}

export type MissionDefinitionStatus =
  | "Draft"
  | "Active"
  | "Inactive"
  | "Deleted";

export type MissionType = "Patrol" | "IncidentResponse";

export type MissionExecutionStatus =
  | "Created"
  | "Uploading"
  | "Ready"
  | "Starting"
  | "Executing"
  | "Paused"
  | "Aborting"
  | "Returning"
  | "Landing"
  | "Completed"
  | "Cancelled"
  | "Failed"
  | "Aborted";

export interface MissionWaypointInput {
  latitude: number;
  longitude: number;
  altitudeMeters: number;
  altitudeReference: AltitudeReference;
  speedMetersPerSecond: number;
  holdSeconds: number;
}

export interface MissionWaypoint extends MissionWaypointInput {
  id: string;
  sequence: number;
}

export interface SaveMissionDefinitionRequest {
  name: string;
  vehicleId: string;
  type: MissionType;
  waypoints: MissionWaypointInput[];
}

export interface MissionDefinition {
  id: string;
  name: string;
  vehicleId: string;
  homeDockId: string;
  type: MissionType;
  version: number;
  status: MissionDefinitionStatus;
  waypoints: MissionWaypoint[];
  estimatedDistanceMeters: number;
  estimatedDurationSeconds: number;
  createdAt: string;
  updatedAt: string;
}

export interface MissionExecution {
  livePlan?: ExecutionRouteState;
  id: string;
  missionDefinitionId: string;
  missionDefinitionVersion: number;
  type: MissionType;
  vehicleId: string;
  homeDockId: string;
  waypointSnapshot: MissionWaypoint[];
  status: MissionExecutionStatus;
  commandId?: string;
  currentWaypointSequence?: number;
  progressPercent: number;
  createdAt: string;
  updatedAt: string;
  startedAt?: string;
  completedAt?: string;
  failureCode?: string;
  failureMessage?: string;
}

export interface ExecutionRouteState {
  revision: number;
  waypoints: MissionWaypoint[];
  completedWaypointIds: string[];
  currentWaypointId?: string;
  phase: string;
  observedSeconds: number;
  changes: { revision: number; idempotencyKey: string; appliedAt: string; waypoints: MissionWaypoint[] }[];
}

export interface StartMissionResult {
  execution: MissionExecution;
  command: VehicleCommand;
  preflight?: MissionPreflightAssessment;
}

export type PreflightDecision = "Accepted" | "Rejected";
export type PreflightCheckSource = "Ioc" | "Ua";
export type PreflightCheckStatus = "Passed" | "Warning" | "Failed";

export interface PreflightCheck {
  code: string;
  name: string;
  source: PreflightCheckSource;
  status: PreflightCheckStatus;
  message: string;
  actualValue?: number;
  requiredValue?: number;
  unit?: string;
}

export interface UaPreflightResult {
  decision: PreflightDecision;
  checkedAt: string;
  message?: string;
}

export interface MissionPreflightAssessment {
  id: string;
  vehicleId: string;
  missionDefinitionId: string;
  missionDefinitionVersion: number;
  decision: PreflightDecision;
  checkedAt: string;
  expiresAt: string;
  estimatedDistanceMeters: number;
  estimatedFlightTimeSeconds: number;
  currentBatteryPercent: number;
  estimatedBatteryUsePercent: number;
  projectedLandingBatteryPercent: number;
  requiredReserveBatteryPercent: number;
  minimumTerrainClearanceMeters?: number;
  terrainSampleCount: number;
  minimumObstacleClearanceMeters?: number;
  mappedObstacleCount: number;
  checks: PreflightCheck[];
  uaResult: UaPreflightResult;
}

export type TrafficAlertType =
  | "Unknown"
  | "Accident"
  | "Congestion"
  | "StoppedVehicle"
  | "WrongWayVehicle"
  | "Obstacle"
  | "LostCargo"
  | "FireOrSmoke"
  | "Pedestrian"
  | "RoadDamage"
  | "WeatherHazard"
  | "Other";

export type AlertSeverity = "Low" | "Medium" | "High" | "Critical";

export type TrafficAlertStatus =
  | "New"
  | "Acknowledged"
  | "Investigating"
  | "Resolved"
  | "Dismissed";

export type AlertSourceType = "Manual" | "FixedCamera" | "Uav" | "ExternalSystem" | "EdgeAi";

export interface TrafficAlert {
  id: string;
  code: string;
  title: string;
  description?: string;
  type: TrafficAlertType;
  severity: AlertSeverity;
  status: TrafficAlertStatus;
  latitude: number;
  longitude: number;
  roadSegment?: string;
  direction?: string;
  lane?: string;
  kilometerMarker?: string;
  sourceType: AlertSourceType;
  sourceId?: string;
  detectedAt: string;
  createdAt: string;
  updatedAt: string;
  resolvedAt?: string;
}

export interface SaveTrafficAlertRequest {
  title: string;
  description?: string;
  type: TrafficAlertType;
  severity: AlertSeverity;
  latitude: number;
  longitude: number;
  roadSegment?: string;
  direction?: string;
  lane?: string;
  kilometerMarker?: string;
  sourceType: AlertSourceType;
  sourceId?: string;
  detectedAt: string;
}

export interface MissionValidationResult {
  isValid: boolean;
  errors: string[];
  estimatedDistanceMeters: number;
  estimatedDurationSeconds: number;
}

export interface StoredBuildingCollection {
  type: "FeatureCollection";
  complete: boolean;
  stale: boolean;
  syncedAt: string | null;
  failedTiles: number;
  features: Array<{
    type: "Feature";
    id: string;
    properties: { height: number; ground: number; roof: number; estimated: boolean };
    geometry: { type: "MultiPolygon"; coordinates: number[][][][] };
  }>;
}
