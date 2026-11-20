import { useEffect, useState } from "react";
import { readJson } from "../api";
import { apiFetch } from "../lib/apiFetch";

interface AuditEvent { id: number; actorName: string | null; method: string; path: string; statusCode: number; timestamp: string; traceId: string }

export default function AuditPage() {
  const [audit, setAudit] = useState<AuditEvent[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const load = async () => {
    setPending(true); setError(null);
    try { setAudit(await readJson<AuditEvent[]>(await apiFetch("/api/admin/audit"))); }
    catch (reason) { setError(reason instanceof Error ? reason.message : "Không tải được nhật ký."); }
    finally { setPending(false); }
  };
  useEffect(() => { void load(); }, []);
  return <section className="accounts-page"><div className="admin-page-heading"><h2>Nhật ký thao tác</h2>
    <button className="account-signout" disabled={pending} onClick={() => void load()}>{pending ? "Đang tải…" : "Làm mới nhật ký"}</button></div>
    {error && <p className="auth-error" role="alert">{error}</p>}
    <div className="panel account-panel"><table><thead><tr><th>Thời gian</th><th>Người thao tác</th><th>Thao tác</th><th>Kết quả</th></tr></thead><tbody>
      {audit.map(event => <tr key={event.id}><td>{new Date(event.timestamp).toLocaleString("vi-VN")}</td><td>{event.actorName ?? "Chưa đăng nhập"}</td><td title={event.traceId}>{event.method} {event.path}</td><td>{event.statusCode || "Chờ xác nhận"}</td></tr>)}
      {!pending && !error && audit.length === 0 && <tr><td colSpan={4}>Chưa có nhật ký thao tác.</td></tr>}
    </tbody></table></div>
  </section>;
}
