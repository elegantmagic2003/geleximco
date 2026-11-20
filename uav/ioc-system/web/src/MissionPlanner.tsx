import { useAuth } from "./app/AuthContext";
import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import {
  Map as MapLibreMap,
  Marker,
  NavigationControl,
  setWorkerUrl,
  type GeoJSONSource,
  type MapMouseEvent,
} from "maplibre-gl";
import type { Feature, LineString } from "geojson";
import "maplibre-gl/dist/maplibre-gl.css";
import ExecutionRouteEditor from "./ExecutionRouteEditor";
import { getActiveMissionExecution, getMissionExecution, getStoredBuildings, runMissionPreflight, startMission } from "./api";
import mapLibreWorkerUrl from "maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url";
import { createMission, createTrafficAlert, deleteMission, getMissions, getTrafficAlerts, setActiveMission, unsetActiveMission, updateMission, validateMission } from "./api";
import type {
  AlertSeverity,
  DockSummary,
  MissionDefinition,
  MissionExecution,
  MissionPreflightAssessment,
  MissionType,
  MissionValidationResult,
  MissionWaypointInput,
  SaveMissionDefinitionRequest,
  SaveTrafficAlertRequest,
  TrafficAlert,
  TrafficAlertType,
  VehicleSummary,
  VehicleTelemetry,
  StoredBuildingCollection,
} from "./types";

type ManualAlertDraft = SaveTrafficAlertRequest;

// Let Vite bundle the worker and its imports instead of resolving it relative
// to the optimized MapLibre module in node_modules/.vite/deps.
setWorkerUrl(mapLibreWorkerUrl);

const CesiumMissionView = lazy(() => import("./CesiumMissionView"));

const defaultWaypoint = (latitude: number, longitude: number): MissionWaypointInput => ({
  latitude,
  longitude,
  altitudeMeters: 80,
  altitudeReference: "Wgs84Ellipsoid",
  speedMetersPerSecond: 12,
  holdSeconds: 0,
});

const createManualAlertDraft = (latitude: number, longitude: number): ManualAlertDraft => ({
  title: "",
  description: "",
  type: "Unknown",
  severity: "Medium",
  latitude,
  longitude,
  roadSegment: "",
  direction: "",
  lane: "",
  kilometerMarker: "",
  sourceType: "Manual",
  detectedAt: new Date().toISOString(),
});

const alertTypes: Array<{ value: TrafficAlertType; label: string }> = [
  { value: "Unknown", label: "Chưa xác định" },
  { value: "Accident", label: "Tai nạn" },
  { value: "Congestion", label: "Ùn tắc" },
  { value: "StoppedVehicle", label: "Xe dừng bất thường" },
  { value: "WrongWayVehicle", label: "Xe đi ngược chiều" },
  { value: "Obstacle", label: "Vật cản" },
  { value: "LostCargo", label: "Rơi hàng hóa" },
  { value: "FireOrSmoke", label: "Cháy hoặc khói" },
  { value: "Pedestrian", label: "Người đi bộ" },
  { value: "RoadDamage", label: "Hư hỏng mặt đường" },
  { value: "WeatherHazard", label: "Thời tiết nguy hiểm" },
  { value: "Other", label: "Khác" },
];

const alertSeverities: AlertSeverity[] = ["Low", "Medium", "High", "Critical"];

function formatDistance(meters: number) {
  return meters >= 1000 ? `${(meters / 1000).toFixed(2)} km` : `${meters.toFixed(0)} m`;
}

function formatDuration(seconds: number) {
  const minutes = Math.floor(seconds / 60);
  const remainder = seconds % 60;
  return `${minutes}m ${remainder}s`;
}

