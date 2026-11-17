import { useEffect, useRef, useState } from "react";
import { Marker, type Map as MapLibreMap, type GeoJSONSource, type MapMouseEvent } from "maplibre-gl";
import { amendExecution } from "./api";
import type { DockSummary, MissionExecution, MissionWaypoint, VehicleTelemetry } from "./types";

export default function ExecutionRouteEditor({ execution, map, telemetry, home, onApplied }: {
  execution: MissionExecution | null; map: MapLibreMap | null; telemetry?: VehicleTelemetry; home?: DockSummary;
  onApplied: (execution: MissionExecution) => void;
}) {
  const [editing, setEditing] = useState(false);
  const [adding, setAdding] = useState(false);
  const [draft, setDraft] = useState<MissionWaypoint[]>([]);
  const [baseRevision, setBaseRevision] = useState(0);
  const [baseExecutionId, setBaseExecutionId] = useState("");
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const requestKeyRef = useRef<string | null>(null);
  const submittingRef = useRef(false);
  const plan = execution?.livePlan;
  const completed = plan?.completedWaypointIds ?? [];
  const points = editing ? draft : plan?.waypoints ?? execution?.waypointSnapshot ?? [];
  const stale = editing && (execution?.id !== baseExecutionId || plan?.revision !== baseRevision);
  const editable = Boolean(plan && ["Executing", "Paused"].includes(execution?.status ?? "") && plan.phase !== "Returning");

  useEffect(() => {
    if (!map || !editing || !adding || pending || stale || !editable) return;
    const add = (event: MapMouseEvent) => {
      setDraft(current => [...current, { id: crypto.randomUUID(), sequence: current.length + 1,
        latitude: event.lngLat.lat, longitude: event.lngLat.lng, altitudeMeters: 80,
        altitudeReference: "RelativeToHome", speedMetersPerSecond: 12, holdSeconds: 0 }]);
      requestKeyRef.current = null;
    };
    map.getCanvas().style.cursor = "crosshair";
    map.on("click", add);
    return () => { map.off("click", add); map.getCanvas().style.cursor = ""; };
  }, [map, editing, adding, pending, stale, editable]);

  // Separate accepted and proposed sources so draft clicks never change the executing route.
  useEffect(() => {
    if (!map) return;
    const sourceIds = ["execution-accepted", "execution-proposed"];
    for (const [index, id] of sourceIds.entries()) {
      if (!map.getSource(id)) map.addSource(id, { type: "geojson", data: { type: "FeatureCollection", features: [] } });
      if (!map.getLayer(id)) map.addLayer({ id, type: "line", source: id, paint: {
        "line-color": index === 0 ? "#42d9cb" : "#f3b85c", "line-width": index === 0 ? 4 : 3,
        ...(index === 1 ? { "line-dasharray": [2, 2] } : {}),
      } });
    }
    return () => { for (const id of sourceIds) { if (map.getLayer(id)) map.removeLayer(id); if (map.getSource(id)) map.removeSource(id); } };
  }, [map]);

  useEffect(() => {
    if (!map) return;
    const coordinates = (route: MissionWaypoint[]) => {
      const remaining = route.filter(p => !completed.includes(p.id)).map(p => [p.longitude, p.latitude]);
      return [...(telemetry ? [[telemetry.longitude, telemetry.latitude]] : []), ...remaining,
        ...(home ? [[home.longitude, home.latitude]] : [])];
    };
    const draw = (id: string, route: MissionWaypoint[]) => {
      const line = coordinates(route);
      (map.getSource(id) as GeoJSONSource | undefined)?.setData({ type: "FeatureCollection",
        features: line.length < 2 ? [] : [{ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: line } }] });
    };
    draw("execution-accepted", plan?.waypoints ?? []);
    draw("execution-proposed", editing ? draft : []);
    if (!editing) (map.getSource("execution-proposed") as GeoJSONSource | undefined)?.setData({ type: "FeatureCollection", features: [] });
  }, [map, plan, telemetry?.latitude, telemetry?.longitude, home, editing, draft]);

  useEffect(() => {
    if (!map) return;
    const markers = points.map((point, index) => {
      const element = document.createElement("button");
      element.className = `waypoint-map-marker ${completed.includes(point.id) ? "execution-completed" : ""}`;
      element.textContent = String(index + 1);
      element.title = `Waypoint ${index + 1}${point.id === plan?.currentWaypointId ? " · Đang thực hiện" : ""}`;
      const marker = new Marker({ element, draggable: editing && !pending && !stale && editable && !completed.includes(point.id) })
        .setLngLat([point.longitude, point.latitude]).addTo(map);
      marker.on("dragend", () => {
        const position = marker.getLngLat();
        setDraft(current => current.map(p => p.id === point.id ? { ...p, latitude: position.lat, longitude: position.lng } : p));
        requestKeyRef.current = null;
      });
      return marker;
    });
    if (home) markers.push(new Marker({ color: "#42d9cb" }).setLngLat([home.longitude, home.latitude]).addTo(map));
    if (editing) for (const removed of (plan?.waypoints ?? []).filter(p => !draft.some(d => d.id === p.id))) {
      const element = document.createElement("div");
      element.className = "waypoint-map-marker execution-removed"; element.textContent = "×"; element.title = "Waypoint sẽ bị xóa sau khi áp dụng";
      markers.push(new Marker({ element }).setLngLat([removed.longitude, removed.latitude]).addTo(map));
    }
    return () => markers.forEach(marker => marker.remove());
  }, [map, points, completed.join(","), plan?.currentWaypointId, home?.id, home?.latitude, home?.longitude, editing, pending, stale, editable]);

  const change = (id: string, patch: Partial<MissionWaypoint>) => {
    setDraft(current => current.map(point => point.id === id ? { ...point, ...patch } : point));
    requestKeyRef.current = null;
  };
  const apply = async () => {
    if (!execution || !editing || pending || submittingRef.current || stale || !editable) return;
    submittingRef.current = true;
    setPending(true); setMessage(null); setAdding(false);
    requestKeyRef.current ??= crypto.randomUUID();
    try {
      const updated = await amendExecution(execution.id, baseRevision, draft.map((p, i) => ({ ...p, sequence: i + 1 })), requestKeyRef.current);
      onApplied(updated); setEditing(false);
      setMessage(`Đã áp dụng revision ${updated.livePlan?.revision}. ${updated.status === "Paused" ? "UAV đang giữ vị trí; dùng RESUME khi muốn tiếp tục." : "UAV tiếp tục nhiệm vụ."}`);
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không thể áp dụng tuyến");
      requestKeyRef.current = null;
    } finally { submittingRef.current = false; setPending(false); }
  };

  return <aside className="mission-editor panel execution-route-editor">
    <div className="editor-heading"><div><span className="eyebrow">CHUYẾN BAY HIỆN TẠI</span><h3>Waypoint thực thi</h3></div>
      <span className="count-badge">r{plan?.revision ?? "--"}</span></div>
    <div className="mission-form"><p>{execution ? `${execution.vehicleId} · ${execution.id.slice(0, 8)} · ${execution.status}` : "UAV chưa có nhiệm vụ đang chạy."}</p>
      <p className="execution-route-note">Tuyến đã áp dụng: nét xanh liền. Bản nháp: nét vàng đứt. Các điểm đã hoàn thành được khóa.</p>
      {!editing ? <button className="secondary-action" disabled={!editable || !map} onClick={() => {
        setDraft(plan!.waypoints.map(p => ({ ...p }))); setBaseRevision(plan!.revision); setBaseExecutionId(execution!.id);
        setEditing(true); setMessage(null); requestKeyRef.current = null;
      }}>Điều chỉnh nhiệm vụ</button> : <div className="execution-edit-actions">
        <button className="secondary-action" disabled={pending || stale || !editable || !map} onClick={() => setAdding(value => !value)}>{adding ? "Dừng thêm điểm" : "+ Waypoint trên bản đồ"}</button>
        <button className="secondary-action" disabled={pending} onClick={() => { setEditing(false); setAdding(false); setMessage(null); }}>Hủy bản nháp</button>
      </div>}
      {adding && <p role="status">Nhấn trên bản đồ 2D để thêm waypoint. Kéo marker để đổi vị trí.</p>}
      {stale && <p role="alert">Chuyến bay đã có revision mới. Hủy bản nháp và tải lại trước khi sửa tiếp.</p>}
      {editing && !editable && <p role="alert">Nhiệm vụ đã đổi trạng thái; không thể áp dụng bản nháp này.</p>}
    </div>
    <div className="waypoint-list">{points.map((point, index) => {
      const done = completed.includes(point.id);
      const locked = !editing || pending || stale || !editable || done;
      return <article className={`waypoint-editor ${done ? "execution-completed" : ""}`} key={point.id}>
        <div className="waypoint-editor-heading"><button className="waypoint-index" onClick={() => map?.flyTo({ center: [point.longitude, point.latitude], zoom: 17 })}>{index + 1}</button>
          <div><strong>Waypoint {index + 1}</strong><span>{done ? "Đã hoàn thành" : point.id === plan?.currentWaypointId ? plan.phase === "Observing" ? "Đang quan sát" : "Đang tới" : "Chưa thực hiện"}</span>
            <span>{point.latitude.toFixed(6)}, {point.longitude.toFixed(6)}</span></div>
          <div className="waypoint-actions">
            {([-1, 1] as const).map(direction => <button key={direction} aria-label={`${direction < 0 ? "Đưa lên" : "Đưa xuống"} waypoint ${index + 1}`}
              disabled={locked || index + direction < completed.length || index + direction >= points.length} onClick={() => {
                setDraft(current => { const next = [...current]; [next[index], next[index + direction]] = [next[index + direction], next[index]]; return next; });
                requestKeyRef.current = null;
              }}>{direction < 0 ? "↑" : "↓"}</button>)}
            <button className="remove" aria-label={`Xóa waypoint ${index + 1}`} disabled={locked} onClick={() => {
            setDraft(current => current.filter(p => p.id !== point.id)); requestKeyRef.current = null;
          }}>×</button></div></div>
        <div className="waypoint-fields">
          <label><span>ĐỘ CAO (m)</span><input type="number" min="10" max="500" disabled={locked} value={point.altitudeMeters} onChange={e => change(point.id, { altitudeMeters: Number(e.target.value) })} /></label>
          <label><span>HỆ QUY CHIẾU</span><select disabled={locked} value={point.altitudeReference} onChange={e => change(point.id, { altitudeReference: e.target.value as MissionWaypoint["altitudeReference"] })}><option value="RelativeToHome">So với Home</option><option value="RelativeToTerrain">So với địa hình</option></select></label>
          <label><span>TỐC ĐỘ (m/s)</span><input type="number" min="1" max="30" disabled={locked} value={point.speedMetersPerSecond} onChange={e => change(point.id, { speedMetersPerSecond: Number(e.target.value) })} /></label>
          <label><span>TREO TỔNG (giây)</span><input type="number" min="0" max="600" disabled={locked} value={point.holdSeconds} onChange={e => change(point.id, { holdSeconds: Number(e.target.value) })} /></label>
        </div>
        {point.id === plan?.currentWaypointId && plan.phase === "Observing" && <p>Đã quan sát {plan.observedSeconds.toFixed(1)} giây · Còn {Math.max(0, point.holdSeconds - plan.observedSeconds).toFixed(1)} giây</p>}
      </article>;
    })}</div>
    {message && <div className="planner-message" role="status">{message}</div>}
    {editing && <div className="mission-actions"><button className="save-mission" disabled={pending || stale || !editable} onClick={() => void apply()}>
      {pending ? "Đang giữ vị trí và kiểm tra khả năng bay…" : "Kiểm tra & áp dụng vào chuyến bay"}</button></div>}
    {editing && <p className="simulator-limits">Chỉ khi áp dụng mới tạm giữ UAV để kiểm tra. Tuyến, vật cản, thời gian treo, pin và đường về đều được kiểm tra. Xóa hết điểm còn lại sẽ giữ vị trí chờ chỉ thị.</p>}
  </aside>;
}
