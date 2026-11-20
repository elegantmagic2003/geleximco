import { useEffect, useState } from "react";
import { readJson } from "../api";
import { useAuth, type Account } from "../app/AuthContext";
import { apiFetch, resetCsrf } from "../lib/apiFetch";

interface AuditEvent { id: number; actorName: string | null; method: string; path: string; statusCode: number; timestamp: string; traceId: string }
const empty = { userName: "", displayName: "", password: "", enabled: true, groups: ["Admin"] as string[] };

export default function AccountsPage() {
  const { account } = useAuth();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [groups, setGroups] = useState<string[]>([]);
  const [audit, setAudit] = useState<AuditEvent[]>([]);
  const [editing, setEditing] = useState<string | null>(null);
  const [draft, setDraft] = useState(empty);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [passwords, setPasswords] = useState({ currentPassword: "", newPassword: "" });
  const load = async () => {
    const [users, roles, events] = await Promise.all([
      apiFetch("/api/admin/accounts").then(readJson<Account[]>),
      apiFetch("/api/admin/groups").then(readJson<string[]>),
      apiFetch("/api/admin/audit").then(readJson<AuditEvent[]>),
    ]);
    setAccounts(users); setGroups(roles); setAudit(events);
  };
  useEffect(() => { void load().catch(reason => setError(String(reason))); }, []);
  const submit = async () => {
    setPending(true); setError(null); setMessage(null);
    try {
      await readJson(await apiFetch(editing ? `/api/admin/accounts/${editing}` : "/api/admin/accounts", {
        method: editing ? "PUT" : "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(editing ? { displayName: draft.displayName, enabled: draft.enabled, groups: draft.groups } : draft),
      }));
      setMessage(editing ? "Đã cập nhật tài khoản. Các phiên đăng nhập cũ của tài khoản này đã được thu hồi." : "Đã tạo tài khoản.");
      setEditing(null); setDraft(empty); await load();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "Không lưu được tài khoản."); }
    finally { setPending(false); setDraft(d => ({ ...d, password: "" })); }
  };
  return <section className="accounts-page">
    <h2>Tài khoản & quyền truy cập</h2>
    {error && <p className="auth-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <div className="account-columns">
      <div className="panel account-panel"><h3>Danh sách tài khoản</h3>
        <table><thead><tr><th>Tài khoản</th><th>Nhóm quyền</th><th>Trạng thái</th><th /></tr></thead><tbody>
          {accounts.map(user => <tr key={user.id}><td>{user.displayName}<small>{user.userName}{user.id === account?.id ? " · Bạn" : ""}</small></td>
            <td>{user.groups.join(", ") || "Chưa có nhóm"}</td><td>{user.enabled ? "Hoạt động" : "Đã khóa"}</td>
            <td><button disabled={pending} onClick={() => { setEditing(user.id); setDraft({ ...user, password: "" }); setError(null); setMessage(null); }}>Chỉnh sửa</button></td></tr>)}
        </tbody></table>
      </div>
      <form className="panel account-panel auth-card" onSubmit={e => { e.preventDefault(); void submit(); }}>
        <h3>{editing ? "Chỉnh sửa tài khoản" : "Tạo tài khoản"}</h3>
        <label>Tên đăng nhập<input autoComplete="off" maxLength={64} required disabled={!!editing} value={draft.userName} onChange={e => setDraft(d => ({ ...d, userName: e.target.value }))} /></label>
        <label>Tên hiển thị<input maxLength={120} required value={draft.displayName} onChange={e => setDraft(d => ({ ...d, displayName: e.target.value }))} /></label>
        {!editing && <label>Mật khẩu ban đầu<input type="password" autoComplete="new-password" required minLength={12} maxLength={128} value={draft.password} onChange={e => setDraft(d => ({ ...d, password: e.target.value }))} /></label>}
        <fieldset><legend>Nhóm quyền</legend>{groups.map(group => <label className="account-checkbox" key={group}><input type="checkbox" checked={draft.groups.includes(group)} onChange={e => setDraft(d => ({ ...d, groups: e.target.checked ? [...d.groups, group] : d.groups.filter(g => g !== group) }))} />{group}</label>)}</fieldset>
        {editing && <label className="account-checkbox"><input type="checkbox" checked={draft.enabled} onChange={e => setDraft(d => ({ ...d, enabled: e.target.checked }))} />Tài khoản hoạt động</label>}
        <button className="save-mission" disabled={pending}>{pending ? "Đang lưu…" : editing ? "Lưu tài khoản" : "Tạo tài khoản"}</button>
        {editing && <button type="button" onClick={() => { setEditing(null); setDraft(empty); }}>Hủy chỉnh sửa</button>}
      </form>
    </div>
    <form className="panel account-panel auth-card" onSubmit={e => {
      e.preventDefault(); setPending(true); setError(null); setMessage(null);
      void apiFetch("/api/auth/password", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(passwords) })
        .then(async response => { if (!response.ok) await readJson(response); resetCsrf(); setMessage("Đã đổi mật khẩu và thu hồi các phiên đăng nhập cũ."); setPasswords({ currentPassword: "", newPassword: "" }); })
        .catch(reason => setError(String(reason))).finally(() => setPending(false));
    }}><h3>Đổi mật khẩu của bạn</h3>
      <label>Mật khẩu hiện tại<input type="password" autoComplete="current-password" maxLength={128} required value={passwords.currentPassword} onChange={e => setPasswords(p => ({ ...p, currentPassword: e.target.value }))} /></label>
      <label>Mật khẩu mới<input type="password" autoComplete="new-password" required minLength={12} maxLength={128} value={passwords.newPassword} onChange={e => setPasswords(p => ({ ...p, newPassword: e.target.value }))} /></label>
      <button disabled={pending}>Đổi mật khẩu</button>
    </form>
    <div className="panel account-panel"><h3>Nhật ký thao tác gần đây</h3><table><thead><tr><th>Thời gian</th><th>Người thao tác</th><th>Thao tác</th><th>Kết quả</th></tr></thead><tbody>
      {audit.map(event => <tr key={event.id}><td>{new Date(event.timestamp).toLocaleString("vi-VN")}</td><td>{event.actorName ?? "Chưa đăng nhập"}</td><td title={event.traceId}>{event.method} {event.path}</td><td>{event.statusCode || "Chờ xác nhận"}</td></tr>)}
    </tbody></table></div>
  </section>;
}