export default function MissionPlanner({ vehicles, docks, vehicleTelemetry }: {
  vehicles: VehicleSummary[];
  docks: DockSummary[];
  vehicleTelemetry: Record<string, VehicleTelemetry>;
}) {
  const { can } = useAuth();
  const onlineVehicles = useMemo(() => vehicles.filter((vehicle) => vehicle.online), [vehicles]);
  const [vehicleId, setVehicleId] = useState(() => new URLSearchParams(window.location.search).get("vehicleId") ?? "");
  const [activeExecution, setActiveExecution] = useState<MissionExecution | null>(null);
  const [viewChoice, setViewChoice] = useState<{ vehicleId: string; live: boolean } | null>(null);
  const liveModeRef = useRef(false);
  const [missionId, setMissionId] = useState<string | null>(null);
  const [missionName, setMissionName] = useState("Tuyến tuần tra mới");
  const [missionType, setMissionType] = useState<MissionType>("Patrol");
  const [waypoints, setWaypoints] = useState<MissionWaypointInput[]>([]);
  const [missions, setMissions] = useState<MissionDefinition[]>([]);
  const [alerts, setAlerts] = useState<TrafficAlert[]>([]);
  const [selectedAlertId, setSelectedAlertId] = useState<string | null>(null);
  const [manualAlertDraft, setManualAlertDraft] = useState<ManualAlertDraft | null>(null);
  const [alertCreateMode, setAlertCreateMode] = useState(false);
  const [creatingAlert, setCreatingAlert] = useState(false);
  const [visibleLayers, setVisibleLayers] = useState({ vehicles: true, docks: true, alerts: true, buildings: true });
  const [buildingData, setBuildingData] = useState<StoredBuildingCollection | null>(null);
  const [buildingError, setBuildingError] = useState<string | null>(null);
  const [validation, setValidation] = useState<MissionValidationResult | null>(null);
  const [addMode, setAddMode] = useState(false);
  const [saving, setSaving] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [settingActive, setSettingActive] = useState(false);
  const [starting, setStarting] = useState<"PREFLIGHT" | "START_MISSION" | null>(null);
  const [preflight, setPreflight] = useState<MissionPreflightAssessment | null>(null);
  const startPendingRef = useRef(false);
  const missionStartKeysRef = useRef<Record<string, string>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [mapLoaded, setMapLoaded] = useState(false);
  const [mapViewMode, setMapViewMode] = useState<"2d" | "3d">("2d");
  const mapContainerRef = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<MapLibreMap | null>(null);
  const mapReadyRef = useRef(false);
  const addModeRef = useRef(addMode);
  const alertCreateModeRef = useRef(alertCreateMode);
  const readOnlyRef = useRef(false);
  const waypointMarkersRef = useRef<Marker[]>([]);
  const homeMarkerRef = useRef<Marker | null>(null);
  const vehicleMarkersRef = useRef<Marker[]>([]);
  const dockMarkersRef = useRef<Marker[]>([]);
  const alertMarkersRef = useRef<Marker[]>([]);
  const landingMarkerRef = useRef<Marker | null>(null);
  const focusLandingRef = useRef(false);
  const manualAlertMarkerRef = useRef<Marker | null>(null);

  useEffect(() => {
    addModeRef.current = addMode;
  }, [addMode]);

  useEffect(() => {
    alertCreateModeRef.current = alertCreateMode;
  }, [alertCreateMode]);

  useEffect(() => {
    if (!vehicleId && onlineVehicles[0]) setVehicleId(onlineVehicles[0].id);
  }, [onlineVehicles, vehicleId]);

  const request = useMemo<SaveMissionDefinitionRequest>(() => ({
    name: missionName.trim(),
    vehicleId,
    type: missionType,
    waypoints,
  }), [missionName, missionType, vehicleId, waypoints]);

  const selectedVehicle = vehicles.find((vehicle) => vehicle.id === vehicleId);
  const selectedMission = missionId ? missions.find((mission) => mission.id === missionId && mission.vehicleId === vehicleId) : undefined;
  const assignedMission = missions.find(mission => mission.vehicleId === vehicleId && mission.status === "Active");
  const hasUnsavedChanges = !selectedMission || request.name !== selectedMission.name ||
    request.type !== selectedMission.type || request.vehicleId !== selectedMission.vehicleId ||
    waypoints.length !== selectedMission.waypoints.length || waypoints.some((point, index) =>
      (Object.keys(point) as Array<keyof MissionWaypointInput>).some(key => point[key] !== selectedMission.waypoints[index]?.[key]));
  const matchesAssignedRoute = Boolean(selectedMission && assignedMission?.id === selectedMission.id &&
    assignedMission.version === selectedMission.version && !hasUnsavedChanges);
  const selectedAlert = selectedAlertId ? alerts.find((alert) => alert.id === selectedAlertId) : undefined;
  const liveMode = viewChoice?.vehicleId === vehicleId ? viewChoice.live : activeExecution?.vehicleId === vehicleId;
  const requestedExecutionId = new URLSearchParams(window.location.search).get("executionId");
  const mismatchedExecutionLink = Boolean(requestedExecutionId && activeExecution && requestedExecutionId !== activeExecution.id && viewChoice?.vehicleId !== vehicleId);
  const busy = saving || deleting || settingActive || starting !== null;
  const isReadOnly = !can("missions.write") || liveMode || busy || Boolean(selectedMission && selectedMission.status !== "Draft");
  const hasRunningExecution = activeExecution?.vehicleId === vehicleId &&
    !["Completed", "Cancelled", "Failed", "Aborted"].includes(activeExecution.status);
  const canStartMission = Boolean(can("missions.start") && can("missions.preflight") && selectedVehicle?.online && matchesAssignedRoute &&
    validation?.isValid && !hasRunningExecution &&
    ["Docked", "Charging", "Standby"].includes(selectedVehicle.flightState));
  const startHint = !selectedMission ? "Lưu tuyến mới rồi gắn cho UAV để bắt đầu."
    : hasUnsavedChanges ? "Có thay đổi chưa lưu. Lưu tuyến rồi gắn lại cho UAV."
    : !matchesAssignedRoute ? "Tuyến đang thiết lập chưa gắn với UAV. Gắn tuyến này trước khi bắt đầu."
    : hasRunningExecution ? "UAV đang có chuyến bay. Chỉnh tuyến đang bay trong Chuyến bay hiện tại."
    : !canStartMission ? "UAV phải trực tuyến, ở mặt đất và tuyến phải hợp lệ để bắt đầu."
    : "Bắt đầu nhiệm vụ sẽ kiểm tra terrain, công trình, pin và điều kiện UAV.";
  const visiblePreflight = !hasUnsavedChanges && preflight?.vehicleId === vehicleId &&
    preflight.missionDefinitionId === selectedMission?.id && preflight.missionDefinitionVersion === selectedMission.version ? preflight : null;
  const homeDock = selectedVehicle
    ? docks.find((dock) => dock.id === selectedVehicle.homeDockId)
    : undefined;

  useEffect(() => {
    liveModeRef.current = Boolean(liveMode);
    setAddMode(false); setAlertCreateMode(false);
  }, [liveMode]);

  useEffect(() => {
    let cancelled = false;
    let lastExecutionId = new URLSearchParams(window.location.search).get("executionId");
    if (!vehicleId) return;
    setActiveExecution(null);
    const load = async () => {
      try { let next = await getActiveMissionExecution(vehicleId);
        if (next) lastExecutionId = next.id;
        else if (lastExecutionId) next = await getMissionExecution(lastExecutionId);
        if (next?.vehicleId !== vehicleId) next = null;
        const received = next;
        if (!cancelled) setActiveExecution(current =>
        current?.id === received?.id && (current?.livePlan?.revision ?? 0) > (received?.livePlan?.revision ?? 0) ? current : received); }
      catch (reason) { if (!cancelled) setError(reason instanceof Error ? reason.message : "Không thể tải chuyến bay"); }
    };
    void load(); const timer = window.setInterval(() => void load(), 1000);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [vehicleId]);

  useEffect(() => {
    readOnlyRef.current = isReadOnly;
    if (isReadOnly) setAddMode(false);
  }, [isReadOnly]);

  useEffect(() => {
    if (!vehicleId) return;
    let cancelled = false;
    getMissions(vehicleId)
      .then(routes => { if (!cancelled) setMissions(routes); })
      .catch((reason: Error) => { if (!cancelled) setError(reason.message); });
    return () => { cancelled = true; };
  }, [vehicleId]);

  useEffect(() => {
    let cancelled = false;
    const loadAlerts = async () => {
      try {
        const next = await getTrafficAlerts();
        if (!cancelled) setAlerts(next);
      } catch (reason) {
        if (!cancelled) setError(reason instanceof Error ? reason.message : "Không thể tải cảnh báo giao thông");
      }
    };
    void loadAlerts();
    const timer = window.setInterval(() => void loadAlerts(), 5_000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !mapReadyRef.current || !mapLoaded) return;

    vehicleMarkersRef.current.forEach((marker) => marker.remove());
    dockMarkersRef.current.forEach((marker) => marker.remove());
    alertMarkersRef.current.forEach((marker) => marker.remove());
    vehicleMarkersRef.current = [];
    dockMarkersRef.current = [];
    alertMarkersRef.current = [];

    if (visibleLayers.vehicles) {
      vehicleMarkersRef.current = vehicles.flatMap((vehicle) => {
        const telemetry = vehicleTelemetry[vehicle.id];
        if (!telemetry) return [];
        const element = document.createElement("button");
        element.type = "button";
        element.className = `gis-marker uav-gis-marker ${vehicle.online ? "online" : "offline"}`;
        element.textContent = "U";
        element.title = `${vehicle.id} · ${vehicle.flightState}`;
        element.addEventListener("click", (event) => {
          event.stopPropagation();
          setVehicleId(vehicle.id);
          setSelectedAlertId(null);
          setAlertCreateMode(false);
          map.flyTo({ center: [telemetry.longitude, telemetry.latitude], zoom: 16, essential: true });
        });
        return [new Marker({ element })
          .setLngLat([telemetry.longitude, telemetry.latitude])
          .addTo(map)];
      });
    }

    if (visibleLayers.docks) {
      dockMarkersRef.current = docks
        .filter((dock) => dock.id !== homeDock?.id)
        .map((dock) => {
          const element = document.createElement("button");
          element.type = "button";
          element.className = `gis-marker dock-gis-marker ${dock.online ? "online" : "offline"}`;
          element.textContent = "D";
          element.title = `${dock.id} · ${dock.state}`;
          element.addEventListener("click", (event) => {
            event.stopPropagation();
            setSelectedAlertId(null);
            setAlertCreateMode(false);
            map.flyTo({ center: [dock.longitude, dock.latitude], zoom: 16, essential: true });
          });
          return new Marker({ element })
            .setLngLat([dock.longitude, dock.latitude])
            .addTo(map);
        });
    }

    if (visibleLayers.alerts) {
      alertMarkersRef.current = alerts.map((alert) => {
        const element = document.createElement("button");
        element.type = "button";
        element.className = `gis-marker alert-gis-marker severity-${alert.severity.toLowerCase()} status-${alert.status.toLowerCase()}`;
        element.textContent = "!";
        element.title = `${alert.code} · ${alert.title}`;
        element.addEventListener("click", (event) => {
          event.stopPropagation();
          setSelectedAlertId(alert.id);
          setAddMode(false);
          setAlertCreateMode(false);
          setManualAlertDraft(null);
          map.flyTo({ center: [alert.longitude, alert.latitude], zoom: 17, essential: true });
        });
        return new Marker({ element })
          .setLngLat([alert.longitude, alert.latitude])
          .addTo(map);
      });
    }
  }, [alerts, docks, homeDock?.id, mapLoaded, vehicleTelemetry, vehicles, visibleLayers]);

  useEffect(() => {
    const map = mapRef.current;
    if (!mapLoaded || !map || mapViewMode !== "2d") return;
    landingMarkerRef.current?.remove();
    landingMarkerRef.current = null;
    const telemetry = vehicleTelemetry[vehicleId];
    const target = telemetry?.landingTarget;
    const sourceId = "emergency-landing-approach";
    if (!map.getSource(sourceId)) {
      map.addSource(sourceId, { type: "geojson", data: { type: "FeatureCollection", features: [] } });
      map.addLayer({ id: sourceId, type: "line", source: sourceId, paint: { "line-color": "#f3b85c", "line-width": 3, "line-dasharray": [2, 2] } });
    }
    (map.getSource(sourceId) as GeoJSONSource).setData({ type: "FeatureCollection", features: target && telemetry?.inAir ? [{
      type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: [[telemetry.longitude, telemetry.latitude], [target.longitude, target.latitude]] },
    }] : [] });
    if (target) {
      const element = document.createElement("div");
      element.className = "gis-marker landing-gis-marker";
      element.textContent = "L";
      element.title = `Điểm đáp ${vehicleId} · ${target.latitude.toFixed(6)}, ${target.longitude.toFixed(6)} · ${target.source}`;
      landingMarkerRef.current = new Marker({ element }).setLngLat([target.longitude, target.latitude]).addTo(map);
      if (focusLandingRef.current) {
        map.flyTo({ center: [target.longitude, target.latitude], zoom: 18 });
        focusLandingRef.current = false;
      }
    }
    return () => { landingMarkerRef.current?.remove(); landingMarkerRef.current = null; };
  }, [mapLoaded, mapViewMode, vehicleId, vehicleTelemetry]);

  useEffect(() => {
    if (mapViewMode !== "2d" || !mapContainerRef.current || mapRef.current) return;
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
      bearing: 0,
      pitch: 0,
      maxPitch: 0,
      dragRotate: false,
      touchPitch: false,
      pitchWithRotate: false,
    });
    map.touchZoomRotate.disableRotation();
    map.addControl(new NavigationControl({ showCompass: false, showZoom: true }), "top-right");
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
      if (liveModeRef.current) return;
      if (alertCreateModeRef.current) {
        setSelectedAlertId(null);
        setManualAlertDraft(createManualAlertDraft(event.lngLat.lat, event.lngLat.lng));
        setAlertCreateMode(false);
        return;
      }
      if (!addModeRef.current || readOnlyRef.current) return;
      setWaypoints((current) => [...current, defaultWaypoint(event.lngLat.lat, event.lngLat.lng)]);
    });
    mapRef.current = map;
    return () => {
      waypointMarkersRef.current.forEach((marker) => marker.remove());
      homeMarkerRef.current?.remove();
      vehicleMarkersRef.current.forEach((marker) => marker.remove());
      dockMarkersRef.current.forEach((marker) => marker.remove());
      alertMarkersRef.current.forEach((marker) => marker.remove());
      manualAlertMarkerRef.current?.remove();
      map.remove();
      mapRef.current = null;
      mapReadyRef.current = false;
      setMapLoaded(false);
    };
  }, [mapViewMode]);

  useEffect(() => {
    const map = mapRef.current;
    manualAlertMarkerRef.current?.remove();
    manualAlertMarkerRef.current = null;
    if (!map || !manualAlertDraft) return;

    const element = document.createElement("div");
    element.className = "gis-marker alert-gis-marker manual-alert-marker";
    element.textContent = "+";
    element.title = "Vị trí cảnh báo thủ công";
    const marker = new Marker({ element, draggable: true })
      .setLngLat([manualAlertDraft.longitude, manualAlertDraft.latitude])
      .addTo(map);
    marker.on("dragend", () => {
      const position = marker.getLngLat();
      setManualAlertDraft((current) => current
        ? { ...current, latitude: position.lat, longitude: position.lng }
        : current);
    });
    manualAlertMarkerRef.current = marker;
    return () => {
      marker.remove();
      if (manualAlertMarkerRef.current === marker) manualAlertMarkerRef.current = null;
    };
  }, [manualAlertDraft?.latitude, manualAlertDraft?.longitude]);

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
    if (liveMode) {
      (map.getSource("mission-route") as GeoJSONSource | undefined)?.setData({ type: "FeatureCollection", features: [] });
      return;
    }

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
  }, [homeDock, waypoints, mapLoaded, isReadOnly, liveMode]);

  useEffect(() => {
    if (!vehicleId || liveMode) return;
    const timeout = window.setTimeout(() => {
      validateMission(request)
        .then(setValidation)
        .catch((reason: Error) => setError(reason.message));
    }, 300);
    return () => window.clearTimeout(timeout);
  }, [request, vehicleId, liveMode]);

  const updateWaypoint = (index: number, patch: Partial<MissionWaypointInput>) => {
    setWaypoints((current) => current.map((waypoint, itemIndex) => itemIndex === index
      ? { ...waypoint, ...patch }
      : waypoint));
  };

  const moveWaypoint = (index: number, direction: -1 | 1) => {
    setWaypoints((current) => {
      const target = index + direction;
      if (target < 0 || target >= current.length) return current;
      const next = [...current];
      [next[index], next[target]] = [next[target], next[index]];
      return next;
    });
  };

  const removeWaypoint = (index: number) => {
    setWaypoints((current) => current.filter((_, itemIndex) => itemIndex !== index));
  };

  const save = async () => {
    if (isReadOnly || !hasUnsavedChanges || !validation?.isValid) return;
    setSaving(true);
    setError(null);
    setMessage(null);
    try {
      const saved = missionId
        ? await updateMission(missionId, request)
        : await createMission(request);
      setMissionId(saved.id);
      setMissions((current) => [saved, ...current.filter((item) => item.id !== saved.id)]);
      setMessage(`Đã lưu tuyến mẫu v${saved.version}. Chuyến bay hiện tại giữ nguyên tuyến execution.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể lưu mission");
    } finally {
      setSaving(false);
    }
  };

  const newMission = () => {
    setMissionId(null);
    setMissionName("Tuyến tuần tra mới");
    setMissionType("Patrol");
    setWaypoints([]);
    setMessage(null);
    setError(null);
  };

  const deleteRoute = async () => {
    if (selectedMission?.status === "Active") return;
    if (!missionId || deleting || !window.confirm(`Xóa tuyến mẫu “${missionName}”? Lịch sử và chuyến bay đang chạy vẫn được giữ nguyên. Tuyến sẽ không còn dùng để bắt đầu chuyến bay mới.`)) return;
    setDeleting(true); setError(null); setMessage(null);
    try {
      await deleteMission(missionId);
      setMissions(current => current.filter(mission => mission.id !== missionId));
      newMission();
      setMessage("Đã xóa tuyến mẫu. Lịch sử và execution đang chạy được giữ nguyên.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "Không thể xóa tuyến"); }
    finally { setDeleting(false); }
  };

  const loadMission = (id: string) => {
    const mission = missions.find((item) => item.id === id);
    if (!mission) return;
    setMissionId(mission.id);
    setMissionName(mission.name);
    setMissionType(mission.type);
    setWaypoints(mission.waypoints.map(({ latitude, longitude, altitudeMeters, altitudeReference, speedMetersPerSecond, holdSeconds }) => ({
      latitude,
      longitude,
      altitudeMeters,
      altitudeReference,
      speedMetersPerSecond,
      holdSeconds,
    })));
    setMessage(mission.status === "Draft"
      ? `Đang chỉnh sửa draft v${mission.version}`
      : `Đang xem tuyến ${mission.status.toLowerCase()} v${mission.version}`);
  };

  const createIncidentResponseRoute = (alert: TrafficAlert) => {
    setMissionId(null);
    setMissionName(`Xử lý ${alert.code}`);
    setMissionType("IncidentResponse");
    setWaypoints([defaultWaypoint(alert.latitude, alert.longitude)]);
    setMessage(`Đã dùng vị trí ${alert.code} làm điểm xử lý sự cố. Có thể thêm waypoint tiếp cận nếu cần.`);
    setError(null);
    setAddMode(true);
    mapRef.current?.flyTo({ center: [alert.longitude, alert.latitude], zoom: 16, essential: true });
  };

  const beginManualAlert = () => {
    setAddMode(false);
    setSelectedAlertId(null);
    setManualAlertDraft(null);
    setAlertCreateMode(true);
    setMessage("Nhấn lên bản đồ để chọn vị trí cảnh báo.");
    setError(null);
  };

  const cancelManualAlert = () => {
    setAlertCreateMode(false);
    setManualAlertDraft(null);
    setMessage(null);
  };

  const updateManualAlert = (patch: Partial<ManualAlertDraft>) => {
    setManualAlertDraft((current) => current ? { ...current, ...patch } : current);
  };

  const saveManualAlert = async () => {
    if (!manualAlertDraft || !manualAlertDraft.title.trim()) {
      setError("Cần nhập tiêu đề cảnh báo.");
      return;
    }

    setCreatingAlert(true);
    setError(null);
    try {
      const created = await createTrafficAlert(manualAlertDraft);
      setAlerts((current) => [created, ...current.filter((alert) => alert.id !== created.id)]);
      setVisibleLayers((current) => ({ ...current, alerts: true }));
      setSelectedAlertId(created.id);
      setManualAlertDraft(null);
      setAlertCreateMode(false);
      setMessage(`Đã tạo cảnh báo ${created.code}.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể tạo cảnh báo");
    } finally {
      setCreatingAlert(false);
    }
  };

  const toggleLayer = (layer: keyof typeof visibleLayers) => {
    setVisibleLayers((current) => ({ ...current, [layer]: !current[layer] }));
  };

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      try {
        const data = await getStoredBuildings(controller.signal);
        if (!controller.signal.aborted) { setBuildingData(data); setBuildingError(null); }
      } catch (reason) {
        if (!controller.signal.aborted) setBuildingError(reason instanceof Error ? reason.message : "Không tải được dữ liệu công trình.");
      }
    };
    void load();
    const timer = window.setInterval(() => void load(), 60_000);
    return () => { controller.abort(); window.clearInterval(timer); };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !mapLoaded || !buildingData) return;
    const source = map.getSource("stored-buildings") as GeoJSONSource | undefined;
    if (source) source.setData(buildingData);
    else {
      map.addSource("stored-buildings", { type: "geojson", data: buildingData });
      map.addLayer({ id: "stored-buildings", type: "fill", source: "stored-buildings",
        paint: { "fill-color": "#42d9cb", "fill-opacity": 0.22, "fill-outline-color": "#86aaa6" } }, "mission-route-glow");
    }
    map.setLayoutProperty("stored-buildings", "visibility", visibleLayers.buildings ? "visible" : "none");
  }, [buildingData, mapLoaded, visibleLayers.buildings]);

  const setAsActiveRoute = async () => {
    if (!selectedMission || busy || liveMode) return;
    const assign = selectedMission.status === "Draft";
    if (assign && (hasUnsavedChanges || !validation?.isValid)) return;
    setSettingActive(true);
    setError(null);
    setMessage(null);
    try {
      const route = assign ? await setActiveMission(selectedMission.id) : await unsetActiveMission(selectedMission.id);
      setMissions(await getMissions(vehicleId));
      setPreflight(null);
      setMessage(assign ? `Đã gắn “${route.name}” v${route.version} cho ${route.vehicleId}.` : `Đã gỡ “${route.name}” về Draft. Có thể chỉnh sửa; không cần gắn tuyến khác.`);
      setAddMode(false);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể gắn/gỡ tuyến");
    } finally {
      setSettingActive(false);
    }
  };

  const beginMission = async () => {
    if (!selectedMission || !canStartMission || startPendingRef.current) return;
    startPendingRef.current = true;
    setStarting("PREFLIGHT");
    setPreflight(null); setError(null); setMessage(null);
    const key = missionStartKeysRef.current[vehicleId] ?? `${vehicleId}-start-${crypto.randomUUID()}`;
    missionStartKeysRef.current[vehicleId] = key;
    try {
      const assessment = await runMissionPreflight(vehicleId);
      if (assessment.missionDefinitionId !== selectedMission.id || assessment.missionDefinitionVersion !== selectedMission.version) {
        setMissions(await getMissions(vehicleId));
        throw new Error("Tuyến hoạt động đã thay đổi. Chọn lại tuyến và kiểm tra trước khi bắt đầu.");
      }
      setPreflight(assessment);
      if (assessment.decision !== "Accepted") {
        throw new Error(assessment.checks.filter(check => check.status === "Failed").map(check => check.message).join(" · ") || "Preflight rejected");
      }
      if (!window.confirm(
        `Bắt đầu tuyến “${selectedMission.name}” v${selectedMission.version} với ${vehicleId}?\n\n` +
        `PREFLIGHT ACCEPTED · Pin khi hạ cánh: ${assessment.projectedLandingBatteryPercent.toFixed(1)}%\n` +
        `Khoảng cách terrain nhỏ nhất: ${assessment.minimumTerrainClearanceMeters?.toFixed(1) ?? "--"} m\n` +
        `Khoảng cách công trình nhỏ nhất: ${assessment.minimumObstacleClearanceMeters?.toFixed(1) ?? "N/A"} m\n` +
        `${assessment.mappedObstacleCount} công trình OSM. OSM chưa bảo đảm phủ cây, dây điện và vật cản tạm thời.`,
      )) return;
      setStarting("START_MISSION");
      const result = await startMission(vehicleId, key, selectedMission);
      setActiveExecution(result.execution);
      setViewChoice({ vehicleId, live: true });
      if (result.preflight) setPreflight(result.preflight);
      delete missionStartKeysRef.current[vehicleId];
      setMessage(`Đã bắt đầu nhiệm vụ với ${vehicleId}. Theo dõi tiến trình trên bản đồ; mở Live Monitor khi cần xem camera.`);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Không thể bắt đầu nhiệm vụ");
      void getMissions(vehicleId).then(setMissions).catch(() => {});
    } finally {
      startPendingRef.current = false;
      setStarting(null);
    }
  };

  return (
    <section className="mission-planner">
      <div className="mission-toolbar panel">
        <div>
          <span className="eyebrow">GIS OPERATIONS</span>
          <h2>Bản đồ giám sát và thiết kế tuyến</h2>
        </div>
        <div className="mission-toolbar-fields">
          <div className="map-view-toggle" aria-label="Ngữ cảnh tuyến">
            <button disabled={busy} className={!liveMode ? "active" : ""} onClick={() => setViewChoice({ vehicleId, live: false })}>Tuyến mẫu</button>
            <button disabled={busy} className={liveMode ? "active" : ""} onClick={() => setViewChoice({ vehicleId, live: true })}>Chuyến bay hiện tại</button>
          </div>
          <label>
            <span>UAV</span>
            <select disabled={busy} value={vehicleId} onChange={(event) => { setVehicleId(event.target.value); setMissions([]); newMission(); }}>
              {onlineVehicles.map((vehicle) => <option key={vehicle.id} value={vehicle.id}>{vehicle.id} · {vehicle.displayName}</option>)}
            </select>
          </label>
          {!liveMode && <label>
            <span>TUYẾN ĐÃ LƯU</span>
            <select disabled={busy} value={missionId ?? ""} onChange={(event) => event.target.value ? loadMission(event.target.value) : newMission()}>
              <option value="">Mission mới</option>
              {missions.map((mission) => <option key={mission.id} value={mission.id}>{mission.name} · v{mission.version} · {mission.status}</option>)}
            </select>
          </label>}
          {!liveMode && <button disabled={busy} className="secondary-action" onClick={newMission}>Mission mới</button>}
          {vehicleTelemetry[vehicleId]?.inAir && <Link className="monitor-edit-route" to={`/monitor?vehicleId=${encodeURIComponent(vehicleId)}`}>Theo dõi trên Live Monitor</Link>}
        </div>
      </div>

      {(error || message) && <div className={`planner-message ${error ? "error" : "success"}`}>{error ?? message}</div>}
      <div className="planner-message" role="status">
        Công trình DB: {buildingError ?? (buildingData
          ? `${buildingData.features.length} công trình · ${!buildingData.complete ? "chưa đồng bộ đủ vùng" : buildingData.stale ? "cần cập nhật dữ liệu" : "đã đồng bộ"}${buildingData.syncedAt ? ` · ${new Date(buildingData.syncedAt).toLocaleString("vi-VN")}` : ""}${buildingData.failedTiles ? ` · ${buildingData.failedTiles} ô đồng bộ lỗi` : ""}`
          : "đang tải…")}
      </div>
      {vehicleTelemetry[vehicleId]?.landingTarget && <div className="planner-message" role="status">
        Điểm đáp khẩn cấp: {vehicleTelemetry[vehicleId].landingTarget.latitude.toFixed(6)}, {vehicleTelemetry[vehicleId].landingTarget.longitude.toFixed(6)}
        <button className="secondary-action" onClick={() => {
          const target = vehicleTelemetry[vehicleId].landingTarget!;
          setMapViewMode("2d");
          focusLandingRef.current = true;
          if (mapRef.current) {
            mapRef.current.flyTo({ center: [target.longitude, target.latitude], zoom: 18 });
            focusLandingRef.current = false;
          }
        }}>Xem điểm đáp</button>
      </div>}
      {mismatchedExecutionLink && <div className="planner-message error" role="alert">Liên kết đang trỏ tới một chuyến bay khác. Chọn “Chuyến bay hiện tại” để xác nhận mở execution đang chạy.</div>}

      <div className="mission-workspace">
        <div className="mission-map-panel panel">
          <div className="map-toolbar">
            <div>
              <strong>LIVE OPERATIONS MAP</strong>
              <span>{vehicles.length} UAV · {docks.length} Dock · {alerts.length} cảnh báo</span>
            </div>
            <div className="map-layer-toggle" aria-label="Lớp dữ liệu bản đồ">
              <button className={visibleLayers.vehicles ? "active" : ""} onClick={() => toggleLayer("vehicles")}>UAV</button>
              <button className={visibleLayers.docks ? "active" : ""} onClick={() => toggleLayer("docks")}>Dock</button>
              <button className={visibleLayers.alerts ? "active" : ""} onClick={() => toggleLayer("alerts")}>Cảnh báo</button>
              <button className={visibleLayers.buildings ? "active" : ""} onClick={() => toggleLayer("buildings")}>Công trình DB</button>
            </div>
            <div className="map-view-toggle" aria-label="Chế độ hiển thị bản đồ">
              <button className={mapViewMode === "2d" ? "active" : ""} onClick={() => setMapViewMode("2d")}>2D</button>
              <button className={mapViewMode === "3d" ? "active" : ""} onClick={() => { setMapViewMode("3d"); setAddMode(false); setAlertCreateMode(false); }}>3D</button>
            </div>
            {!liveMode && <div className="map-mode-toggle">
              <button className={!addMode && !alertCreateMode && !manualAlertDraft ? "active" : ""} onClick={() => { setAddMode(false); setAlertCreateMode(false); }}>Theo dõi</button>
              <button disabled={isReadOnly || mapViewMode === "3d"} className={addMode ? "active" : ""} onClick={() => { setAddMode(true); setAlertCreateMode(false); }}>+ Waypoint</button>
              <button disabled={!can("alerts.write") || mapViewMode === "3d"} className={alertCreateMode || manualAlertDraft ? "active alert-mode" : "alert-mode"} onClick={beginManualAlert}>+ Cảnh báo</button>
            </div>}
          </div>
          {mapViewMode === "2d" ? (
            <div ref={mapContainerRef} className={`mission-map ${addMode ? "adding" : ""} ${alertCreateMode ? "alerting" : ""}`} />
          ) : (
            <Suspense fallback={<div className="cesium-loading">Đang khởi tạo bản đồ 3D...</div>}>
              <CesiumMissionView
                vehicles={vehicles}
                docks={docks}
                alerts={alerts}
                vehicleTelemetry={vehicleTelemetry}
                waypoints={liveMode ? activeExecution?.livePlan?.waypoints ?? [] : waypoints}
                homeDock={homeDock}
                selectedVehicleId={vehicleId}
                visibleLayers={visibleLayers}
                buildingData={buildingData}
              />
            </Suspense>
          )}
          {manualAlertDraft && (
            <article className="map-alert-card manual-alert-form">
              <div className="map-alert-heading">
                <div><span>MANUAL ALERT</span><strong>Tạo cảnh báo sự cố</strong></div>
                <button onClick={cancelManualAlert}>×</button>
              </div>
              <label>
                <span>TIÊU ĐỀ *</span>
                <input autoFocus maxLength={200} value={manualAlertDraft.title} onChange={(event) => updateManualAlert({ title: event.target.value })} placeholder="Ví dụ: Xe dừng tại làn khẩn cấp" />
              </label>
              <div className="manual-alert-grid">
                <label>
                  <span>LOẠI SỰ CỐ</span>
                  <select value={manualAlertDraft.type} onChange={(event) => updateManualAlert({ type: event.target.value as TrafficAlertType })}>
                    {alertTypes.map((type) => <option key={type.value} value={type.value}>{type.label}</option>)}
                  </select>
                </label>
                <label>
                  <span>MỨC ĐỘ</span>
                  <select value={manualAlertDraft.severity} onChange={(event) => updateManualAlert({ severity: event.target.value as AlertSeverity })}>
                    {alertSeverities.map((severity) => <option key={severity} value={severity}>{severity}</option>)}
                  </select>
                </label>
              </div>
              <label>
                <span>MÔ TẢ</span>
                <textarea maxLength={2000} value={manualAlertDraft.description} onChange={(event) => updateManualAlert({ description: event.target.value })} placeholder="Thông tin quan sát được..." />
              </label>
              <div className="manual-alert-grid">
                <label><span>ĐOẠN ĐƯỜNG</span><input value={manualAlertDraft.roadSegment} onChange={(event) => updateManualAlert({ roadSegment: event.target.value })} /></label>
                <label><span>KM</span><input value={manualAlertDraft.kilometerMarker} onChange={(event) => updateManualAlert({ kilometerMarker: event.target.value })} /></label>
                <label><span>HƯỚNG</span><input value={manualAlertDraft.direction} onChange={(event) => updateManualAlert({ direction: event.target.value })} /></label>
                <label><span>LÀN</span><input value={manualAlertDraft.lane} onChange={(event) => updateManualAlert({ lane: event.target.value })} /></label>
              </div>
              <div className="manual-alert-coordinates">
                <span>LAT {manualAlertDraft.latitude.toFixed(6)}</span>
                <span>LNG {manualAlertDraft.longitude.toFixed(6)}</span>
                <small>Có thể kéo marker để chỉnh vị trí</small>
              </div>
              <div className="manual-alert-actions">
                <button className="secondary-action" onClick={cancelManualAlert}>Hủy</button>
                <button className="create-incident-route" disabled={creatingAlert || !manualAlertDraft.title.trim()} onClick={() => void saveManualAlert()}>{creatingAlert ? "Đang lưu..." : "Tạo cảnh báo"}</button>
              </div>
            </article>
          )}
          {!manualAlertDraft && selectedAlert && (
            <article className="map-alert-card">
              <div className="map-alert-heading">
                <div><span>{selectedAlert.code}</span><strong>{selectedAlert.title}</strong></div>
                <button onClick={() => setSelectedAlertId(null)}>×</button>
              </div>
              <div className="map-alert-badges">
                <span className={`severity-${selectedAlert.severity.toLowerCase()}`}>{selectedAlert.severity}</span>
                <span>{selectedAlert.type}</span>
                <span>{selectedAlert.status}</span>
              </div>
              <dl>
                <div><dt>Vị trí</dt><dd>{selectedAlert.kilometerMarker ?? `${selectedAlert.latitude.toFixed(5)}, ${selectedAlert.longitude.toFixed(5)}`}</dd></div>
                <div><dt>Hướng / làn</dt><dd>{[selectedAlert.direction, selectedAlert.lane].filter(Boolean).join(" · ") || "--"}</dd></div>
                <div><dt>Nguồn</dt><dd>{selectedAlert.sourceId ?? selectedAlert.sourceType}</dd></div>
              </dl>
              <button disabled={!can("missions.write") || busy} className="create-incident-route" onClick={() => createIncidentResponseRoute(selectedAlert)}>Tạo tuyến xử lý sự cố</button>
            </article>
          )}
          <div className="map-instruction">
            <span>U</span> UAV <span className="dock-legend">D</span> Dock <span className="alert-legend">!</span> Cảnh báo
            <i /> {alertCreateMode ? "Nhấn bản đồ để chọn vị trí cảnh báo" : manualAlertDraft ? "Hoàn thiện thông tin cảnh báo" : addMode ? "Nhấn bản đồ để thêm waypoint" : "Chọn đối tượng để xem thông tin"}
          </div>
        </div>

        {liveMode ? <ExecutionRouteEditor key={vehicleId} execution={!mismatchedExecutionLink && activeExecution?.vehicleId === vehicleId ? activeExecution : null}
          map={mapLoaded && mapViewMode === "2d" ? mapRef.current : null} telemetry={vehicleTelemetry[vehicleId]}
          home={homeDock} onApplied={setActiveExecution} /> : <aside className="mission-editor panel">
          <div className="editor-heading">
            <div><span className="eyebrow">ROUTE DEFINITION</span><h3>Mission & waypoint</h3></div>
            <span className="count-badge">{waypoints.length}</span>
          </div>
          <div className="mission-form">
            <p className="execution-route-note">Tuyến gắn với UAV: <strong>{assignedMission ? `${assignedMission.name} · v${assignedMission.version}` : "Chưa gắn tuyến"}</strong></p>
            <p className="execution-route-note">Đang thiết lập: {selectedMission ? `${selectedMission.name} · v${selectedMission.version} · ${selectedMission.status}` : "Tuyến mới"}. {selectedMission?.status === "Active" ? "Gỡ tuyến trước khi chỉnh sửa." : selectedMission?.status === "Inactive" ? "Chuyển về nháp trước khi chỉnh sửa." : hasUnsavedChanges ? "Có thay đổi chưa lưu." : "Đã khớp bản lưu."}</p>
            <div className="mission-definition-fields">
              <label className="field">
                <span>TÊN MISSION</span>
                <input disabled={isReadOnly} value={missionName} maxLength={120} onChange={(event) => { setMissionName(event.target.value); }} />
              </label>
              <label className="field">
                <span>LOẠI MISSION</span>
                <select disabled={isReadOnly} value={missionType} onChange={(event) => { setMissionType(event.target.value as MissionType); }}>
                  <option value="Patrol">Patrol</option>
                  <option value="IncidentResponse">Incident response</option>
                </select>
              </label>
            </div>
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
                  <label><span>CAO ĐỘ TUYỆT ĐỐI (m)</span><input disabled={isReadOnly} type="number" min="-1000" max="500" value={waypoint.altitudeMeters} onChange={(event) => updateWaypoint(index, { altitudeMeters: Number(event.target.value) })} /></label>
                  <label><span>TỐC ĐỘ (m/s)</span><input disabled={isReadOnly} type="number" min="1" max="30" value={waypoint.speedMetersPerSecond} onChange={(event) => updateWaypoint(index, { speedMetersPerSecond: Number(event.target.value) })} /></label>
                  <label><span>GIỮ (giây)</span><input disabled={isReadOnly} type="number" min="0" max="600" value={waypoint.holdSeconds} onChange={(event) => updateWaypoint(index, { holdSeconds: Number(event.target.value) })} /></label>
                </div>
              </article>
            ))}
          </div>

          <div className="validation-area">
            {validation?.isValid ? (
              <span className="validation-ok">✓ Thông tin tuyến hợp lệ. Khả năng bay được kiểm tra bằng preflight khi thực thi.</span>
            ) : (
              <ul>{validation?.errors.map((item) => <li key={item}>{item}</li>)}</ul>
            )}
          </div>
          {visiblePreflight && <div className={`preflight-summary preflight-${visiblePreflight.decision.toLowerCase()}`}>
            <strong>PREFLIGHT {visiblePreflight.decision.toUpperCase()}</strong>
            <span>Pin hạ cánh: {visiblePreflight.projectedLandingBatteryPercent.toFixed(1)}%</span>
            <span>Terrain clearance: {visiblePreflight.minimumTerrainClearanceMeters?.toFixed(1) ?? "--"} m</span>
            <span>Building clearance: {visiblePreflight.minimumObstacleClearanceMeters?.toFixed(1) ?? "N/A"} m</span>
            {visiblePreflight.checks.filter(check => check.status !== "Passed").map(check => <span key={check.code}>{check.message}</span>)}
          </div>}
          <div className="mission-actions">
            <button className="save-mission" disabled={isReadOnly || !hasUnsavedChanges || !validation?.isValid} onClick={() => void save()}>{saving ? "Đang lưu..." : missionId ? "Lưu thay đổi tuyến" : "Lưu tuyến mới"}</button>
            <button className="secondary-action delete-mission" disabled={!can("missions.delete") || !missionId || busy || selectedMission?.status === "Active"} title={selectedMission?.status === "Active" ? "Gỡ tuyến khỏi UAV trước khi xóa" : undefined} onClick={() => void deleteRoute()}>{deleting ? "Đang xóa..." : "Xóa tuyến"}</button>
            <button className="start-mission" disabled={!can("missions.assign") || busy || !selectedMission || (selectedMission.status === "Draft" && (hasUnsavedChanges || !validation?.isValid))} onClick={() => void setAsActiveRoute()}>{settingActive ? "Đang cập nhật…" : selectedMission?.status === "Active" ? "Gỡ tuyến khỏi UAV" : selectedMission?.status === "Inactive" ? "Chuyển về bản nháp" : "Gắn tuyến cho UAV"}</button>
            <button className="save-mission" disabled={busy || !canStartMission} title={startHint} onClick={() => void beginMission()}>
              {starting === "PREFLIGHT" ? "Đang kiểm tra khả năng bay…" : starting === "START_MISSION" ? "Đang bắt đầu…" : "Bắt đầu nhiệm vụ"}
            </button>
          </div>
          <p className="execution-route-note" role="status">{startHint}</p>
        </aside>}
      </div>
    </section>
  );
}
