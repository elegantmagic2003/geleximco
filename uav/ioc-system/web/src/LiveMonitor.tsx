import { useEffect, useMemo, useState } from "react";
import { getActiveMissionExecution, sendCommand } from "./api";
import type { MissionExecution, VehicleSummary, VehicleTelemetry } from "./types";
import monitorPlaceholder from "./assets/uav-monitor-placeholder.jpg";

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
  const [vehicleId, setVehicleId] = useState(vehicles[0]?.id ?? "");
  const [execution, setExecution] = useState<MissionExecution | null>(null);
  const [pendingRth, setPendingRth] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!vehicleId && vehicles[0]) setVehicleId(vehicles[0].id);
  }, [vehicleId, vehicles]);

  useEffect(() => {
    if (!vehicleId) return;
    let cancelled = false;
    const load = async () => {
      try {
        const next = await getActiveMissionExecution(vehicleId);
        if (!cancelled) setExecution(next);
      } catch (reason) {
        if (!cancelled) setError(reason instanceof Error ? reason.message : "Không thể tải trạng thái mission");
      }
    };
    void load();
    const timer = window.setInterval(() => void load(), 1_000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [vehicleId]);

  const vehicle = vehicles.find((item) => item.id === vehicleId);
  const telemetry = vehicle ? vehicleTelemetry[vehicle.id] : undefined;
  const videoUrl = videoUrlByVehicle[vehicleId];
  const gpsOk = Boolean(telemetry && telemetry.rtkStatus !== "NONE" && telemetry.satelliteCount > 0);
  const canRth = Boolean(telemetry && ["Mission", "Holding"].includes(telemetry.flightState));
  const missionStatus = execution?.status ?? telemetry?.flightState ?? "Unknown";
  const selectableVehicles = useMemo(
    () => vehicles.filter((item) => item.online || item.id === vehicleId),
    [vehicleId, vehicles],
  );

  const requestRth = async () => {
    if (!vehicle || !canRth || !window.confirm(`Gửi lệnh RTH tới ${vehicle.id}?`)) return;
    setPendingRth(true);
    setError(null);
    try {
      await sendCommand(vehicle.id, "RTH");
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể gửi lệnh RTH");
    } finally {
      setPendingRth(false);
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
        <select value={vehicleId} onChange={(event) => setVehicleId(event.target.value)}>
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
        <div><span className="telemetry-icon">△</span><small>Altitude</small><strong>{formatMetric(telemetry?.altitudeMeters)} m</strong></div>
        <i />
        <div><span className="telemetry-icon">◴</span><small>Speed</small><strong>{formatMetric(telemetry?.groundSpeedMetersPerSecond, 1)} m/s</strong></div>
        <i />
        <div><span className="telemetry-icon">⌖</span><small>GPS</small><strong className={gpsOk ? "ok" : "warning"}>{gpsOk ? "OK" : "DEGRADED"}</strong></div>
      </div>

      {!videoUrl && <div className="monitor-source-note">SIMULATOR PREVIEW · WAITING FOR VMS VIDEO SOURCE</div>}
      {error && <div className="monitor-error">{error}</div>}

      <div className="monitor-mission-status">
        <span>⌾</span>
        <small>Mission:</small>
        <strong>{missionStatus}</strong>
        {execution && <em>{execution.progressPercent.toFixed(0)}%</em>}
      </div>

      <button className="monitor-rth" disabled={!canRth || pendingRth} onClick={() => void requestRth()}>
        <span>⌂</span>
        {pendingRth ? "SENDING" : "RTH"}
      </button>
    </section>
  );
}
