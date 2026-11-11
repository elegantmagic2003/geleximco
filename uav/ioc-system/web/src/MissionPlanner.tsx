import { useEffect, useMemo, useRef, useState } from "react";
import {
  Map as MapLibreMap,
  Marker,
  NavigationControl,
  type GeoJSONSource,
  type MapMouseEvent,
} from "maplibre-gl";
import type { Feature, LineString } from "geojson";
import "maplibre-gl/dist/maplibre-gl.css";
import { createMission, getMissions, setActiveMission, updateMission, validateMission } from "./api";
import type {
  DockSummary,
  MissionDefinition,
  MissionValidationResult,
  MissionWaypointInput,
  SaveMissionDefinitionRequest,
  VehicleSummary,
} from "./types";

const defaultWaypoint = (latitude: number, longitude: number): MissionWaypointInput => ({
  latitude,
  longitude,
  altitudeMeters: 80,
  speedMetersPerSecond: 12,
  holdSeconds: 0,
});

function formatDistance(meters: number) {
  return meters >= 1000 ? `${(meters / 1000).toFixed(2)} km` : `${meters.toFixed(0)} m`;
}

function formatDuration(seconds: number) {
  const minutes = Math.floor(seconds / 60);
  const remainder = seconds % 60;
  return `${minutes}m ${remainder}s`;
}

