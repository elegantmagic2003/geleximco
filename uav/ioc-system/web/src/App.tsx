import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import * as signalR from "@microsoft/signalr";
import {
  getAvailableCommands,
  getCommands,
  getActiveMission,
  getDocks,
  getDockTelemetry,
  getTelemetry,
  getVehicles,
  sendCommand,
  startMission,
} from "./api";
import type {
  AvailableCommand,
  DeviceAvailability,
  DeviceHealth,
  DockSummary,
  DockTelemetry,
  MissionDefinition,
  VehicleCommand,
  VehicleSummary,
  VehicleTelemetry,
} from "./types";
import MissionPlanner from "./MissionPlanner";
import MissionExecutionManager from "./MissionExecutionManager";
import LiveMonitor from "./LiveMonitor";
import "./styles.css";

type Selection = { kind: "vehicle" | "dock"; id: string };

function formatTime(value?: string) {
  if (!value) return "--";
  return new Intl.DateTimeFormat("vi-VN", {
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  }).format(new Date(value));
}

function formatNumber(value: number | undefined, digits = 1) {
  return value === undefined ? "--" : value.toFixed(digits);
}

function getVehicleHealth(online: boolean, telemetry: VehicleTelemetry): DeviceHealth {
  if (!online || telemetry.flightState === "Fault") return "Critical";
  if (telemetry.batteryPercent < 30 || telemetry.linkQualityPercent < 60 || telemetry.rtkStatus === "NONE") {
    return "Warning";
  }
  return "Healthy";
}

function getVehicleAvailability(online: boolean, telemetry: VehicleTelemetry): DeviceAvailability {
  if (!online || telemetry.flightState === "Fault") return "Disabled";
  return ["Docked", "Charging", "Standby"].includes(telemetry.flightState)
    ? "Available"
    : "Busy";
}

function getDockHealth(online: boolean, telemetry: DockTelemetry): DeviceHealth {
  if (!online || telemetry.state === "Fault") return "Critical";
  if (telemetry.internalTemperatureCelsius > 35 || telemetry.raining) return "Warning";
  return "Healthy";
}

function StatusDot({ online, health }: { online: boolean; health: DeviceHealth }) {
  return <span className={`status-dot ${online ? health.toLowerCase() : "offline"}`} aria-hidden="true" />;
}

function MetricCard({ label, value, unit, detail }: {
  label: string;
  value: string | number;
  unit?: string;
  detail?: string;
}) {
  return (
    <div className="metric-card">
      <span>{label}</span>
      <strong>{value}{unit && <small>{unit}</small>}</strong>
      {detail && <em>{detail}</em>}
    </div>
  );
}

