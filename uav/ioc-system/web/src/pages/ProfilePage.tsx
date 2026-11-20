import { useState } from "react";
import { readJson } from "../api";
import { useAuth } from "../app/AuthContext";
import { apiFetch, resetCsrf } from "../lib/apiFetch";

export default function ProfilePage() {
  const { account } = useAuth();
  const [passwords, setPasswords] = useState({ currentPassword: "", newPassword: "" });
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  return <section className="accounts-page"><h2>Tài khoản của bạn</h2><p>{account?.displayName} · {account?.groups.join(", ")}</p>
    <form className="panel account-panel auth-card" onSubmit={event => {
      event.preventDefault(); setPending(true); setError(null); setMessage(null);
      void apiFetch("/api/auth/password", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(passwords) })
        .then(async response => { if (!response.ok) await readJson(response); resetCsrf(); setMessage("Đã đổi mật khẩu và thu hồi các phiên đăng nhập cũ."); setPasswords({ currentPassword: "", newPassword: "" }); })
        .catch(reason => setError(String(reason))).finally(() => setPending(false));
    }}><h3>Đổi mật khẩu</h3>
      <label>Mật khẩu hiện tại<input type="password" autoComplete="current-password" maxLength={128} required value={passwords.currentPassword} onChange={event => setPasswords(p => ({ ...p, currentPassword: event.target.value }))} /></label>
      <label>Mật khẩu mới<input type="password" autoComplete="new-password" required minLength={12} maxLength={128} value={passwords.newPassword} onChange={event => setPasswords(p => ({ ...p, newPassword: event.target.value }))} /></label>
      {error && <p className="auth-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
      <button disabled={pending}>Đổi mật khẩu</button>
    </form></section>;
}
