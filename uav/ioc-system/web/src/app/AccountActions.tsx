import { useEffect, useRef, useState } from "react";
import { Link, useLocation } from "react-router-dom";
import { useAuth } from "./AuthContext";

export default function AccountActions() {
  const { account, logout } = useAuth();
  const { pathname } = useLocation();
  const menu = useRef<HTMLDetailsElement>(null);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  useEffect(() => { if (menu.current) menu.current.open = false; }, [pathname]);
  useEffect(() => {
    const close = (event: PointerEvent) => {
      if (menu.current && !menu.current.contains(event.target as Node)) menu.current.open = false;
    };
    document.addEventListener("pointerdown", close);
    return () => document.removeEventListener("pointerdown", close);
  }, []);
  return <details className="account-menu" ref={menu} onKeyDown={event => {
    if (event.key === "Escape" && event.currentTarget.open) {
      event.currentTarget.open = false;
      event.currentTarget.querySelector("summary")?.focus();
    }
  }}>
    <summary aria-label={`Tài khoản ${account?.userName ?? ""}`}>{account?.userName}<span aria-hidden="true">⌄</span></summary>
    <div className="account-menu-panel">
      <Link to="/profile">Thông tin cá nhân & đổi mật khẩu</Link>
      <button disabled={pending} onClick={async () => {
        setPending(true); setError(null);
        try { await logout(); }
        catch (reason) { setError(String(reason)); }
        finally { setPending(false); }
      }}>{pending ? "Đang đăng xuất…" : "Đăng xuất"}</button>
      {error && <p className="auth-error" role="alert">{error}</p>}
    </div>
  </details>;
}
