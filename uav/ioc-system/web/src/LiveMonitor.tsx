import { useEffect, useMemo, useRef, useState } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { getActiveMissionExecution, getAvailableCommands, getCommands, sendCommand } from "./api";
import type { AvailableCommand, MissionExecution, VehicleCommand, VehicleSummary, VehicleTelemetry } from "./types";
import monitorPlaceholder from "./assets/uav-monitor-placeholder.jpg";
import { useAuth } from "./app/AuthContext";

function formatMetric(value: number | undefined, digits = 0) {
  return value === undefined ? "--" : value.toFixed(digits);
}

function formatCoordinate(value: number | undefined, positive: "N" | "E", negative: "S" | "W") {
  if (value === undefined) return "--";
  return `${Math.abs(value).toFixed(6)}° ${value >= 0 ? positive : negative}`;
}

export default function LiveMonitor({
  vehicles,
  vehicleTelemetry,
  videoUrlByVehicle = {},
}: {
  vehicles: VehicleSummary[];
  vehicleTelemetry: Record<string, VehicleTelemetry>;
  videoUrlByVehicle?: Record<string, string>;
}) {
  const { can } = useAuth();
  const canReadExecution = can("executions.read");
  const canReadHistory = can("commands.read");
  const [searchParams, setSearchParams] = useSearchParams();
  const vehicleId = searchParams.get("vehicleId") ?? vehicles[0]?.id ?? "";
  const [executionState, setExecution] = useState<MissionExecution | null>(null);
  const execution = executionState?.vehicleId === vehicleId ? executionState : null;
  const [pendingCommand, setPendingCommand] = useState<string | null>(null);
  const [availability, setAvailability] = useState<{ vehicleId: string; commands: AvailableCommand[] } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [lastCommand, setLastCommand] = useState<VehicleCommand | null>(null);
  const commandPendingRef = useRef(false);
  const refreshRevisionRef = useRef(0);

  useEffect(() => {
    if (vehicles.length && !vehicles.some(item => item.id === vehicleId)) {
      setSearchParams({ vehicleId: vehicles[0].id }, { replace: true });
    }
  }, [vehicleId, vehicles, setSearchParams]);

  useEffect(() => {
    if (!vehicleId) return;
    let cancelled = false;
    setError(null);
    setExecution(null);
    setAvailability(null);
    setLastCommand(null);
    const load = async () => {
      if (commandPendingRef.current) return;
      const revision = ++refreshRevisionRef.current;
      try {
        const [next, commands, history] = await Promise.all([
          canReadExecution ? getActiveMissionExecution(vehicleId).catch(() => null) : Promise.resolve(null),
          getAvailableCommands(vehicleId),
          canReadHistory ? getCommands(vehicleId).catch(() => []) : Promise.resolve([]),
        ]);
        if (!cancelled && revision === refreshRevisionRef.current) {
          setExecution(next);
          setAvailability({ vehicleId, commands });
          setLastCommand(history[0] ?? null);
          setError(null);
        }
      } catch (reason) {
        if (!cancelled && revision === refreshRevisionRef.current) {
          setAvailability(null);
          setError(reason instanceof Error ? reason.message : "Không thể tải trạng thái mission");
        }
      }
    };
    void load();
    const timer = window.setInterval(() => void load(), 1_000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [vehicleId, canReadExecution, canReadHistory]);

  const vehicle = vehicles.find((item) => item.id === vehicleId);
  const telemetry = vehicle ? vehicleTelemetry[vehicle.id] : undefined;
  const videoUrl = videoUrlByVehicle[vehicleId];
  const gpsOk = Boolean(telemetry && telemetry.rtkStatus !== "NONE" && telemetry.satelliteCount > 0);
  const commands = vehicle?.online && availability?.vehicleId === vehicleId ? availability.commands : [];
  const holdCommand = commands.find((command) => command.type === "RESUME")
    ?? commands.find((command) => command.type === "HOLD");
  const rthCommand = commands.find((command) => command.type === "RTH");
  const otherCommands = commands.filter(command => command.type === "LAND");
  const missionStatus = (execution?.vehicleId === vehicleId ? execution.status : null) ?? telemetry?.flightState ?? "Unknown";
  const selectableVehicles = useMemo(
    () => vehicles.filter((item) => item.online || item.id === vehicleId),
    [vehicleId, vehicles],
  );

  const requestCommand = async (command: AvailableCommand | undefined) => {
    if (!vehicle || !command || commandPendingRef.current) return;
    if (command.requiresConfirmation && !window.confirm(`Gửi lệnh ${command.type} tới ${vehicle.id}?`)) return;
    commandPendingRef.current = true;
    // Discard polling responses started before this command changed flight state.
    refreshRevisionRef.current++;
    setPendingCommand(command.type);
    setError(null);
    try {
      setLastCommand(await sendCommand(vehicle.id, command.type));
      // Refresh permissions before enabling controls again; telemetry arrives separately.
      const [next, available] = await Promise.all([
        canReadExecution ? getActiveMissionExecution(vehicle.id).catch(() => null) : Promise.resolve(null),
        getAvailableCommands(vehicle.id),
      ]);
      setExecution(next);
      setAvailability({ vehicleId: vehicle.id, commands: available });
    } catch (reason) {
      setAvailability(null);
      setError(reason instanceof Error ? reason.message : `Không thể gửi lệnh ${command.type}`);
    } finally {
      commandPendingRef.current = false;
      setPendingCommand(null);
    }
  };

  return (
    <section className="live-monitor">
      <div className="monitor-media" aria-label="Luồng camera UAV">
        {videoUrl ? (
          <video key={videoUrl} src={videoUrl} autoPlay muted playsInline />
        ) : (
          <img src={monitorPlaceholder} alt="Nền mô phỏng luồng camera UAV" />
        )}
        <div className="monitor-vignette" />
      </div>

      <div className="monitor-live-badge">
        <span className={`live-dot ${vehicle?.online ? "online" : "offline"}`} />
        <strong>{vehicle?.online ? "LIVE" : "OFFLINE"}</strong>
        <i>·</i>
        <select aria-label="UAV đang giám sát" disabled={pendingCommand !== null} value={vehicleId} onChange={(event) => setSearchParams({ vehicleId: event.target.value })}>
          {selectableVehicles.map((item) => <option key={item.id} value={item.id}>{item.id}</option>)}
        </select>
      </div>

      <div className="monitor-coordinates">
        <span className="telemetry-icon">⌖</span>
        <div><small>LAT</small><strong>{formatCoordinate(telemetry?.latitude, "N", "S")}</strong></div>
        <i />
        <div><small>LNG</small><strong>{formatCoordinate(telemetry?.longitude, "E", "W")}</strong></div>
      </div>

      <div className="monitor-telemetry-bar">
        <div><span className="telemetry-icon">▰</span><small>Battery</small><strong>{formatMetric(telemetry?.batteryPercent)}%</strong></div>
        <i />
        <div title="Cao độ WGS84 ellipsoid; giá trị âm không đồng nghĩa nằm dưới mực nước biển."><span className="telemetry-icon">△</span><small>Cao độ tuyệt đối</small><strong>{formatMetric(telemetry?.altitudeMeters)} m</strong></div>
        <i />
        <div><span className="telemetry-icon">◴</span><small>Speed</small><strong>{formatMetric(telemetry?.groundSpeedMetersPerSecond, 1)} m/s</strong></div>
        <i />
        <div><span className="telemetry-icon">⌖</span><small>GPS</small><strong className={gpsOk ? "ok" : "warning"}>{gpsOk ? "OK" : "DEGRADED"}</strong></div>
      </div>

      {!videoUrl && <div className="monitor-source-note">SIMULATOR PREVIEW · WAITING FOR VMS VIDEO SOURCE</div>}
      {error && <div className="monitor-error" role="alert">{error}</div>}
      {!error && lastCommand?.vehicleId === vehicleId && (
        <div className={`monitor-error ${lastCommand.status === "Failed" ? "" : "monitor-command-feedback"}`} role={lastCommand.status === "Failed" ? "alert" : "status"}>
          {lastCommand.type} · {lastCommand.status}: {lastCommand.message}
        </div>
      )}

      <div className="monitor-mission-status">
        <span>⌾</span>
        <small>Mission:</small>
        <strong>{missionStatus}</strong>
        {execution?.vehicleId === vehicleId && <em>{execution.progressPercent.toFixed(0)}%</em>}
      </div>

      <div className="monitor-flight-controls" aria-label="Điều khiển chuyến bay">
        {execution && <Link className="monitor-edit-route" title="Điều chỉnh tuyến trên GIS" to={`/missions?vehicleId=${encodeURIComponent(vehicleId)}&executionId=${execution.id}`}>Sửa tuyến</Link>}
        {telemetry?.landingTarget && <Link className="monitor-edit-route" to={`/missions?vehicleId=${encodeURIComponent(vehicleId)}`}>Xem điểm đáp</Link>}
        {otherCommands.map(command => <button key={command.type} className="monitor-hold" disabled={pendingCommand !== null} onClick={() => void requestCommand(command)}>
          {pendingCommand === command.type ? `SENDING ${command.type}` : command.type}
        </button>)}
        <button className="monitor-hold" disabled={!holdCommand || pendingCommand !== null} onClick={() => void requestCommand(holdCommand)}>
          <span aria-hidden="true">{holdCommand?.type === "RESUME" ? "▶" : "Ⅱ"}</span>
          {pendingCommand === "HOLD" || pendingCommand === "RESUME" ? `SENDING ${pendingCommand}` : holdCommand?.type ?? "HOLD"}
        </button>
        <button className="monitor-rth" disabled={!rthCommand || pendingCommand !== null} onClick={() => void requestCommand(rthCommand)}>
          <span aria-hidden="true">⌂</span>
          {pendingCommand === "RTH" ? "SENDING RTH" : "RTH"}
        </button>
      </div>
    </section>
  );
}
