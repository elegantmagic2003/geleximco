import { useOperations } from "../app/OperationsContext";
import MissionPlanner from "../MissionPlanner";

export default function MissionsPage() {
  const { vehicles, docks, vehicleTelemetry } = useOperations();
  return <MissionPlanner vehicles={vehicles} docks={docks} vehicleTelemetry={vehicleTelemetry} />;
}
