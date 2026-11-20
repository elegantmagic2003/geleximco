import { useEffect, useRef, useState } from "react";
import {
  CameraEventType,
  Cartesian2,
  Cartesian3,
  Color,
  ConstantPositionProperty,
  ConstantProperty,
  createGooglePhotorealistic3DTileset,
  GeoJsonDataSource,
  ColorMaterialProperty,
  HeightReference,
  ImageryLayer,
  Ion,
  KeyboardEventModifier,
  Math as CesiumMath,
  OpenStreetMapImageryProvider,
  Terrain,
  VerticalOrigin,
  Viewer,
} from "cesium";
import "cesium/Build/Cesium/Widgets/widgets.css";
import type {
  StoredBuildingCollection,
  DockSummary,
  MissionWaypointInput,
  TrafficAlert,
  VehicleSummary,
  VehicleTelemetry,
} from "./types";

interface CesiumMissionViewProps {
  vehicles: VehicleSummary[];
  docks: DockSummary[];
  alerts: TrafficAlert[];
  vehicleTelemetry: Record<string, VehicleTelemetry>;
  waypoints: MissionWaypointInput[];
  homeDock?: DockSummary;
  selectedVehicleId: string;
  visibleLayers: { vehicles: boolean; docks: boolean; alerts: boolean; buildings: boolean };
  buildingData: StoredBuildingCollection | null;
}

function vehicleDisplayPosition(telemetry: VehicleTelemetry) {
  return { height: telemetry.altitudeMeters, heightReference: HeightReference.NONE };
}

function severityColor(severity: TrafficAlert["severity"]) {
  if (severity === "Critical") return Color.fromCssColorString("#f06d71");
  if (severity === "High") return Color.fromCssColorString("#ff995b");
  if (severity === "Medium") return Color.fromCssColorString("#f3b85c");
  return Color.fromCssColorString("#f4dd78");
}

function removeEntitiesByPrefix(viewer: Viewer, prefix: string) {
  viewer.entities.values
    .filter((entity) => entity.id.startsWith(prefix))
    .map((entity) => entity.id)
    .forEach((id) => viewer.entities.removeById(id));
}

