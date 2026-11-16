import { useCallback, useEffect, useMemo, useState } from "react";
import { getMissionExecutions } from "./api";
import type { MissionExecution, MissionExecutionStatus, VehicleSummary } from "./types";

const activeStatuses = new Set<MissionExecutionStatus>([
  "Created",
  "Uploading",
  "Ready",
  "Starting",
  "Executing",
  "Paused",
  "Aborting",
  "Returning",
  "Landing",
]);

function formatTime(value?: string) {
  if (!value) return "--";
  return new Intl.DateTimeFormat("vi-VN", {
    day: "2-digit",
    month: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  }).format(new Date(value));
}

function shortId(value: string) {
  return value.slice(0, 8).toUpperCase();
}

export default function MissionExecutionManager({ vehicles }: { vehicles: VehicleSummary[] }) {
  const [vehicleId, setVehicleId] = useState("");
  const [executions, setExecutions] = useState<MissionExecution[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const next = await getMissionExecutions(vehicleId || undefined);
      setExecutions(next);
      setSelectedId((current) => current ?? next[0]?.id ?? null);
      setError(null);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể tải mission execution");
    }
  }, [vehicleId]);

  useEffect(() => {
    void load();
    const timer = window.setInterval(() => void load(), 1_000);
    return () => window.clearInterval(timer);
  }, [load]);

  const selected = executions.find((item) => item.id === selectedId) ?? executions[0];
  const counts = useMemo(() => ({
    total: executions.length,
    active: executions.filter((item) => activeStatuses.has(item.status)).length,
    completed: executions.filter((item) => item.status === "Completed").length,
    failed: executions.filter((item) => ["Failed", "Aborted"].includes(item.status)).length,
  }), [executions]);

  return (
    <section className="execution-manager">
      <div className="mission-toolbar panel">
        <div>
          <span className="eyebrow">MISSION OPERATIONS</span>
          <h2>Quản lý lần thực thi</h2>
        </div>
        <div className="mission-toolbar-fields">
          <label>
            <span>UAV</span>
            <select value={vehicleId} onChange={(event) => { setVehicleId(event.target.value); setSelectedId(null); }}>
              <option value="">Tất cả UAV</option>
              {vehicles.map((vehicle) => (
                <option key={vehicle.id} value={vehicle.id}>{vehicle.id} · {vehicle.displayName}</option>
              ))}
            </select>
          </label>
          <button className="secondary-action" onClick={() => void load()}>Làm mới</button>
        </div>
      </div>

      {error && <div className="planner-message error">{error}</div>}

      <div className="execution-summary">
        <div><span>TỔNG</span><strong>{counts.total}</strong></div>
        <div><span>ĐANG CHẠY</span><strong>{counts.active}</strong></div>
        <div><span>HOÀN THÀNH</span><strong>{counts.completed}</strong></div>
        <div><span>LỖI</span><strong>{counts.failed}</strong></div>
      </div>

      <div className="execution-workspace">
        <article className="panel execution-list-panel">
          <div className="card-heading">
            <div><span className="eyebrow">EXECUTION HISTORY</span><h3>Danh sách lần bay</h3></div>
          </div>
          {executions.length === 0 ? (
            <p className="empty-copy">Chưa có mission execution nào.</p>
          ) : (
            <div className="execution-table-wrap">
              <table className="execution-table">
                <thead><tr><th>ID</th><th>UAV</th><th>Loại</th><th>Trạng thái</th><th>Tiến độ</th><th>Bắt đầu</th></tr></thead>
                <tbody>
                  {executions.map((execution) => (
                    <tr
                      key={execution.id}
                      className={execution.id === selected?.id ? "selected" : ""}
                      onClick={() => setSelectedId(execution.id)}
                    >
                      <td>{shortId(execution.id)}</td>
                      <td>{execution.vehicleId}</td>
                      <td>{execution.type}</td>
                      <td><span className={`execution-status status-${execution.status.toLowerCase()}`}>{execution.status}</span></td>
                      <td>{execution.progressPercent.toFixed(0)}%</td>
                      <td>{formatTime(execution.startedAt ?? execution.createdAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </article>

        <aside className="panel execution-detail">
          <div className="card-heading">
            <div><span className="eyebrow">EXECUTION DETAIL</span><h3>Chi tiết lần bay</h3></div>
          </div>
          {selected ? (
            <>
              <div className="execution-progress">
                <div style={{ width: `${selected.progressPercent}%` }} />
              </div>
              <dl className="definition-list">
                <div><dt>Execution ID</dt><dd>{shortId(selected.id)}</dd></div>
                <div><dt>Mission definition</dt><dd>{shortId(selected.missionDefinitionId)} · v{selected.missionDefinitionVersion}</dd></div>
                <div><dt>Vehicle</dt><dd>{selected.vehicleId}</dd></div>
                <div><dt>Home Dock</dt><dd>{selected.homeDockId}</dd></div>
                <div><dt>Status</dt><dd>{selected.status}</dd></div>
                <div><dt>Waypoint</dt><dd>{selected.currentWaypointSequence ?? "--"} / {selected.waypointSnapshot.length}</dd></div>
                <div><dt>Created</dt><dd>{formatTime(selected.createdAt)}</dd></div>
                <div><dt>Started</dt><dd>{formatTime(selected.startedAt)}</dd></div>
                <div><dt>Completed</dt><dd>{formatTime(selected.completedAt)}</dd></div>
                <div><dt>Command</dt><dd>{selected.commandId ? shortId(selected.commandId) : "--"}</dd></div>
              </dl>
              {(selected.failureCode || selected.failureMessage) && (
                <div className="execution-error">
                  <strong>{selected.failureCode ?? "EXECUTION_FAILED"}</strong>
                  <span>{selected.failureMessage}</span>
                </div>
              )}
            </>
          ) : <p className="empty-copy">Chọn một lần thực thi để xem chi tiết.</p>}
        </aside>
      </div>
    </section>
  );
}
