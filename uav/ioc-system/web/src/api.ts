import type {
  AvailableCommand,
  DockSummary,
  DockTelemetry,
  MissionDefinition,
  MissionExecution,
  MissionValidationResult,
  SaveMissionDefinitionRequest,
  StartMissionResult,
  SaveTrafficAlertRequest,
  TrafficAlert,
  TrafficAlertStatus,
  TrafficAlertType,
  AlertSeverity,
  VehicleCommand,
  VehicleSummary,
  VehicleTelemetry,
} from "./types";

async function readJson<T>(response: Response): Promise<T> {
  if (!response.ok) {
    const body = await response.text();
    throw new Error(body || `HTTP ${response.status}`);
  }
  return response.json() as Promise<T>;
}

export async function getVehicles(): Promise<VehicleSummary[]> {
  return readJson(await fetch("/api/vehicles"));
}

export async function getDocks(): Promise<DockSummary[]> {
  return readJson(await fetch("/api/docks"));
}

export async function getTelemetry(vehicleId: string): Promise<VehicleTelemetry> {
  return readJson(await fetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/telemetry`));
}

export async function getDockTelemetry(dockId: string): Promise<DockTelemetry> {
  return readJson(await fetch(`/api/docks/${encodeURIComponent(dockId)}/telemetry`));
}

export async function getCommands(vehicleId?: string): Promise<VehicleCommand[]> {
  const query = vehicleId ? `?vehicleId=${encodeURIComponent(vehicleId)}` : "";
  return readJson(await fetch(`/api/commands${query}`));
}

export async function getAvailableCommands(vehicleId: string): Promise<AvailableCommand[]> {
  return readJson(
    await fetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/commands/available`),
  );
}

export async function sendCommand(vehicleId: string, type: string): Promise<VehicleCommand> {
  return readJson(
    await fetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/commands`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        type,
        idempotencyKey: `${vehicleId}-${type.toLowerCase()}-${crypto.randomUUID()}`,
      }),
    }),
  );
}

export async function getMissions(vehicleId?: string): Promise<MissionDefinition[]> {
  const query = vehicleId ? `?vehicleId=${encodeURIComponent(vehicleId)}` : "";
  return readJson(await fetch(`/api/missions${query}`));
}

export async function validateMission(request: SaveMissionDefinitionRequest): Promise<MissionValidationResult> {
  return readJson(await fetch("/api/missions/validate", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function createMission(request: SaveMissionDefinitionRequest): Promise<MissionDefinition> {
  return readJson(await fetch("/api/missions", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function updateMission(missionId: string, request: SaveMissionDefinitionRequest): Promise<MissionDefinition> {
  return readJson(await fetch(`/api/missions/${encodeURIComponent(missionId)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function setActiveMission(missionId: string): Promise<MissionDefinition> {
  return readJson(await fetch(`/api/missions/${encodeURIComponent(missionId)}/set-active`, {
    method: "POST",
  }));
}

export async function getActiveMission(vehicleId: string): Promise<MissionDefinition | null> {
  const response = await fetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/active-mission`);
  if (response.status === 204) return null;
  return readJson(response);
}

export async function getMissionExecutions(vehicleId?: string): Promise<MissionExecution[]> {
  const query = vehicleId ? `?vehicleId=${encodeURIComponent(vehicleId)}` : "";
  return readJson(await fetch(`/api/mission-executions${query}`));
}

export async function getActiveMissionExecution(vehicleId: string): Promise<MissionExecution | null> {
  const response = await fetch(
    `/api/vehicles/${encodeURIComponent(vehicleId)}/active-mission-execution`,
  );
  if (response.status === 204) return null;
  return readJson(response);
}

export async function startMission(vehicleId: string): Promise<StartMissionResult> {
  return readJson(await fetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/missions/start`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ idempotencyKey: `${vehicleId}-start-mission-${crypto.randomUUID()}` }),
  }));
}

export async function getTrafficAlerts(filters?: {
  status?: TrafficAlertStatus;
  type?: TrafficAlertType;
  severity?: AlertSeverity;
}): Promise<TrafficAlert[]> {
  const query = new URLSearchParams();
  if (filters?.status) query.set("status", filters.status);
  if (filters?.type) query.set("type", filters.type);
  if (filters?.severity) query.set("severity", filters.severity);
  const suffix = query.size > 0 ? `?${query.toString()}` : "";
  return readJson(await fetch(`/api/traffic-alerts${suffix}`));
}

export async function createTrafficAlert(request: SaveTrafficAlertRequest): Promise<TrafficAlert> {
  return readJson(await fetch("/api/traffic-alerts", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function updateTrafficAlert(
  alertId: string,
  request: SaveTrafficAlertRequest,
): Promise<TrafficAlert> {
  return readJson(await fetch(`/api/traffic-alerts/${encodeURIComponent(alertId)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function changeTrafficAlertStatus(
  alertId: string,
  status: TrafficAlertStatus,
): Promise<TrafficAlert> {
  return readJson(await fetch(`/api/traffic-alerts/${encodeURIComponent(alertId)}/status`, {
    method: "PATCH",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ status }),
  }));
}
