import type {
  DeviceAvailability,
  DeviceHealth,
  DockTelemetry,
  VehicleTelemetry,
} from "../types";

export function getVehicleHealth(online: boolean, telemetry: VehicleTelemetry): DeviceHealth {
  if (!online || telemetry.flightState === "Fault") return "Critical";
  if (telemetry.batteryPercent < 30 || telemetry.linkQualityPercent < 60 || telemetry.rtkStatus === "NONE") {
    return "Warning";
  }
  return "Healthy";
}

export function getVehicleAvailability(
  online: boolean,
  telemetry: VehicleTelemetry,
): DeviceAvailability {
  if (!online || telemetry.flightState === "Fault") return "Disabled";
  return ["Docked", "Charging", "Standby"].includes(telemetry.flightState)
    ? "Available"
    : "Busy";
}

export function getDockHealth(online: boolean, telemetry: DockTelemetry): DeviceHealth {
  if (!online || telemetry.state === "Fault") return "Critical";
  if (telemetry.internalTemperatureCelsius > 35 || telemetry.raining) return "Warning";
  return "Healthy";
}

export function formatTime(value?: string) {
  if (!value) return "--";
  return new Intl.DateTimeFormat("vi-VN", {
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  }).format(new Date(value));
}

export function formatNumber(value: number | null | undefined, digits = 1) {
  return typeof value === "number" && Number.isFinite(value) ? value.toFixed(digits) : "--";
}
