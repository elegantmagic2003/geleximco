import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from "react";
import * as signalR from "@microsoft/signalr";
import { useAuth } from "./AuthContext";
import {
  getCommands,
  getDocks,
  getDockTelemetry,
  getTelemetry,
  getVehicles,
} from "../api";
import { getDockHealth, getVehicleAvailability, getVehicleHealth } from "../lib/telemetry";
import type {
  DockSummary,
  DockTelemetry,
  VehicleCommand,
  VehicleSummary,
  VehicleTelemetry,
} from "../types";

type OperationsContextValue = {
  vehicles: VehicleSummary[];
  docks: DockSummary[];
  vehicleTelemetry: Record<string, VehicleTelemetry>;
  dockTelemetry: Record<string, DockTelemetry>;
  commands: VehicleCommand[];
  connectionState: string;
  error: string | null;
  setError: (message: string | null) => void;
  upsertCommand: (command: VehicleCommand) => void;
  refreshInventory: () => Promise<void>;
};

const OperationsContext = createContext<OperationsContextValue | null>(null);

export function OperationsProvider({ children }: { children: ReactNode }) {
  const { can } = useAuth();
  const [vehicles, setVehicles] = useState<VehicleSummary[]>([]);
  const [docks, setDocks] = useState<DockSummary[]>([]);
  const [vehicleTelemetry, setVehicleTelemetry] = useState<Record<string, VehicleTelemetry>>({});
  const [dockTelemetry, setDockTelemetry] = useState<Record<string, DockTelemetry>>({});
  const [commands, setCommands] = useState<VehicleCommand[]>([]);
  const [connectionState, setConnectionState] = useState("Đang kết nối");
  const [error, setError] = useState<string | null>(null);

  const upsertCommand = useCallback((command: VehicleCommand) => {
    setCommands((current) => {
      const remaining = current.filter((item) => item.id !== command.id);
      return [command, ...remaining].slice(0, 50);
    });
  }, []);

  const refreshInventory = useCallback(async () => {
    if (!can("devices.read")) return;
    const [nextVehicles, nextDocks, nextCommands] = await Promise.all([
      getVehicles(),
      getDocks(),
      can("commands.read") ? getCommands() : Promise.resolve([]),
    ]);
    const [vehicleSnapshots, dockSnapshots] = await Promise.all([
      Promise.all(nextVehicles.map((vehicle) => getTelemetry(vehicle.id))),
      Promise.all(nextDocks.map((dock) => getDockTelemetry(dock.id))),
    ]);

    setVehicles(nextVehicles);
    setDocks(nextDocks);
    setCommands(nextCommands);
    setVehicleTelemetry(Object.fromEntries(vehicleSnapshots.map((item) => [item.vehicleId, item])));
    setDockTelemetry(Object.fromEntries(dockSnapshots.map((item) => [item.dockId, item])));
  }, [can]);

  useEffect(() => {
    if (!can("devices.read")) return;
    let cancelled = false;

    void refreshInventory().catch((reason: unknown) => {
      if (!cancelled) {
        setError(reason instanceof Error ? reason.message : "Không thể tải danh sách thiết bị");
      }
    });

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
      void refreshInventory().catch((reason: unknown) => {
        if (!cancelled) setError(reason instanceof Error ? reason.message : "Không thể đồng bộ thiết bị");
      });
    });
    connection.onclose(() => {
      if (!cancelled) setConnectionState("Mất kết nối");
    });

    void connection.start()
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
  }, [can, refreshInventory, upsertCommand]);

  const value = useMemo<OperationsContextValue>(() => ({
    vehicles,
    docks,
    vehicleTelemetry,
    dockTelemetry,
    commands,
    connectionState,
    error,
    setError,
    upsertCommand,
    refreshInventory,
  }), [
    vehicles,
    docks,
    vehicleTelemetry,
    dockTelemetry,
    commands,
    connectionState,
    error,
    upsertCommand,
    refreshInventory,
  ]);

  return <OperationsContext.Provider value={value}>{children}</OperationsContext.Provider>;
}

export function useOperations() {
  const context = useContext(OperationsContext);
  if (!context) throw new Error("useOperations must be used inside OperationsProvider.");
  return context;
}
