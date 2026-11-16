import type { DeviceHealth } from "../types";

export function StatusDot({ online, health }: { online: boolean; health: DeviceHealth }) {
  return <span className={`status-dot ${online ? health.toLowerCase() : "offline"}`} aria-hidden="true" />;
}

export function MetricCard({ label, value, unit, detail }: {
  label: string;
  value: string | number;
  unit?: string;
  detail?: string;
}) {
  return (
    <div className="metric-card">
      <span>{label}</span>
      <strong>{value}{unit && <small>{unit}</small>}</strong>
      {detail && <em>{detail}</em>}
    </div>
  );
}

export function DefinitionList({ rows }: { rows: Array<[string, string | number]> }) {
  return (
    <dl className="definition-list">
      {rows.map(([label, value]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}
