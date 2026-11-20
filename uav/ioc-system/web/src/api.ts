import { apiFetch } from "./lib/apiFetch";
import type {
  AvailableCommand,
  DockSummary,
  DockTelemetry,
  MissionDefinition,
  MissionExecution,
  MissionPreflightAssessment,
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
  StoredBuildingCollection,
} from "./types";

export async function getStoredBuildings(signal?: AbortSignal): Promise<StoredBuildingCollection> {
  return readJson(await apiFetch("/api/gis/buildings", { signal }));
}

export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
    public readonly details?: unknown,
  ) {
    super(message);
  }
}

export async function readJson<T>(response: Response): Promise<T> {
  if (!response.ok) {
    const body = await response.text();
    let details: unknown;
    try {
      details = body ? JSON.parse(body) : undefined;
    } catch {
      details = undefined;
    }
    const message = details && typeof details === "object" && "error" in details
      ? String((details as { error: unknown }).error)
      : details && typeof details === "object" && "detail" in details
        ? String((details as { detail: unknown }).detail)
        : body || `HTTP ${response.status}`;
    const traceId = details && typeof details === "object" && "traceId" in details && typeof details.traceId === "string" ? details.traceId : undefined;
    throw new ApiError(traceId ? `${message} · Mã tra log: ${traceId}` : message, response.status, details);
  }
  return response.json() as Promise<T>;
}

export async function runMissionPreflight(vehicleId: string): Promise<MissionPreflightAssessment> {
  return readJson(await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/missions/preflight`, {
    method: "POST",
  }));
}

export async function getVehicles(): Promise<VehicleSummary[]> {
  return readJson(await apiFetch("/api/vehicles"));
}

export async function getDocks(): Promise<DockSummary[]> {
  return readJson(await apiFetch("/api/docks"));
}

export async function getTelemetry(vehicleId: string): Promise<VehicleTelemetry> {
  return readJson(await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/telemetry`));
}

export async function getDockTelemetry(dockId: string): Promise<DockTelemetry> {
  return readJson(await apiFetch(`/api/docks/${encodeURIComponent(dockId)}/telemetry`));
}

export async function getCommands(vehicleId?: string): Promise<VehicleCommand[]> {
  const query = vehicleId ? `?vehicleId=${encodeURIComponent(vehicleId)}` : "";
  return readJson(await apiFetch(`/api/commands${query}`));
}

export async function getAvailableCommands(vehicleId: string): Promise<AvailableCommand[]> {
  return readJson(
    await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/commands/available`),
  );
}

export async function sendCommand(vehicleId: string, type: string): Promise<VehicleCommand> {
  return readJson(
    await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/commands`, {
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
  return readJson(await apiFetch(`/api/missions${query}`));
}

export async function deleteMission(id: string): Promise<void> {
  const response = await apiFetch(`/api/missions/${encodeURIComponent(id)}`, { method: "DELETE" });
  if (!response.ok) await readJson(response);
}

export async function getMissionExecution(id: string): Promise<MissionExecution> {
  return readJson(await apiFetch(`/api/mission-executions/${encodeURIComponent(id)}`));
}

export async function amendExecution(id: string, expectedRevision: number, waypoints: import("./types").MissionWaypoint[],
  idempotencyKey: string = crypto.randomUUID()): Promise<MissionExecution> {
  return readJson(await apiFetch(`/api/mission-executions/${encodeURIComponent(id)}/route`, {
    method: "PUT", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ expectedRevision, idempotencyKey, waypoints }),
  }));
}

export async function validateMission(request: SaveMissionDefinitionRequest): Promise<MissionValidationResult> {
  return readJson(await apiFetch("/api/missions/validate", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function createMission(request: SaveMissionDefinitionRequest): Promise<MissionDefinition> {
  return readJson(await apiFetch("/api/missions", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function updateMission(missionId: string, request: SaveMissionDefinitionRequest): Promise<MissionDefinition> {
  return readJson(await apiFetch(`/api/missions/${encodeURIComponent(missionId)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function setActiveMission(missionId: string): Promise<MissionDefinition> {
  return readJson(await apiFetch(`/api/missions/${encodeURIComponent(missionId)}/set-active`, {
    method: "POST",
  }));
}

export async function unsetActiveMission(missionId: string): Promise<MissionDefinition> {
  return readJson(await apiFetch(`/api/missions/${encodeURIComponent(missionId)}/unset-active`, {
    method: "POST",
  }));
}

export async function getActiveMission(vehicleId: string): Promise<MissionDefinition | null> {
  const response = await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/active-mission`);
  if (response.status === 204) return null;
  return readJson(response);
}

export async function getMissionExecutions(vehicleId?: string): Promise<MissionExecution[]> {
  const query = vehicleId ? `?vehicleId=${encodeURIComponent(vehicleId)}` : "";
  return readJson(await apiFetch(`/api/mission-executions${query}`));
}

export async function getActiveMissionExecution(vehicleId: string): Promise<MissionExecution | null> {
  const response = await apiFetch(
    `/api/vehicles/${encodeURIComponent(vehicleId)}/active-mission-execution`,
  );
  if (response.status === 204) return null;
  return readJson(response);
}

export async function startMission(
  vehicleId: string,
  idempotencyKey: string,
  mission?: Pick<MissionDefinition, "id" | "version">,
): Promise<StartMissionResult> {
  return readJson(await apiFetch(`/api/vehicles/${encodeURIComponent(vehicleId)}/missions/start`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ idempotencyKey, missionDefinitionId: mission?.id, missionDefinitionVersion: mission?.version }),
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
  return readJson(await apiFetch(`/api/traffic-alerts${suffix}`));
}

export async function createTrafficAlert(request: SaveTrafficAlertRequest): Promise<TrafficAlert> {
  return readJson(await apiFetch("/api/traffic-alerts", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function updateTrafficAlert(
  alertId: string,
  request: SaveTrafficAlertRequest,
): Promise<TrafficAlert> {
  return readJson(await apiFetch(`/api/traffic-alerts/${encodeURIComponent(alertId)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(request),
  }));
}

export async function changeTrafficAlertStatus(
  alertId: string,
  status: TrafficAlertStatus,
): Promise<TrafficAlert> {
  return readJson(await apiFetch(`/api/traffic-alerts/${encodeURIComponent(alertId)}/status`, {
    method: "PATCH",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ status }),
  }));
}
