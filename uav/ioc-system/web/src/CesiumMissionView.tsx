import { useEffect, useRef } from "react";
import {
  Cartesian2,
  Cartesian3,
  Color,
  HeightReference,
  ImageryLayer,
  Ion,
  Math as CesiumMath,
  OpenStreetMapImageryProvider,
  Terrain,
  VerticalOrigin,
  Viewer,
} from "cesium";
import "cesium/Build/Cesium/Widgets/widgets.css";
import type {
  AltitudeReference,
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
  visibleLayers: { vehicles: boolean; docks: boolean; alerts: boolean };
}

function heightReference(reference: AltitudeReference) {
  if (reference === "RelativeToTerrain") return HeightReference.RELATIVE_TO_TERRAIN;
  return HeightReference.NONE;
}

function displayHeight(
  altitudeMeters: number,
  reference: AltitudeReference,
  homeEllipsoidHeightMeters: number,
) {
  if (reference === "RelativeToHome" || reference === "RelativeToTerrain") {
    return homeEllipsoidHeightMeters + altitudeMeters;
  }
  return altitudeMeters;
}

function entityHeight(
  altitudeMeters: number,
  reference: AltitudeReference,
  homeEllipsoidHeightMeters: number,
) {
  return reference === "RelativeToTerrain"
    ? altitudeMeters
    : displayHeight(altitudeMeters, reference, homeEllipsoidHeightMeters);
}

function severityColor(severity: TrafficAlert["severity"]) {
  if (severity === "Critical") return Color.fromCssColorString("#f06d71");
  if (severity === "High") return Color.fromCssColorString("#ff995b");
  if (severity === "Medium") return Color.fromCssColorString("#f3b85c");
  return Color.fromCssColorString("#f4dd78");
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
}: CesiumMissionViewProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const viewerRef = useRef<Viewer | null>(null);
  const hasPositionedCameraRef = useRef(false);

  useEffect(() => {
    if (!containerRef.current || viewerRef.current) return;
    const token = import.meta.env.VITE_CESIUM_ION_TOKEN?.trim();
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
      terrain: token ? Terrain.fromWorldTerrain() : undefined,
    });
    viewer.scene.globe.depthTestAgainstTerrain = true;
    viewer.scene.globe.enableLighting = true;
    viewerRef.current = viewer;

    return () => {
      viewer.destroy();
      viewerRef.current = null;
      hasPositionedCameraRef.current = false;
    };
  }, []);

  useEffect(() => {
    const viewer = viewerRef.current;
    if (!viewer) return;
    viewer.entities.removeAll();

    const homeEllipsoidHeight = homeDock?.ellipsoidHeightMeters ?? 0;
    if (visibleLayers.docks) {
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
    }

    if (visibleLayers.vehicles) {
      vehicles.forEach((vehicle) => {
        const telemetry = vehicleTelemetry[vehicle.id];
        if (!telemetry) return;
        viewer.entities.add({
          id: `vehicle-${vehicle.id}`,
          name: vehicle.id,
          position: Cartesian3.fromDegrees(
            telemetry.longitude,
            telemetry.latitude,
            telemetry.altitudeReference === "Wgs84Ellipsoid" && telemetry.ellipsoidHeightMeters !== undefined
              ? telemetry.ellipsoidHeightMeters
              : entityHeight(
              telemetry.altitudeMeters,
              telemetry.altitudeReference,
              homeEllipsoidHeight,
              ),
          ),
          point: {
            color: vehicle.id === selectedVehicleId
              ? Color.fromCssColorString("#ffffff")
              : Color.fromCssColorString("#69a9ff"),
            heightReference: heightReference(telemetry.altitudeReference),
            outlineColor: Color.fromCssColorString("#071118"),
            outlineWidth: 2,
            pixelSize: vehicle.id === selectedVehicleId ? 14 : 10,
          },
          label: {
            backgroundColor: Color.fromCssColorString("#071118").withAlpha(0.8),
            fillColor: Color.WHITE,
            font: "12px sans-serif",
            heightReference: heightReference(telemetry.altitudeReference),
            pixelOffset: new Cartesian2(0, -22),
            showBackground: true,
            text: `${vehicle.id} · ${telemetry.altitudeMeters.toFixed(0)} m ${telemetry.altitudeReference.toUpperCase()}`,
            verticalOrigin: VerticalOrigin.BOTTOM,
          },
        });
      });
    }

    if (visibleLayers.alerts) {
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
    }

    if (homeDock && waypoints.length > 0) {
      const routePositions = [
        Cartesian3.fromDegrees(homeDock.longitude, homeDock.latitude, homeDock.ellipsoidHeightMeters),
        ...waypoints.map((waypoint) => Cartesian3.fromDegrees(
          waypoint.longitude,
          waypoint.latitude,
          displayHeight(waypoint.altitudeMeters, waypoint.altitudeReference, homeEllipsoidHeight),
        )),
        Cartesian3.fromDegrees(homeDock.longitude, homeDock.latitude, homeDock.ellipsoidHeightMeters),
      ];
      viewer.entities.add({
        id: "mission-route-3d",
        polyline: {
          material: Color.fromCssColorString("#42d9cb"),
          positions: routePositions,
          width: 4,
        },
      });

      waypoints.forEach((waypoint, index) => {
        viewer.entities.add({
          id: `waypoint-${index + 1}`,
          position: Cartesian3.fromDegrees(
            waypoint.longitude,
            waypoint.latitude,
            entityHeight(waypoint.altitudeMeters, waypoint.altitudeReference, homeEllipsoidHeight),
          ),
          point: {
            color: Color.fromCssColorString("#f3b85c"),
            heightReference: heightReference(waypoint.altitudeReference),
            outlineColor: Color.fromCssColorString("#071118"),
            outlineWidth: 2,
            pixelSize: 12,
          },
          label: {
            fillColor: Color.WHITE,
            font: "12px sans-serif",
            heightReference: heightReference(waypoint.altitudeReference),
            pixelOffset: new Cartesian2(0, -18),
            text: `WP ${index + 1} · ${waypoint.altitudeMeters} m ${waypoint.altitudeReference.toUpperCase()}`,
            verticalOrigin: VerticalOrigin.BOTTOM,
          },
        });
      });
    }

    if (!hasPositionedCameraRef.current) {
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
    }
  }, [alerts, docks, homeDock, selectedVehicleId, vehicleTelemetry, vehicles, visibleLayers, waypoints]);

  return (
    <div className="cesium-mission-view">
      <div ref={containerRef} className="cesium-map" />
      <div className="cesium-terrain-note">
        {import.meta.env.VITE_CESIUM_ION_TOKEN
          ? "CESIUM WORLD TERRAIN"
          : "3D ELLIPSOID · Set VITE_CESIUM_ION_TOKEN for terrain"}
      </div>
    </div>
  );
}