export default function CesiumMissionView({
  vehicles,
  docks,
  alerts,
  vehicleTelemetry,
  waypoints,
  homeDock,
  selectedVehicleId,
  visibleLayers,
  buildingData,
}: CesiumMissionViewProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const viewerRef = useRef<Viewer | null>(null);
  const hasPositionedCameraRef = useRef(false);
  const [sceneStatus, setSceneStatus] = useState("ĐANG TẢI GOOGLE PHOTOREALISTIC 3D");
  const [terrainRevision, setTerrainRevision] = useState(0);
  const sceneDataRef = useRef({ vehicles, docks, vehicleTelemetry, selectedVehicleId });
  sceneDataRef.current = { vehicles, docks, vehicleTelemetry, selectedVehicleId };
  const vehicleIdsKey = vehicles.map((vehicle) => vehicle.id).join("|");
  const vehicleTelemetryReadyKey = vehicles
    .map((vehicle) => `${vehicle.id}:${Boolean(vehicleTelemetry[vehicle.id])}`)
    .join("|");
  const dockGeometryKey = docks
    .map((dock) => `${dock.id}:${dock.latitude}:${dock.longitude}:${dock.ellipsoidHeightMeters}:${dock.online}`)
    .join("|");

  useEffect(() => {
    if (!containerRef.current || viewerRef.current) return;
    let disposed = false;
    const token = import.meta.env.VITE_CESIUM_ION_TOKEN?.trim();
    const googleMapsApiKey = import.meta.env.VITE_GOOGLE_MAPS_API_KEY?.trim();
    if (token) Ion.defaultAccessToken = token;

    const viewer = new Viewer(containerRef.current, {
      animation: false,
      baseLayer: new ImageryLayer(new OpenStreetMapImageryProvider({
        url: "https://tile.openstreetmap.org/",
      })),
      baseLayerPicker: false,
      fullscreenButton: false,
      geocoder: false,
      homeButton: false,
      infoBox: false,
      navigationHelpButton: false,
      sceneModePicker: false,
      selectionIndicator: false,
      timeline: false,
      terrain: Terrain.fromWorldTerrain(),
    });
    viewer.resolutionScale = 1;
    viewer.scene.globe.depthTestAgainstTerrain = true;
    viewer.scene.globe.enableLighting = true;
    const onTerrainProviderChanged = () => {
      if (!disposed) setTerrainRevision((revision) => revision + 1);
    };
    viewer.scene.globe.terrainProviderChanged.addEventListener(onTerrainProviderChanged);
    const managedTilesets: Array<{ maximumScreenSpaceError: number }> = [];
    const lowerDetailWhileMoving = () => {
      viewer.resolutionScale = 0.85;
      managedTilesets.forEach((tileset) => { tileset.maximumScreenSpaceError = 16; });
    };
    const restoreDetailAfterMoving = () => {
      viewer.resolutionScale = 1;
      managedTilesets.forEach((tileset) => { tileset.maximumScreenSpaceError = 16; });
    };
    viewer.camera.moveStart.addEventListener(lowerDetailWhileMoving);
    viewer.camera.moveEnd.addEventListener(restoreDetailAfterMoving);
    const cameraController = viewer.scene.screenSpaceCameraController;
    cameraController.enableRotate = true;
    cameraController.enableTranslate = true;
    cameraController.enableTilt = true;
    cameraController.enableLook = true;
    cameraController.enableZoom = true;
    cameraController.minimumZoomDistance = 3;
    cameraController.inertiaSpin = 0.7;
    cameraController.inertiaTranslate = 0.7;
    cameraController.inertiaZoom = 0.7;
    cameraController.rotateEventTypes = CameraEventType.LEFT_DRAG;
    cameraController.tiltEventTypes = [CameraEventType.RIGHT_DRAG, CameraEventType.MIDDLE_DRAG];
    cameraController.zoomEventTypes = [CameraEventType.WHEEL, CameraEventType.PINCH];
    cameraController.lookEventTypes = [{
      eventType: CameraEventType.LEFT_DRAG,
      modifier: KeyboardEventModifier.SHIFT,
    }];
    viewerRef.current = viewer;

    const loadRealWorldScene = async () => {
      let googleLoaded = false;
      let googleErrorMessage: string | undefined;
      try {
        const tileset = await createGooglePhotorealistic3DTileset(
          {
            key: googleMapsApiKey || undefined,
            onlyUsingWithGoogleGeocoder: true,
          },
          {
            dynamicScreenSpaceError: true,
            maximumScreenSpaceError: 16,
            showCreditsOnScreen: true,
          },
        );
        if (disposed || viewer.isDestroyed()) {
          tileset.destroy();
          return;
        }

        viewer.scene.primitives.add(tileset);
        managedTilesets.push(tileset);
        // Photorealistic tiles already contain both terrain and surface imagery.
        viewer.scene.globe.show = false;
        if (viewer.scene.skyAtmosphere) viewer.scene.skyAtmosphere.show = true;
        googleLoaded = true;
      } catch (photorealisticError) {
        console.warn("Google Photorealistic 3D Tiles could not be loaded; using terrain and stored building footprints.", photorealisticError);
        googleErrorMessage = photorealisticError instanceof Error
          ? photorealisticError.message
          : "UNKNOWN ERROR";
      }

      if (!disposed) setSceneStatus(googleLoaded
        ? "GOOGLE IMAGERY + POSTGIS BUILDINGS"
        : `CESIUM TERRAIN + POSTGIS BUILDINGS | GOOGLE: ${googleErrorMessage ?? "UNAVAILABLE"}`);
    };
    // React Strict Mode mounts, cleans up and mounts effects again in
    // development. Deferring the request lets the probe mount cancel before
    // Cesium starts fetching the same cached ion Resource twice.
    const loadTimer = window.setTimeout(() => void loadRealWorldScene(), 0);
    let lastRenderedTelemetry = sceneDataRef.current.vehicleTelemetry;
    const telemetryRenderTimer = window.setInterval(() => {
      const sceneData = sceneDataRef.current;
      if (sceneData.vehicleTelemetry === lastRenderedTelemetry || viewer.isDestroyed()) return;
      lastRenderedTelemetry = sceneData.vehicleTelemetry;

      sceneData.vehicles.forEach((vehicle) => {
        const telemetry = sceneData.vehicleTelemetry[vehicle.id];
        const entity = viewer.entities.getById(`vehicle-${vehicle.id}`);
        if (!telemetry || !entity) return;
        const position = vehicleDisplayPosition(telemetry);

        entity.position = new ConstantPositionProperty(Cartesian3.fromDegrees(
          telemetry.longitude,
          telemetry.latitude,
          position.height,
        ));
        if (entity.label) {
          entity.label.text = new ConstantProperty(
            `${vehicle.id} · ${telemetry.altitudeMeters.toFixed(0)} m ${telemetry.altitudeReference.toUpperCase()}`,
          );
          entity.label.heightReference = new ConstantProperty(position.heightReference);
        }
        if (entity.point) {
          entity.point.heightReference = new ConstantProperty(position.heightReference);
        }
      });
    }, 200);

    return () => {
      disposed = true;
      window.clearTimeout(loadTimer);
      window.clearInterval(telemetryRenderTimer);
      viewer.scene.globe.terrainProviderChanged.removeEventListener(onTerrainProviderChanged);
      viewer.destroy();
      viewerRef.current = null;
      hasPositionedCameraRef.current = false;
    };
  }, []);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer) return;
    removeEntitiesByPrefix(viewer, "dock-");
    if (!visibleLayers.docks) return;

    docks.forEach((dock) => {
      viewer.entities.add({
        id: `dock-${dock.id}`,
        name: dock.id,
        position: Cartesian3.fromDegrees(dock.longitude, dock.latitude, dock.ellipsoidHeightMeters),
        point: {
          color: dock.online ? Color.fromCssColorString("#42d9cb") : Color.fromCssColorString("#6d7f86"),
          heightReference: HeightReference.NONE,
          outlineColor: Color.fromCssColorString("#071118"),
          outlineWidth: 2,
          pixelSize: dock.id === homeDock?.id ? 14 : 10,
        },
        label: {
          backgroundColor: Color.fromCssColorString("#071118").withAlpha(0.78),
          fillColor: Color.WHITE,
          font: "12px sans-serif",
          heightReference: HeightReference.NONE,
          pixelOffset: new Cartesian2(0, -20),
          showBackground: true,
          text: dock.id === homeDock?.id ? `${dock.id} · HOME` : dock.id,
          verticalOrigin: VerticalOrigin.BOTTOM,
        },
      });
    });
  }, [dockGeometryKey, homeDock?.id, visibleLayers.docks]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer) return;
    removeEntitiesByPrefix(viewer, "vehicle-");
    if (!visibleLayers.vehicles) return;

    vehicles.forEach((vehicle) => {
      const telemetry = vehicleTelemetry[vehicle.id];
      if (!telemetry) return;
      const position = vehicleDisplayPosition(telemetry);
      viewer.entities.add({
        id: `vehicle-${vehicle.id}`,
        name: vehicle.id,
        position: Cartesian3.fromDegrees(telemetry.longitude, telemetry.latitude, position.height),
        point: {
          color: vehicle.id === selectedVehicleId
            ? Color.fromCssColorString("#ffffff")
            : Color.fromCssColorString("#69a9ff"),
          heightReference: position.heightReference,
          outlineColor: Color.fromCssColorString("#071118"),
          outlineWidth: 2,
          pixelSize: vehicle.id === selectedVehicleId ? 14 : 10,
        },
        label: {
          backgroundColor: Color.fromCssColorString("#071118").withAlpha(0.8),
          fillColor: Color.WHITE,
          font: "12px sans-serif",
          heightReference: position.heightReference,
          pixelOffset: new Cartesian2(0, -22),
          showBackground: true,
          text: `${vehicle.id} · ${telemetry.altitudeMeters.toFixed(0)} m ${telemetry.altitudeReference.toUpperCase()}`,
          verticalOrigin: VerticalOrigin.BOTTOM,
        },
      });
    });
  }, [dockGeometryKey, selectedVehicleId, vehicleIdsKey, vehicleTelemetryReadyKey, visibleLayers.vehicles]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer) return;
    removeEntitiesByPrefix(viewer, "alert-");
    if (!visibleLayers.alerts) return;

    alerts.forEach((alert) => {
      viewer.entities.add({
        id: `alert-${alert.id}`,
        name: alert.title,
        position: Cartesian3.fromDegrees(alert.longitude, alert.latitude),
        point: {
          color: severityColor(alert.severity),
          heightReference: HeightReference.CLAMP_TO_GROUND,
          outlineColor: Color.fromCssColorString("#071118"),
          outlineWidth: 2,
          pixelSize: 11,
        },
        label: {
          backgroundColor: Color.fromCssColorString("#071118").withAlpha(0.8),
          fillColor: severityColor(alert.severity),
          font: "11px sans-serif",
          heightReference: HeightReference.CLAMP_TO_GROUND,
          pixelOffset: new Cartesian2(0, -20),
          showBackground: true,
          text: `${alert.code} · ${alert.severity}`,
          verticalOrigin: VerticalOrigin.BOTTOM,
        },
      });
    });
  }, [alerts, visibleLayers.alerts]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer || !buildingData || !visibleLayers.buildings) return;
    let disposed = false;
    let layer: GeoJsonDataSource | undefined;
    void GeoJsonDataSource.load(buildingData).then(async (data) => {
      if (disposed || viewer.isDestroyed()) return;
      data.entities.values.forEach((entity) => {
        const properties = entity.properties?.getValue(viewer.clock.currentTime);
        if (!entity.polygon || !properties) return;
        entity.polygon.height = new ConstantProperty(properties.ground);
        entity.polygon.extrudedHeight = new ConstantProperty(properties.roof);
        entity.polygon.heightReference = new ConstantProperty(HeightReference.NONE);
        entity.polygon.extrudedHeightReference = new ConstantProperty(HeightReference.NONE);
        entity.polygon.material = new ColorMaterialProperty(Color.fromCssColorString(properties.estimated ? "#b4aa91" : "#c4c8c4"));
      });
      layer = data;
      await viewer.dataSources.add(data);
      if (disposed && !viewer.isDestroyed()) viewer.dataSources.remove(data, true);
    }).catch((error) => { if (!disposed) console.error("Stored building layer could not be loaded", error); });
    return () => { disposed = true; if (layer && !viewer.isDestroyed()) viewer.dataSources.remove(layer, true); };
  }, [buildingData, visibleLayers.buildings]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer || viewer.isDestroyed()) return;
    removeEntitiesByPrefix(viewer, "emergency-landing-");
    const telemetry = vehicleTelemetry[selectedVehicleId];
    const target = telemetry?.landingTarget;
    if (!target) return;
    viewer.entities.add({ id: "emergency-landing-target", name: "Điểm đáp khẩn cấp",
      position: Cartesian3.fromDegrees(target.longitude, target.latitude, target.altitudeMeters),
      point: { pixelSize: 14, color: Color.ORANGE, outlineColor: Color.WHITE, outlineWidth: 2, disableDepthTestDistance: Number.POSITIVE_INFINITY },
      label: { text: "L · Điểm đáp khẩn cấp", font: "13px sans-serif", pixelOffset: new Cartesian2(0, -22), disableDepthTestDistance: Number.POSITIVE_INFINITY },
    });
    if (telemetry.inAir) viewer.entities.add({ id: "emergency-landing-approach", polyline: {
      positions: Cartesian3.fromDegreesArrayHeights([telemetry.longitude, telemetry.latitude, telemetry.altitudeMeters,
        target.longitude, target.latitude, telemetry.altitudeMeters, target.longitude, target.latitude, target.altitudeMeters]),
      width: 3, material: Color.ORANGE,
    } });
  }, [selectedVehicleId, vehicleTelemetry, terrainRevision]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer) return;
    let cancelled = false;
    viewer.entities.removeById("mission-route-3d");
    removeEntitiesByPrefix(viewer, "waypoint-");
    if (!homeDock || waypoints.length === 0) return;

    const addMissionGeometry = () => {
      const homeEllipsoidHeight = homeDock.ellipsoidHeightMeters;
      if (cancelled || viewer.isDestroyed()) return;
      const waypointHeights = waypoints.map(waypoint => waypoint.altitudeMeters);
      const homePosition = Cartesian3.fromDegrees(homeDock.longitude, homeDock.latitude, homeEllipsoidHeight);
      viewer.entities.add({
        id: "mission-route-3d",
        polyline: {
          material: Color.fromCssColorString("#42d9cb"),
          positions: [
            homePosition,
            ...waypoints.map((waypoint, index) => Cartesian3.fromDegrees(
              waypoint.longitude,
              waypoint.latitude,
              waypointHeights[index],
            )),
            homePosition,
          ],
          width: 4,
        },
      });

      waypoints.forEach((waypoint, index) => {
        viewer.entities.add({
          id: `waypoint-${index + 1}`,
          position: Cartesian3.fromDegrees(waypoint.longitude, waypoint.latitude, waypointHeights[index]),
          point: {
            color: Color.fromCssColorString("#f3b85c"),
            heightReference: HeightReference.NONE,
            outlineColor: Color.fromCssColorString("#071118"),
            outlineWidth: 2,
            pixelSize: 12,
          },
          label: {
            fillColor: Color.WHITE,
            font: "12px sans-serif",
            heightReference: HeightReference.NONE,
            pixelOffset: new Cartesian2(0, -18),
            text: `WP ${index + 1} · ${waypoint.altitudeMeters} m ELLIPSOID`,
            verticalOrigin: VerticalOrigin.BOTTOM,
          },
        });
      });
    };
    void addMissionGeometry();
    return () => { cancelled = true; };
  }, [dockGeometryKey, homeDock?.id, terrainRevision, waypoints]);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer || hasPositionedCameraRef.current) return;
    const selectedTelemetry = vehicleTelemetry[selectedVehicleId];
    const longitude = selectedTelemetry?.longitude ?? homeDock?.longitude ?? docks[0]?.longitude ?? 105.8614;
    const latitude = selectedTelemetry?.latitude ?? homeDock?.latitude ?? docks[0]?.latitude ?? 20.9912;
    viewer.camera.flyTo({
      destination: Cartesian3.fromDegrees(longitude, latitude, 1_500),
      orientation: {
        heading: 0,
        pitch: CesiumMath.toRadians(-45),
        roll: 0,
      },
      duration: 0,
    });
    hasPositionedCameraRef.current = true;
  }, [homeDock?.id, selectedVehicleId, vehicleIdsKey]);

  return (
    <div className="cesium-mission-view">
      <div ref={containerRef} className="cesium-map" />
      <div className="cesium-navigation-hint">KÉO TRÁI: DI CHUYỂN · KÉO PHẢI/GIỮA: XOAY &amp; NGHIÊNG · SHIFT + KÉO: NHÌN · LĂN: ZOOM</div>
      <div className="cesium-terrain-note">
        {sceneStatus}
      </div>
    </div>
  );
}