export default function MissionPlanner({ vehicles, docks }: {
  vehicles: VehicleSummary[];
  docks: DockSummary[];
}) {
  const onlineVehicles = useMemo(() => vehicles.filter((vehicle) => vehicle.online), [vehicles]);
  const [vehicleId, setVehicleId] = useState("");
  const [missionId, setMissionId] = useState<string | null>(null);
  const [missionName, setMissionName] = useState("Tuyến tuần tra mới");
  const [waypoints, setWaypoints] = useState<MissionWaypointInput[]>([]);
  const [missions, setMissions] = useState<MissionDefinition[]>([]);
  const [validation, setValidation] = useState<MissionValidationResult | null>(null);
  const [addMode, setAddMode] = useState(true);
  const [saving, setSaving] = useState(false);
  const [settingActive, setSettingActive] = useState(false);
  const [hasUnsavedChanges, setHasUnsavedChanges] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [mapLoaded, setMapLoaded] = useState(false);
  const mapContainerRef = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<MapLibreMap | null>(null);
  const mapReadyRef = useRef(false);
  const addModeRef = useRef(addMode);
  const readOnlyRef = useRef(false);
  const waypointMarkersRef = useRef<Marker[]>([]);
  const homeMarkerRef = useRef<Marker | null>(null);

  useEffect(() => {
    addModeRef.current = addMode;
  }, [addMode]);

  useEffect(() => {
    if (!vehicleId && onlineVehicles[0]) setVehicleId(onlineVehicles[0].id);
  }, [onlineVehicles, vehicleId]);

  const selectedVehicle = vehicles.find((vehicle) => vehicle.id === vehicleId);
  const selectedMission = missionId ? missions.find((mission) => mission.id === missionId) : undefined;
  const isReadOnly = selectedMission?.status === "Active" || selectedMission?.status === "Inactive";
  const homeDock = selectedVehicle
    ? docks.find((dock) => dock.id === selectedVehicle.homeDockId)
    : undefined;

  useEffect(() => {
    readOnlyRef.current = isReadOnly;
    if (isReadOnly) setAddMode(false);
  }, [isReadOnly]);

  useEffect(() => {
    if (!vehicleId) return;
    getMissions(vehicleId)
      .then(setMissions)
      .catch((reason: Error) => setError(reason.message));
  }, [vehicleId]);

  useEffect(() => {
    if (!mapContainerRef.current || mapRef.current) return;
    const initialDock = docks[0];
    const map = new MapLibreMap({
      container: mapContainerRef.current,
      style: {
        version: 8,
        sources: {
          osm: {
            type: "raster",
            tiles: ["https://tile.openstreetmap.org/{z}/{x}/{y}.png"],
            tileSize: 256,
            attribution: "© OpenStreetMap contributors",
          },
        },
        layers: [{ id: "osm", type: "raster", source: "osm" }],
      },
      center: initialDock ? [initialDock.longitude, initialDock.latitude] : [105.8614, 20.9912],
      zoom: 14.5,
      pitch: 0,
    });
    map.addControl(new NavigationControl({ visualizePitch: true }), "top-right");
    map.on("load", () => {
      map.addSource("mission-route", {
        type: "geojson",
        data: { type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: [] } },
      });
      map.addLayer({
        id: "mission-route-glow",
        type: "line",
        source: "mission-route",
        paint: { "line-color": "#071118", "line-width": 7, "line-opacity": 0.68 },
      });
      map.addLayer({
        id: "mission-route-line",
        type: "line",
        source: "mission-route",
        paint: { "line-color": "#42d9cb", "line-width": 3, "line-opacity": 0.95 },
      });
      mapReadyRef.current = true;
      setMapLoaded(true);
    });
    map.on("click", (event: MapMouseEvent) => {
      if (!addModeRef.current || readOnlyRef.current) return;
      setWaypoints((current) => [...current, defaultWaypoint(event.lngLat.lat, event.lngLat.lng)]);
      setHasUnsavedChanges(true);
    });
    mapRef.current = map;
    return () => {
      waypointMarkersRef.current.forEach((marker) => marker.remove());
      homeMarkerRef.current?.remove();
      map.remove();
      mapRef.current = null;
      mapReadyRef.current = false;
    };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !homeDock) return;
    map.flyTo({ center: [homeDock.longitude, homeDock.latitude], zoom: 15, essential: true });
  }, [homeDock?.id, homeDock?.latitude, homeDock?.longitude]);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !mapReadyRef.current || !mapLoaded || !homeDock) return;

    waypointMarkersRef.current.forEach((marker) => marker.remove());
    waypointMarkersRef.current = [];
    homeMarkerRef.current?.remove();

    const homeElement = document.createElement("div");
    homeElement.className = "home-dock-marker";
    homeElement.textContent = "H";
    homeElement.title = homeDock.id;
    homeMarkerRef.current = new Marker({ element: homeElement })
      .setLngLat([homeDock.longitude, homeDock.latitude])
      .addTo(map);

    waypointMarkersRef.current = waypoints.map((waypoint, index) => {
      const element = document.createElement("button");
      element.className = "waypoint-map-marker";
      element.textContent = String(index + 1);
      element.title = `Waypoint ${index + 1}`;
      element.addEventListener("click", (event) => event.stopPropagation());
      const marker = new Marker({ element, draggable: !isReadOnly })
        .setLngLat([waypoint.longitude, waypoint.latitude])
        .addTo(map);
      marker.on("dragend", () => {
        const position = marker.getLngLat();
        setWaypoints((current) => current.map((item, itemIndex) => itemIndex === index
          ? { ...item, latitude: position.lat, longitude: position.lng }
          : item));
        setHasUnsavedChanges(true);
      });
      return marker;
    });

    const route: Feature<LineString> = {
      type: "Feature",
      properties: {},
      geometry: {
        type: "LineString",
        coordinates: [
          [homeDock.longitude, homeDock.latitude],
          ...waypoints.map((waypoint) => [waypoint.longitude, waypoint.latitude]),
          [homeDock.longitude, homeDock.latitude],
        ],
      },
    };
    (map.getSource("mission-route") as GeoJSONSource | undefined)?.setData(route);
  }, [homeDock, waypoints, mapLoaded, isReadOnly]);

  const request = useMemo<SaveMissionDefinitionRequest>(() => ({
    name: missionName,
    vehicleId,
    type: "Patrol",
    waypoints,
  }), [missionName, vehicleId, waypoints]);

  useEffect(() => {
    if (!vehicleId) return;
    const timeout = window.setTimeout(() => {
      validateMission(request)
        .then(setValidation)
        .catch((reason: Error) => setError(reason.message));
    }, 300);
    return () => window.clearTimeout(timeout);
  }, [request, vehicleId]);

  const updateWaypoint = (index: number, patch: Partial<MissionWaypointInput>) => {
    setWaypoints((current) => current.map((waypoint, itemIndex) => itemIndex === index
      ? { ...waypoint, ...patch }
      : waypoint));
    setHasUnsavedChanges(true);
  };

  const moveWaypoint = (index: number, direction: -1 | 1) => {
    setWaypoints((current) => {
      const target = index + direction;
      if (target < 0 || target >= current.length) return current;
      const next = [...current];
      [next[index], next[target]] = [next[target], next[index]];
      return next;
    });
    setHasUnsavedChanges(true);
  };

  const removeWaypoint = (index: number) => {
    setWaypoints((current) => current.filter((_, itemIndex) => itemIndex !== index));
    setHasUnsavedChanges(true);
  };

  const save = async () => {
    if (!validation?.isValid) return;
    setSaving(true);
    setError(null);
    setMessage(null);
    try {
      const saved = missionId
        ? await updateMission(missionId, request)
        : await createMission(request);
      setMissionId(saved.id);
      setMissions((current) => [saved, ...current.filter((item) => item.id !== saved.id)]);
      setMessage(`Đã lưu draft v${saved.version}`);
      setHasUnsavedChanges(false);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể lưu mission");
    } finally {
      setSaving(false);
    }
  };

  const newMission = () => {
    setMissionId(null);
    setMissionName("Tuyến tuần tra mới");
    setWaypoints([]);
    setMessage(null);
    setError(null);
    setHasUnsavedChanges(false);
  };

  const loadMission = (id: string) => {
    const mission = missions.find((item) => item.id === id);
    if (!mission) return;
    setMissionId(mission.id);
    setMissionName(mission.name);
    setWaypoints(mission.waypoints.map(({ latitude, longitude, altitudeMeters, speedMetersPerSecond, holdSeconds }) => ({
      latitude,
      longitude,
      altitudeMeters,
      speedMetersPerSecond,
      holdSeconds,
    })));
    setMessage(mission.status === "Draft"
      ? `Đang chỉnh sửa draft v${mission.version}`
      : `Đang xem tuyến ${mission.status.toLowerCase()} v${mission.version}`);
    setHasUnsavedChanges(false);
  };

  const setAsActiveRoute = async () => {
    if (!missionId || hasUnsavedChanges || !validation?.isValid) return;
    setSettingActive(true);
    setError(null);
    setMessage(null);
    try {
      const active = await setActiveMission(missionId);
      setMissions(await getMissions(vehicleId));
      setMessage(`Đã set “${active.name}” làm tuyến tuần tra cố định cho ${active.vehicleId}.`);
      setAddMode(false);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể set tuyến tuần tra");
    } finally {
      setSettingActive(false);
    }
  };

  return (
    <section className="mission-planner">
      <div className="mission-toolbar panel">
        <div>
          <span className="eyebrow">MISSION PLANNING</span>
          <h2>Thiết kế tuyến tuần tra</h2>
        </div>
        <div className="mission-toolbar-fields">
          <label>
            <span>UAV</span>
            <select value={vehicleId} onChange={(event) => { setVehicleId(event.target.value); setMissions([]); newMission(); }}>
              {onlineVehicles.map((vehicle) => <option key={vehicle.id} value={vehicle.id}>{vehicle.id} · {vehicle.displayName}</option>)}
            </select>
          </label>
          <label>
            <span>DRAFT ĐÃ LƯU</span>
            <select value={missionId ?? ""} onChange={(event) => event.target.value ? loadMission(event.target.value) : newMission()}>
              <option value="">Mission mới</option>
              {missions.map((mission) => <option key={mission.id} value={mission.id}>{mission.name} · v{mission.version} · {mission.status}</option>)}
            </select>
          </label>
          <button className="secondary-action" onClick={newMission}>Mission mới</button>
        </div>
      </div>

      {(error || message) && <div className={`planner-message ${error ? "error" : "success"}`}>{error ?? message}</div>}

      <div className="mission-workspace">
        <div className="mission-map-panel panel">
          <div className="map-toolbar">
            <div>
              <strong>{homeDock?.displayName ?? "Home Dock"}</strong>
              <span>{homeDock ? `${homeDock.latitude.toFixed(5)}, ${homeDock.longitude.toFixed(5)}` : "--"}</span>
            </div>
            <div className="map-mode-toggle">
              <button disabled={isReadOnly} className={addMode ? "active" : ""} onClick={() => setAddMode(true)}>+ Thêm waypoint</button>
              <button className={!addMode ? "active" : ""} onClick={() => setAddMode(false)}>Di chuyển bản đồ</button>
            </div>
          </div>
          <div ref={mapContainerRef} className={`mission-map ${addMode ? "adding" : ""}`} />
          <div className="map-instruction">
            <span>H</span> Home Dock
            <i /> Nhấn bản đồ để thêm · kéo marker để chỉnh vị trí
          </div>
        </div>

        <aside className="mission-editor panel">
          <div className="editor-heading">
            <div><span className="eyebrow">ROUTE DEFINITION</span><h3>Mission & waypoint</h3></div>
            <span className="count-badge">{waypoints.length}</span>
          </div>
          <div className="mission-form">
            <label className="field full-width">
              <span>TÊN MISSION</span>
              <input disabled={isReadOnly} value={missionName} maxLength={120} onChange={(event) => { setMissionName(event.target.value); setHasUnsavedChanges(true); }} />
            </label>
            <div className="route-summary">
              <div><span>HOME DOCK</span><strong>{homeDock?.id ?? "--"}</strong></div>
              <div><span>QUÃNG ĐƯỜNG</span><strong>{formatDistance(validation?.estimatedDistanceMeters ?? 0)}</strong></div>
              <div><span>THỜI GIAN ƯỚC TÍNH</span><strong>{formatDuration(validation?.estimatedDurationSeconds ?? 0)}</strong></div>
            </div>
          </div>

          <div className="waypoint-list">
            {waypoints.length === 0 && (
              <div className="waypoint-empty"><strong>Chưa có waypoint</strong><span>Bật “Thêm waypoint” rồi nhấn lên bản đồ.</span></div>
            )}
            {waypoints.map((waypoint, index) => (
              <article className="waypoint-editor" key={`${index}-${waypoint.latitude}-${waypoint.longitude}`}>
                <div className="waypoint-editor-heading">
                  <button className="waypoint-index" onClick={() => mapRef.current?.flyTo({ center: [waypoint.longitude, waypoint.latitude], zoom: 17 })}>{index + 1}</button>
                  <div><strong>Waypoint {index + 1}</strong><span>{waypoint.latitude.toFixed(6)}, {waypoint.longitude.toFixed(6)}</span></div>
                  <div className="waypoint-actions">
                    <button disabled={isReadOnly || index === 0} onClick={() => moveWaypoint(index, -1)}>↑</button>
                    <button disabled={isReadOnly || index === waypoints.length - 1} onClick={() => moveWaypoint(index, 1)}>↓</button>
                    <button disabled={isReadOnly} className="remove" onClick={() => removeWaypoint(index)}>×</button>
                  </div>
                </div>
                <div className="waypoint-fields">
                  <label><span>ĐỘ CAO (m)</span><input disabled={isReadOnly} type="number" min="10" max="500" value={waypoint.altitudeMeters} onChange={(event) => updateWaypoint(index, { altitudeMeters: Number(event.target.value) })} /></label>
                  <label><span>TỐC ĐỘ (m/s)</span><input disabled={isReadOnly} type="number" min="1" max="30" value={waypoint.speedMetersPerSecond} onChange={(event) => updateWaypoint(index, { speedMetersPerSecond: Number(event.target.value) })} /></label>
                  <label><span>GIỮ (giây)</span><input disabled={isReadOnly} type="number" min="0" max="600" value={waypoint.holdSeconds} onChange={(event) => updateWaypoint(index, { holdSeconds: Number(event.target.value) })} /></label>
                </div>
              </article>
            ))}
          </div>

          <div className="validation-area">
            {validation?.isValid ? (
              <span className="validation-ok">✓ Mission draft hợp lệ</span>
            ) : (
              <ul>{validation?.errors.map((item) => <li key={item}>{item}</li>)}</ul>
            )}
          </div>
          <div className="mission-actions">
            <button className="save-mission" disabled={isReadOnly || !validation?.isValid || saving} onClick={() => void save()}>{saving ? "Đang lưu..." : "Lưu draft"}</button>
            <button className="start-mission" disabled={!missionId || hasUnsavedChanges || !validation?.isValid || selectedMission?.status === "Active" || settingActive} onClick={() => void setAsActiveRoute()}>{settingActive ? "Đang set..." : selectedMission?.status === "Active" ? "Tuyến đang được set" : "Set tuyến cố định"}</button>
          </div>
          <p className="simulator-limits">Altitude 10–500 m và speed 1–30 m/s chỉ là giới hạn simulator, chưa phải specification UA.</p>
        </aside>
      </div>
    </section>
  );
}
