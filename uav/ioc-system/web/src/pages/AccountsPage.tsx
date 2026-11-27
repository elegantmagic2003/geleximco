import { useEffect, useState } from "react";
import { readJson } from "../api";
import { useAuth, type Account } from "../app/AuthContext";
import { apiFetch } from "../lib/apiFetch";

const empty = { userName: "", displayName: "", password: "", enabled: true, groups: [] as string[] };

export default function AccountsPage() {
  const { account } = useAuth();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [groups, setGroups] = useState<string[]>([]);
  const [editing, setEditing] = useState<string | null>(null);
  const [draft, setDraft] = useState(empty);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const canEdit = (user: Account) => user.groups.every(group => groups.includes(group) || group === "Admin" && account?.groups.includes("Admin"));
  const load = async () => {
    const [users, roles] = await Promise.all([
      apiFetch("/api/admin/accounts").then(readJson<Account[]>),
      apiFetch("/api/admin/groups").then(readJson<string[]>),
    ]);
    setAccounts(users); setGroups(roles);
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
    <h2>Tài khoản</h2>
    {error && <p className="auth-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <div className="account-columns">
      <div className="panel account-panel"><h3>Danh sách tài khoản</h3>
        <table><thead><tr><th>Tài khoản</th><th>Nhóm quyền</th><th>Trạng thái</th><th /></tr></thead><tbody>
          {accounts.map(user => <tr key={user.id}><td>{user.displayName}<small>{user.userName}{user.id === account?.id ? " · Bạn" : ""}</small></td>
            <td>{user.groups.join(", ") || "Chưa có nhóm"}</td><td>{user.enabled ? "Hoạt động" : "Đã khóa"}</td>
            <td><button disabled={pending || !canEdit(user)} title={canEdit(user) ? undefined : "Tài khoản ngoài phạm vi phân quyền của bạn"} onClick={() => { setEditing(user.id); setDraft({ ...user, password: "" }); setError(null); setMessage(null); }}>Chỉnh sửa</button></td></tr>)}
        </tbody></table>
      </div>
      <form className="panel account-panel auth-card" onSubmit={e => { e.preventDefault(); void submit(); }}>
        <h3>{editing ? "Chỉnh sửa tài khoản" : "Tạo tài khoản"}</h3>
        <label>Tên đăng nhập<input autoComplete="off" maxLength={64} required disabled={!!editing} value={draft.userName} onChange={e => setDraft(d => ({ ...d, userName: e.target.value }))} /></label>
        <label>Tên hiển thị<input maxLength={120} required value={draft.displayName} onChange={e => setDraft(d => ({ ...d, displayName: e.target.value }))} /></label>
        {!editing && <label>Mật khẩu ban đầu<input type="password" autoComplete="new-password" required minLength={12} maxLength={128} value={draft.password} onChange={e => setDraft(d => ({ ...d, password: e.target.value }))} /></label>}
        <fieldset><legend>Nhóm quyền</legend>{groups.map(group => <label className="account-checkbox" key={group}><input type="checkbox" checked={draft.groups.includes(group)} onChange={e => setDraft(d => ({ ...d, groups: e.target.checked ? [...d.groups, group] : d.groups.filter(g => g !== group) }))} />{group}</label>)}</fieldset>
        <p className="control-note">Chỉ hiển thị nhóm trong phạm vi quyền được phép cấp. Nhóm Admin do hệ thống khởi tạo và quản lý.</p>
        {editing && <label className="account-checkbox"><input type="checkbox" checked={draft.enabled} onChange={e => setDraft(d => ({ ...d, enabled: e.target.checked }))} />Tài khoản hoạt động</label>}
        <button className="save-mission" disabled={pending}>{pending ? "Đang lưu…" : editing ? "Lưu tài khoản" : "Tạo tài khoản"}</button>
        {editing && <button type="button" onClick={() => { setEditing(null); setDraft(empty); }}>Hủy chỉnh sửa</button>}
      </form>
    </div>
  </section>;
}