function DefinitionList({ rows }: { rows: Array<[string, string | number]> }) {
  return (
    <dl className="definition-list">
      {rows.map(([label, value]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

export default function App() {
  const [activeView, setActiveView] = useState<"devices" | "missions" | "executions" | "monitor">("devices");
  const [vehicles, setVehicles] = useState<VehicleSummary[]>([]);
  const [docks, setDocks] = useState<DockSummary[]>([]);
  const [vehicleTelemetry, setVehicleTelemetry] = useState<Record<string, VehicleTelemetry>>({});
  const [dockTelemetry, setDockTelemetry] = useState<Record<string, DockTelemetry>>({});
  const [commands, setCommands] = useState<VehicleCommand[]>([]);
  const [activeMissions, setActiveMissions] = useState<Record<string, MissionDefinition | null>>({});
  const [availableCommands, setAvailableCommands] = useState<AvailableCommand[]>([]);
  const [selection, setSelection] = useState<Selection | null>(null);
  const [search, setSearch] = useState("");
  const [connectionState, setConnectionState] = useState("Đang kết nối");
  const [pendingCommand, setPendingCommand] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const missionStartKeysRef = useRef<Record<string, string>>({});

  const upsertCommand = useCallback((command: VehicleCommand) => {
    setCommands((current) => {
      const remaining = current.filter((item) => item.id !== command.id);
      return [command, ...remaining].slice(0, 50);
    });
  }, []);

  useEffect(() => {
    let cancelled = false;

    async function loadInventory() {
      try {
        const [nextVehicles, nextDocks, nextCommands] = await Promise.all([
          getVehicles(),
          getDocks(),
          getCommands(),
        ]);
        const [vehicleSnapshots, dockSnapshots] = await Promise.all([
          Promise.all(nextVehicles.map((vehicle) => getTelemetry(vehicle.id))),
          Promise.all(nextDocks.map((dock) => getDockTelemetry(dock.id))),
        ]);

        if (cancelled) return;
        setVehicles(nextVehicles);
        setDocks(nextDocks);
        setCommands(nextCommands);
        setVehicleTelemetry(Object.fromEntries(vehicleSnapshots.map((item) => [item.vehicleId, item])));
        setDockTelemetry(Object.fromEntries(dockSnapshots.map((item) => [item.dockId, item])));
        setSelection((current) => current ?? (nextVehicles[0] ? { kind: "vehicle", id: nextVehicles[0].id } : null));
      } catch (reason) {
        if (!cancelled) setError(reason instanceof Error ? reason.message : "Không thể tải danh sách thiết bị");
      }
    }

    void loadInventory();

    const connection = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/telemetry")
      .withAutomaticReconnect()
      .build();

    connection.on("telemetryUpdated", (next: VehicleTelemetry) => {
      if (cancelled) return;
      setVehicleTelemetry((current) => ({ ...current, [next.vehicleId]: next }));
      setVehicles((current) => current.map((vehicle) => vehicle.id === next.vehicleId ? {
        ...vehicle,
        flightState: next.flightState,
        batteryPercent: next.batteryPercent,
        linkQualityPercent: next.linkQualityPercent,
        lastSeenAt: next.timestamp,
        homeDockId: next.homeDockId,
        health: getVehicleHealth(vehicle.online, next),
        availability: getVehicleAvailability(vehicle.online, next),
      } : vehicle));
    });
    connection.on("dockTelemetryUpdated", (next: DockTelemetry) => {
      if (cancelled) return;
      setDockTelemetry((current) => ({ ...current, [next.dockId]: next }));
      setDocks((current) => current.map((dock) => dock.id === next.dockId ? {
        ...dock,
        state: next.state,
        lastSeenAt: next.timestamp,
        occupiedVehicleId: next.occupiedVehicleId,
        health: getDockHealth(dock.online, next),
      } : dock));
    });
    connection.on("commandStatusChanged", (command: VehicleCommand) => {
      if (!cancelled) upsertCommand(command);
    });
    connection.onreconnecting(() => {
      if (!cancelled) setConnectionState("Đang kết nối lại");
    });
    connection.onreconnected(() => {
      if (cancelled) return;
      setConnectionState("Trực tuyến");
      void loadInventory();
    });
    connection.onclose(() => {
      if (!cancelled) setConnectionState("Mất kết nối");
    });

    connection
      .start()
      .then(() => {
        if (!cancelled) setConnectionState("Trực tuyến");
      })
      .catch((reason: Error) => {
        if (cancelled) return;
        setConnectionState("Mất kết nối");
        setError(reason.message);
      });

    return () => {
      cancelled = true;
      void connection.stop().catch(() => undefined);
    };
  }, [upsertCommand]);

  const selectedVehicle = selection?.kind === "vehicle"
    ? vehicles.find((vehicle) => vehicle.id === selection.id) ?? null
    : null;
  const selectedDock = selection?.kind === "dock"
    ? docks.find((dock) => dock.id === selection.id) ?? null
    : null;
  const selectedVehicleTelemetry = selectedVehicle ? vehicleTelemetry[selectedVehicle.id] : undefined;
  const selectedDockTelemetry = selectedDock ? dockTelemetry[selectedDock.id] : undefined;

  useEffect(() => {
    if (!selectedVehicle) {
      setAvailableCommands([]);
      return;
    }

    getAvailableCommands(selectedVehicle.id)
      .then(setAvailableCommands)
      .catch((reason: Error) => setError(reason.message));
  }, [selectedVehicle?.id, selectedVehicle?.flightState, selectedVehicle?.online]);

  useEffect(() => {
    if (activeView !== "devices" || !selectedVehicle) return;
    getActiveMission(selectedVehicle.id)
      .then((mission) => setActiveMissions((current) => ({ ...current, [selectedVehicle.id]: mission })))
      .catch((reason: Error) => setError(reason.message));
  }, [activeView, selectedVehicle?.id]);

  const counts = useMemo(() => ({
    total: vehicles.length + docks.length,
    online: vehicles.filter((item) => item.online).length + docks.filter((item) => item.online).length,
    attention: vehicles.filter((item) => item.health !== "Healthy").length + docks.filter((item) => item.health !== "Healthy").length,
    active: vehicles.filter((item) => item.flightState === "Mission" || item.flightState === "Returning" || item.flightState === "Holding").length,
  }), [vehicles, docks]);

  const normalizedSearch = search.trim().toLowerCase();
  const filteredVehicles = vehicles.filter((vehicle) =>
    `${vehicle.id} ${vehicle.displayName} ${vehicle.serialNumber}`.toLowerCase().includes(normalizedSearch));
  const filteredDocks = docks.filter((dock) =>
    `${dock.id} ${dock.displayName} ${dock.serialNumber}`.toLowerCase().includes(normalizedSearch));

  const homeDock = selectedVehicle?.homeDockId
    ? docks.find((dock) => dock.id === selectedVehicle.homeDockId)
    : undefined;
  const homeDockTelemetry = homeDock ? dockTelemetry[homeDock.id] : undefined;
  const pairedVehicle = selectedDock
    ? vehicles.find((vehicle) => vehicle.id === selectedDock.pairedVehicleId)
    : undefined;
  const selectedCommands = selectedVehicle
    ? commands.filter((command) => command.vehicleId === selectedVehicle.id)
    : [];

  const executeCommand = async (command: AvailableCommand) => {
    if (!selectedVehicle) return;
    if (command.requiresConfirmation && !window.confirm(`Xác nhận gửi lệnh ${command.type} tới ${selectedVehicle.id}?`)) {
      return;
    }

    setPendingCommand(command.type);
    setError(null);
    try {
      upsertCommand(await sendCommand(selectedVehicle.id, command.type));
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể gửi lệnh");
    } finally {
      setPendingCommand(null);
    }
  };

  const executeMission = async () => {
    if (!selectedVehicle || !activeMissions[selectedVehicle.id]) return;
    if (!window.confirm(`Bắt đầu tuyến tuần tra “${activeMissions[selectedVehicle.id]?.name}” với ${selectedVehicle.id}?`)) {
      return;
    }

    setPendingCommand("START_MISSION");
    setError(null);
    const idempotencyKey = missionStartKeysRef.current[selectedVehicle.id]
      ?? `${selectedVehicle.id}-start-mission-${crypto.randomUUID()}`;
    missionStartKeysRef.current[selectedVehicle.id] = idempotencyKey;
    try {
      const result = await startMission(selectedVehicle.id, idempotencyKey);
      upsertCommand(result.command);
      delete missionStartKeysRef.current[selectedVehicle.id];
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể bắt đầu mission");
    } finally {
      setPendingCommand(null);
    }
  };

  return (
    <main className="app-shell">
      <header className="topbar">
        <div className="brand">
          <div className="brand-mark">GX</div>
          <div>
            <p>GELEXIMCO · IOC</p>
            <h1>UAV Operations</h1>
          </div>
        </div>
        <nav className="app-navigation" aria-label="Điều hướng chính">
          <button className={activeView === "devices" ? "active" : ""} onClick={() => setActiveView("devices")}>Thiết bị</button>
          <button className={activeView === "monitor" ? "active" : ""} onClick={() => setActiveView("monitor")}>Live Monitor</button>
          <button className={activeView === "missions" ? "active" : ""} onClick={() => setActiveView("missions")}>GIS & Planner</button>
          <button className={activeView === "executions" ? "active" : ""} onClick={() => setActiveView("executions")}>Mission Executions</button>
        </nav>
        <div className="system-status">
          <span className={`connection-indicator ${connectionState === "Trực tuyến" ? "online" : ""}`} />
          <div>
            <small>REALTIME LINK</small>
            <strong>{connectionState}</strong>
          </div>
          <div className="header-separator" />
          <div>
            <small>ENVIRONMENT</small>
            <strong>SIMULATOR</strong>
          </div>
        </div>
      </header>

      {error && (
        <div className="error-banner">
          <span>{error}</span>
          <button onClick={() => setError(null)}>Đóng</button>
        </div>
      )}

      {activeView === "devices" ? <>
      <section className="fleet-summary" aria-label="Tổng quan đội thiết bị">
        <MetricCard label="TỔNG THIẾT BỊ" value={counts.total} detail={`${vehicles.length} UAV · ${docks.length} Dock`} />
        <MetricCard label="ĐANG TRỰC TUYẾN" value={counts.online} detail={`${counts.total - counts.online} mất kết nối`} />
        <MetricCard label="CẦN CHÚ Ý" value={counts.attention} detail="Warning hoặc Critical" />
        <MetricCard label="ĐANG VẬN HÀNH" value={counts.active} detail="Mission · Hold · Returning" />
      </section>

      <section className="operations-layout">
        <aside className="device-sidebar panel">
          <div className="sidebar-heading">
            <div>
              <span className="eyebrow">INVENTORY</span>
              <h2>Danh sách thiết bị</h2>
            </div>
            <span className="count-badge">{counts.total}</span>
          </div>
          <label className="search-box">
            <span>⌕</span>
            <input
              value={search}
              onChange={(event) => setSearch(event.target.value)}
              placeholder="Tìm ID, tên hoặc serial..."
            />
          </label>

          <div className="device-groups">
            <div className="device-group">
              <div className="group-label"><span>UAV</span><small>{filteredVehicles.length}</small></div>
              {filteredVehicles.map((vehicle) => (
                <button
                  className={`device-item ${selection?.kind === "vehicle" && selection.id === vehicle.id ? "selected" : ""}`}
                  key={vehicle.id}
                  onClick={() => setSelection({ kind: "vehicle", id: vehicle.id })}
                >
                  <StatusDot online={vehicle.online} health={vehicle.health} />
                  <span className="device-copy">
                    <strong>{vehicle.displayName}</strong>
                    <small>{vehicle.id} · {vehicle.flightState}</small>
                  </span>
                  <span className="device-reading">{vehicle.batteryPercent.toFixed(0)}%</span>
                </button>
              ))}
            </div>

            <div className="device-group">
              <div className="group-label"><span>DOCK</span><small>{filteredDocks.length}</small></div>
              {filteredDocks.map((dock) => (
                <button
                  className={`device-item ${selection?.kind === "dock" && selection.id === dock.id ? "selected" : ""}`}
                  key={dock.id}
                  onClick={() => setSelection({ kind: "dock", id: dock.id })}
                >
                  <StatusDot online={dock.online} health={dock.health} />
                  <span className="device-copy">
                    <strong>{dock.displayName}</strong>
                    <small>{dock.id} · {dock.state}</small>
                  </span>
                  <span className="device-type">DOCK</span>
                </button>
              ))}
            </div>
          </div>
        </aside>

        <section className="detail-area">
          {!selection && <div className="empty-selection panel">Đang tải dữ liệu thiết bị...</div>}
          {selectedVehicle && selectedVehicleTelemetry && (
            <VehicleDetail
              vehicle={selectedVehicle}
              telemetry={selectedVehicleTelemetry}
              homeDock={homeDock}
              homeDockTelemetry={homeDockTelemetry}
              commands={selectedCommands}
              availableCommands={availableCommands}
              activeMission={activeMissions[selectedVehicle.id] ?? null}
              pendingCommand={pendingCommand}
              onCommand={executeCommand}
              onStartMission={executeMission}
            />
          )}
          {selectedDock && selectedDockTelemetry && (
            <DockDetail
              dock={selectedDock}
              telemetry={selectedDockTelemetry}
              pairedVehicle={pairedVehicle}
            />
          )}
        </section>
      </section>
      </> : activeView === "monitor"
        ? <LiveMonitor vehicles={vehicles} vehicleTelemetry={vehicleTelemetry} />
        : activeView === "missions"
          ? <MissionPlanner vehicles={vehicles} docks={docks} vehicleTelemetry={vehicleTelemetry} />
          : <MissionExecutionManager vehicles={vehicles} />}
    </main>
  );
}

function VehicleDetail({
  vehicle,
  telemetry,
  homeDock,
  homeDockTelemetry,
  commands,
  availableCommands,
  activeMission,
  pendingCommand,
  onCommand,
  onStartMission,
}: {
  vehicle: VehicleSummary;
  telemetry: VehicleTelemetry;
  homeDock?: DockSummary;
  homeDockTelemetry?: DockTelemetry;
  commands: VehicleCommand[];
  availableCommands: AvailableCommand[];
  activeMission: MissionDefinition | null;
  pendingCommand: string | null;
  onCommand: (command: AvailableCommand) => void;
  onStartMission: () => void;
}) {
  const canStartMission = Boolean(
    activeMission &&
    vehicle.online &&
    ["Docked", "Charging", "Standby"].includes(vehicle.flightState),
  );

  return (
    <>
      <section className="device-header panel">
        <div className="device-title">
          <div className="device-icon">U</div>
          <div>
            <span className="eyebrow">UNMANNED AERIAL VEHICLE</span>
            <h2>{vehicle.displayName}</h2>
            <p>{vehicle.id} · {vehicle.model}</p>
          </div>
        </div>
        <div className="device-badges">
          <span className={`health-badge ${vehicle.health.toLowerCase()}`}>{vehicle.health}</span>
          <span className={`online-badge ${vehicle.online ? "online" : "offline"}`}>
            {vehicle.online ? "ONLINE" : "OFFLINE"}
          </span>
          <span className="state-badge">{vehicle.availability}</span>
          <span className="state-badge">{vehicle.flightState}</span>
        </div>
      </section>

      <section className="telemetry-metrics">
        <MetricCard label="BATTERY" value={formatNumber(telemetry.batteryPercent, 1)} unit="%" detail={telemetry.remainingFlightTimeSeconds ? `${Math.ceil(telemetry.remainingFlightTimeSeconds / 60)} min remaining` : "Estimate unavailable"} />
        <MetricCard label="ALTITUDE" value={formatNumber(telemetry.altitudeMeters, 1)} unit="m" detail={telemetry.inAir ? "AGL từ UA" : "Ground"} />
        <MetricCard label="GROUND SPEED" value={formatNumber(telemetry.groundSpeedMetersPerSecond, 1)} unit="m/s" detail={`Heading ${telemetry.headingDegrees.toFixed(0)}°`} />
        <MetricCard label="DATA LINK" value={telemetry.linkQualityPercent} unit="%" detail={`Cập nhật ${formatTime(telemetry.timestamp)}`} />
      </section>

      <section className="detail-grid">
        <article className="panel info-card navigation-card">
          <div className="card-heading">
            <div><span className="eyebrow">LIVE TELEMETRY</span><h3>Vị trí & dẫn đường</h3></div>
            <span className="live-chip">LIVE</span>
          </div>
          <div className="coordinate-block">
            <strong>{telemetry.latitude.toFixed(6)}</strong>
            <strong>{telemetry.longitude.toFixed(6)}</strong>
            <span>LATITUDE / LONGITUDE · WGS84</span>
          </div>
          <DefinitionList rows={[
            ["RTK status", telemetry.rtkStatus],
            ["Satellites", telemetry.satelliteCount],
            ["Armed", telemetry.armed ? "YES" : "NO"],
            ["In air", telemetry.inAir ? "YES" : "NO"],
            ["Flight controller", telemetry.flightControllerHealth],
            ["Motors", telemetry.motorHealth],
            ["Control link", telemetry.controlLinkState],
            ["Data link", telemetry.dataLinkState],
            ["Failsafe", telemetry.failsafeActive ? telemetry.failsafeReason ?? "ACTIVE" : "CLEAR"],
          ]} />
        </article>

        <article className="panel info-card">
          <div className="card-heading">
            <div><span className="eyebrow">HOME DOCK</span><h3>Dock cố định</h3></div>
            {homeDock && <StatusDot online={homeDock.online} health={homeDock.health} />}
          </div>
          {homeDock ? (
            <>
              <div className="linked-device">
                <div className="device-icon dock">D</div>
                <div><strong>{homeDock.displayName}</strong><span>{homeDock.id}</span></div>
              </div>
              <DefinitionList rows={[
                ["Dock state", homeDockTelemetry?.state ?? homeDock.state],
                ["Door", homeDockTelemetry?.doorState ?? "--"],
                ["Charging", homeDockTelemetry?.chargingState ?? "--"],
                ["Occupied by", homeDockTelemetry?.occupiedVehicleId ?? "UAV đang bay"],
              ]} />
            </>
          ) : <p className="empty-copy">Không tìm thấy Home Dock của UAV trong inventory.</p>}
        </article>

        <article className="panel info-card">
          <div className="card-heading"><div><span className="eyebrow">DEVICE RECORD</span><h3>Thông tin thiết bị</h3></div></div>
          <DefinitionList rows={[
            ["Model", vehicle.model],
            ["Serial number", vehicle.serialNumber],
            ["Firmware", vehicle.firmwareVersion],
            ["Last seen", formatTime(vehicle.lastSeenAt)],
            ["Control authority", telemetry.controlAuthority],
          ]} />
        </article>

        <article className="panel info-card command-card">
          <div className="card-heading">
            <div><span className="eyebrow">CONTEXTUAL CONTROL</span><h3>Lệnh khả dụng</h3></div>
            <span className="sim-chip">SIMULATOR</span>
          </div>
          <div className="active-route-control">
            <div>
              <span>ACTIVE PATROL ROUTE</span>
              <strong>{activeMission?.name ?? "Chưa set tuyến tuần tra"}</strong>
              <small>{activeMission ? `${activeMission.waypoints.length} waypoint · v${activeMission.version}` : "Tạo và set tuyến trong Mission Planner"}</small>
            </div>
            <button disabled={!canStartMission || pendingCommand !== null} onClick={onStartMission}>
              {pendingCommand === "START_MISSION" ? "Đang bắt đầu..." : "Start Mission"}
            </button>
          </div>
          {availableCommands.length > 0 ? (
            <div className="available-commands">
              {availableCommands.map((command) => (
                <button
                  key={command.type}
                  className={`command-button command-${command.type.toLowerCase()}`}
                  disabled={pendingCommand !== null}
                  onClick={() => onCommand(command)}
                >
                  <small>{command.type}</small>
                  <strong>{pendingCommand === command.type ? "Đang gửi..." : command.displayName}</strong>
                  {command.requiresConfirmation && <span>Xác nhận bắt buộc</span>}
                </button>
              ))}
            </div>
          ) : (
            <p className="empty-copy">Không có lệnh phù hợp với trạng thái hiện tại.</p>
          )}
          <p className="control-note">Danh sách này do backend xác định từ trạng thái UAV, không phải nút lệnh cố định trên giao diện.</p>
        </article>
      </section>

      <section className="panel compatibility-panel">
        <div className="section-heading">
          <div><span className="eyebrow">MISSION POLICY</span><h3>Chu trình vận hành cố định</h3></div>
          <span className="muted">Không hỗ trợ bay chuyển Dock</span>
        </div>
        <div className="mission-policy">
          <div><span>01</span><strong>Cất cánh</strong><small>Từ {homeDock?.id ?? "Home Dock"}</small></div>
          <i>→</i>
          <div><span>02</span><strong>Thực hiện mission</strong><small>Bay lần lượt theo waypoint</small></div>
          <i>→</i>
          <div><span>03</span><strong>Tự động quay về</strong><small>Hạ cánh tại đúng Home Dock</small></div>
        </div>
      </section>

      <CommandLog commands={commands} />
    </>
  );
}

function DockDetail({ dock, telemetry, pairedVehicle }: {
  dock: DockSummary;
  telemetry: DockTelemetry;
  pairedVehicle?: VehicleSummary;
}) {
  return (
    <>
      <section className="device-header panel">
        <div className="device-title">
          <div className="device-icon dock">D</div>
          <div>
            <span className="eyebrow">AUTONOMOUS UAV DOCK</span>
            <h2>{dock.displayName}</h2>
            <p>{dock.id} · {dock.model}</p>
          </div>
        </div>
        <div className="device-badges">
          <span className={`health-badge ${dock.health.toLowerCase()}`}>{dock.health}</span>
          <span className={`online-badge ${dock.online ? "online" : "offline"}`}>{dock.online ? "ONLINE" : "OFFLINE"}</span>
          <span className="state-badge">{dock.state}</span>
        </div>
      </section>

      <section className="telemetry-metrics">
        <MetricCard label="TEMPERATURE" value={formatNumber(telemetry.internalTemperatureCelsius, 1)} unit="°C" detail="Bên trong Dock" />
        <MetricCard label="HUMIDITY" value={formatNumber(telemetry.internalHumidityPercent, 1)} unit="%" detail="Bên trong Dock" />
        <MetricCard label="WIND SPEED" value={formatNumber(telemetry.windSpeedMetersPerSecond, 1)} unit="m/s" detail={telemetry.raining ? "Có mưa" : "Không mưa"} />
        <MetricCard label="LAST UPDATE" value={formatTime(telemetry.timestamp)} detail={dock.online ? "Telemetry realtime" : "Dữ liệu cuối cùng"} />
      </section>

      <section className="detail-grid dock-grid">
        <article className="panel info-card">
          <div className="card-heading"><div><span className="eyebrow">OPERATIONS</span><h3>Trạng thái Dock</h3></div></div>
          <DefinitionList rows={[
            ["Operational state", telemetry.state],
            ["Door", telemetry.doorState],
            ["Charging", telemetry.chargingState],
            ["Power", telemetry.powerState],
            ["Network", telemetry.networkState],
            ["Occupied vehicle", telemetry.occupiedVehicleId ?? "EMPTY"],
            ["Vehicle position", telemetry.vehiclePositionState],
            ["Controller", telemetry.controllerHealth],
            ["Pad clear", telemetry.padClear ? "YES" : "NO"],
            ["Weather safe", telemetry.weatherSafe ? "YES" : "NO"],
            ["Weather lock", telemetry.raining ? "ACTIVE" : "CLEAR"],
          ]} />
        </article>

        <article className="panel info-card">
          <div className="card-heading"><div><span className="eyebrow">DEVICE RECORD</span><h3>Thông tin thiết bị</h3></div></div>
          <DefinitionList rows={[
            ["Model", dock.model],
            ["Serial number", dock.serialNumber],
            ["Firmware", dock.firmwareVersion],
            ["Last seen", formatTime(dock.lastSeenAt)],
            ["Paired UAV", dock.pairedVehicleId],
          ]} />
        </article>
      </section>

      <section className="panel compatibility-panel">
        <div className="section-heading">
          <div><span className="eyebrow">FIXED PAIRING</span><h3>UAV thuộc Dock</h3></div>
          <span className="muted">Quan hệ cố định một-một</span>
        </div>
        <div className="compatibility-list">
          {pairedVehicle ? (
            <div className="compatibility-row">
              <StatusDot online={pairedVehicle.online} health={pairedVehicle.health} />
              <div><strong>{pairedVehicle.displayName}</strong><span>{pairedVehicle.id} · {pairedVehicle.flightState}</span></div>
              <div className="capabilities"><span>HOME UAV</span><span>RETURN ONLY</span></div>
            </div>
          ) : <p className="empty-copy">Không tìm thấy UAV ghép cặp với Dock.</p>}
        </div>
      </section>
    </>
  );
}

function CommandLog({ commands }: { commands: VehicleCommand[] }) {
  return (
    <section className="panel command-log">
      <div className="section-heading">
        <div><span className="eyebrow">AUDIT TRAIL</span><h3>Lịch sử lệnh của UAV</h3></div>
        <span className="muted">HTTP ACK ≠ UAV hoàn thành</span>
      </div>
      <div className="table-wrap">
        <table>
          <thead><tr><th>Thời gian</th><th>Lệnh</th><th>Command ID</th><th>Trạng thái</th><th>Thông báo</th></tr></thead>
          <tbody>
            {commands.length === 0 ? (
              <tr><td colSpan={5} className="empty-table">Chưa có lệnh nào cho UAV này</td></tr>
            ) : commands.map((command) => (
              <tr key={command.id}>
                <td>{formatTime(command.updatedAt)}</td>
                <td><strong>{command.type}</strong></td>
                <td className="mono">{command.id.slice(0, 8)}</td>
                <td><span className={`command-status ${command.status.toLowerCase()}`}>{command.status}</span></td>
                <td>{command.message ?? "—"}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
