import { Link } from "react-router-dom";
import { useAuth } from "../app/AuthContext";
import { DefinitionList, MetricCard, StatusDot } from "./DeviceUi";
import { formatNumber, formatTime } from "../lib/telemetry";
import type {
  DockSummary,
  DockTelemetry,
  MissionDefinition,
  VehicleCommand,
  VehicleSummary,
  VehicleTelemetry,
} from "../types";

export function VehicleDetail({
  vehicle,
  telemetry,
  homeDock,
  homeDockTelemetry,
  commands,
  activeMission,
}: {
  vehicle: VehicleSummary;
  telemetry: VehicleTelemetry;
  homeDock?: DockSummary;
  homeDockTelemetry?: DockTelemetry;
  commands: VehicleCommand[];
  activeMission: MissionDefinition | null;
}) {
  const { can } = useAuth();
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
          {can("media.read") && <Link className="secondary-action" state={{ returnTo: "/devices" }} to={`/media?sourceType=Uav&sourceId=${encodeURIComponent(vehicle.id)}`}>Video giám sát đã lưu</Link>}
          <span className={`health-badge ${vehicle.health.toLowerCase()}`}>{vehicle.health}</span>
          <span className={`online-badge ${vehicle.online ? "online" : "offline"}`}>
            {vehicle.online ? "ONLINE" : "OFFLINE"}
          </span>
          <span className="state-badge">{vehicle.availability}</span>
          <span className="state-badge">{vehicle.flightState}</span>
        </div>
      </section>

      <section className="panel command-card command-panel">
        <div className="card-heading">
          <div><span className="eyebrow">ĐIỀU HÀNH UAV</span><h3>{activeMission?.name ?? "Chưa có tuyến được kích hoạt"}</h3></div>
          <Link className="monitor-edit-route" to={`/${telemetry.inAir ? "monitor" : "missions"}?vehicleId=${encodeURIComponent(vehicle.id)}`}>{telemetry.inAir ? "Theo dõi trên Live Monitor" : "Chuẩn bị nhiệm vụ trên GIS"}</Link>
        </div>
        <p className="control-note">{activeMission ? `${activeMission.waypoints.length} waypoint · v${activeMission.version}. ` : ""}Chuẩn bị tuyến và bắt đầu nhiệm vụ trên GIS. Theo dõi camera và can thiệp chuyến bay tại Live Monitor.</p>
      </section>

      <section className="telemetry-metrics">
        <MetricCard label="BATTERY" value={formatNumber(telemetry.batteryPercent, 1)} unit="%" detail={telemetry.remainingFlightTimeSeconds ? `${Math.ceil(telemetry.remainingFlightTimeSeconds / 60)} min remaining` : "Estimate unavailable"} />
        <MetricCard label="CAO ĐỘ TUYỆT ĐỐI" value={formatNumber(telemetry.altitudeMeters, 1)} unit="m" detail={telemetry.terrainClearanceMeters == null ? "WGS84 ellipsoid" : `${formatNumber(telemetry.terrainClearanceMeters, 1)} m trên terrain · ellipsoid`} />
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
      </section>

      <CommandLog commands={commands} />
    </>
  );
}

export function DockDetail({ dock, telemetry, pairedVehicle }: {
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
            ["Cao độ terrain (ellipsoid)", `${dock.ellipsoidHeightMeters.toFixed(2)} m`],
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
