import { useOperations } from "../app/OperationsContext";
import LiveMonitor from "../LiveMonitor";

export default function MonitorPage() {
  const { vehicles, vehicleTelemetry } = useOperations();
  return <LiveMonitor vehicles={vehicles} vehicleTelemetry={vehicleTelemetry} />;
}
