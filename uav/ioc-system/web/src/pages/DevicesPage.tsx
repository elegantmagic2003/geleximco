import { useEffect, useMemo, useRef, useState } from "react";
import { useOperations } from "../app/OperationsContext";
import { DockDetail, VehicleDetail } from "../components/DeviceDetails";
import { MetricCard, StatusDot } from "../components/DeviceUi";
import {
  getActiveMission,
  getAvailableCommands,
  runMissionPreflight,
  sendCommand,
  startMission,
} from "../api";
import type {
  AvailableCommand,
  MissionDefinition,
  MissionPreflightAssessment,
} from "../types";

type Selection = { kind: "vehicle" | "dock"; id: string };

export default function DevicesPage() {
  const {
    vehicles,
    docks,
    vehicleTelemetry,
    dockTelemetry,
    commands,
    setError,
    upsertCommand,
  } = useOperations();
  const [selection, setSelection] = useState<Selection | null>(null);
  const [search, setSearch] = useState("");
  const [availableCommands, setAvailableCommands] = useState<AvailableCommand[]>([]);
  const [activeMissions, setActiveMissions] = useState<Record<string, MissionDefinition | null>>({});
  const [preflightByVehicle, setPreflightByVehicle] = useState<Record<string, MissionPreflightAssessment>>({});
  const [pendingCommand, setPendingCommand] = useState<string | null>(null);
  const missionStartKeysRef = useRef<Record<string, string>>({});

  useEffect(() => {
    if (selection || vehicles.length === 0) return;
    setSelection({ kind: "vehicle", id: vehicles[0].id });
  }, [selection, vehicles]);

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

    void getAvailableCommands(selectedVehicle.id)
      .then(setAvailableCommands)
      .catch((reason: Error) => setError(reason.message));
  }, [selectedVehicle?.id, selectedVehicle?.flightState, selectedVehicle?.online, setError]);

  useEffect(() => {
    if (!selectedVehicle) return;
    void getActiveMission(selectedVehicle.id)
      .then((mission) => setActiveMissions((current) => ({ ...current, [selectedVehicle.id]: mission })))
      .catch((reason: Error) => setError(reason.message));
  }, [selectedVehicle?.id, setError]);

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
    setPendingCommand("PREFLIGHT");
    setError(null);
    const idempotencyKey = missionStartKeysRef.current[selectedVehicle.id]
      ?? `${selectedVehicle.id}-start-mission-${crypto.randomUUID()}`;
    missionStartKeysRef.current[selectedVehicle.id] = idempotencyKey;
    try {
      const assessment = await runMissionPreflight(selectedVehicle.id);
      setPreflightByVehicle((current) => ({ ...current, [selectedVehicle.id]: assessment }));
      if (assessment.decision !== "Accepted") {
        const failures = assessment.checks
          .filter((check) => check.status === "Failed")
          .map((check) => check.message)
          .join(" · ");
        throw new Error(failures || "Preflight rejected");
      }

      const clearance = assessment.minimumTerrainClearanceMeters === undefined
        ? "--"
        : `${assessment.minimumTerrainClearanceMeters.toFixed(1)} m`;
      const buildingClearance = assessment.minimumObstacleClearanceMeters === undefined
        ? "không có công trình OSM giao hành lang"
        : `${assessment.minimumObstacleClearanceMeters.toFixed(1)} m`;
      if (!window.confirm(
        `Preflight ACCEPTED\nPin dự kiến khi hạ cánh: ${assessment.projectedLandingBatteryPercent.toFixed(1)}%\n` +
        `Terrain clearance nhỏ nhất: ${clearance}\n` +
        `Building clearance: ${buildingClearance}\n` +
        `Công trình OSM trong vùng truy vấn: ${assessment.mappedObstacleCount}\n\n` +
        "Lưu ý: OSM không bảo đảm cây, dây điện hoặc vật cản tạm thời.\n\n" +
        `Bắt đầu tuyến “${activeMissions[selectedVehicle.id]?.name}” với ${selectedVehicle.id}?`,
      )) return;

      setPendingCommand("START_MISSION");
      const result = await startMission(selectedVehicle.id, idempotencyKey);
      if (result.preflight) {
        setPreflightByVehicle((current) => ({ ...current, [selectedVehicle.id]: result.preflight! }));
      }
      upsertCommand(result.command);
      delete missionStartKeysRef.current[selectedVehicle.id];
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể bắt đầu mission");
    } finally {
      setPendingCommand(null);
    }
  };

  return (
    <>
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
              preflight={preflightByVehicle[selectedVehicle.id]}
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
    </>
  );
}
