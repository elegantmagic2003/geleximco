import { useOperations } from "../app/OperationsContext";
import MissionExecutionManager from "../MissionExecutionManager";

export default function ExecutionsPage() {
  const { vehicles } = useOperations();
  return <MissionExecutionManager vehicles={vehicles} />;
}
