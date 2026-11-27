import { useEffect, useState } from "react";
import { readJson } from "../api";
import { apiFetch } from "../lib/apiFetch";

interface Group { name: string; permissions: string[] }
const labels: Record<string, string> = {
  "media.read": "Xem lại và tải video giám sát", "media.write": "Liên kết video với chuyến bay", "media.manage": "Bảo toàn và xóa bản ghi camera",
  "devices.read": "Xem thiết bị và telemetry", "camera.read": "Xem camera", "commands.read": "Xem lịch sử lệnh",
  "missions.read": "Xem tuyến", "missions.write": "Tạo và sửa tuyến nháp", "missions.delete": "Xóa tuyến nháp",
  "missions.assign": "Gắn/gỡ tuyến", "missions.preflight": "Chạy preflight", "missions.start": "Bắt đầu nhiệm vụ",
  "executions.read": "Xem chuyến bay", "executions.amend": "Điều chỉnh nhiệm vụ đang bay",
  "commands.hold": "HOLD", "commands.resume": "RESUME", "commands.rth": "RTH", "commands.land": "LAND",
  "commands.manual": "Lệnh bay thủ công", "alerts.read": "Xem cảnh báo", "alerts.write": "Tạo/sửa cảnh báo",
  "alerts.resolve": "Cập nhật trạng thái cảnh báo", "map.read": "Xem GIS và công trình", "accounts.manage": "Quản lý tài khoản",
  "groups.manage": "Quản lý nhóm quyền", "audit.read": "Xem nhật ký thao tác", "system.manage": "Quản trị hệ thống",
};
export default function GroupsPage() {
  const [groups, setGroups] = useState<Group[]>([]);
  const [catalog, setCatalog] = useState<string[]>([]);
  const [editing, setEditing] = useState<string | null>(null);
  const [draft, setDraft] = useState<Group>({ name: "", permissions: [] });
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const canEdit = (group: Group) => group.name !== "Admin" && group.permissions.every(permission => catalog.includes(permission));
  const readOnly = editing !== null && !canEdit(draft);
  const load = async () => {
    const [next, permissions] = await Promise.all([
      apiFetch("/api/admin/group-permissions").then(readJson<Group[]>), apiFetch("/api/admin/permissions").then(readJson<string[]>),
    ]); setGroups(next); setCatalog(permissions);
  };
  useEffect(() => { void load().catch(reason => setError(String(reason))); }, []);
  return <section className="accounts-page"><h2>Nhóm quyền</h2>
    {error && <p className="auth-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <div className="account-columns"><div className="panel account-panel"><h3>Các nhóm hiện có</h3><table><thead><tr><th>Nhóm</th><th>Số quyền</th><th /></tr></thead><tbody>
      {groups.map(group => <tr key={group.name}><td>{group.name}</td><td>{group.permissions.length}</td><td><button disabled={pending} onClick={() => { setEditing(group.name); setDraft({ ...group, permissions: [...group.permissions] }); setMessage(null); }}>{canEdit(group) ? "Chỉnh sửa" : "Xem"}</button></td></tr>)}
    </tbody></table></div>
    <form className="panel account-panel auth-card" onSubmit={event => {
      event.preventDefault(); setPending(true); setError(null); setMessage(null);
      void apiFetch(editing ? `/api/admin/group-permissions/${encodeURIComponent(editing)}` : "/api/admin/group-permissions", {
        method: editing ? "PUT" : "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(draft),
      }).then(readJson).then(async () => { setMessage("Đã lưu nhóm quyền. Các thành viên cần đăng nhập lại để nhận quyền mới."); setEditing(null); setDraft({ name: "", permissions: [] }); await load(); })
        .catch(reason => setError(String(reason))).finally(() => setPending(false));
    }}><h3>{editing ? "Chỉnh sửa nhóm" : "Tạo nhóm"}</h3>
      <label>Tên nhóm<input required maxLength={64} disabled={!!editing} value={draft.name} onChange={event => setDraft(d => ({ ...d, name: event.target.value }))} /></label>
      <fieldset><legend>Quyền được cấp</legend>{[...new Set([...catalog, ...draft.permissions])].map(permission => <label className="account-checkbox" key={permission}>
        <input type="checkbox" checked={draft.permissions.includes(permission)} disabled={readOnly} onChange={event => setDraft(d => ({ ...d, permissions: event.target.checked ? [...d.permissions, permission] : d.permissions.filter(p => p !== permission) }))} />{labels[permission] ?? permission}
      </label>)}</fieldset>
      {readOnly && <p className="control-note">{editing === "Admin" ? "Nhóm Admin do hệ thống quản lý." : "Nhóm này có quyền ngoài phạm vi quản lý của bạn."}</p>}
      <button disabled={pending || readOnly}>{pending ? "Đang lưu…" : "Lưu nhóm quyền"}</button>
      {editing && <button type="button" onClick={() => { setEditing(null); setDraft({ name: "", permissions: [] }); }}>Tạo nhóm khác</button>}
    </form></div></section>;
}
