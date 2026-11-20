import { createContext, useContext, useEffect, useState, useCallback, type ReactNode } from "react";
import { readJson } from "../api";
import { apiFetch, resetCsrf } from "../lib/apiFetch";

export interface Account {
  id: string;
  userName: string;
  displayName: string;
  enabled: boolean;
  groups: string[];
  permissions: string[];
}
const AuthContext = createContext<{
  account: Account | null | undefined;
  login: (userName: string, password: string) => Promise<void>;
  logout: () => Promise<void>;
  can: (permission: string) => boolean;
} | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [account, setAccount] = useState<Account | null>();
  const [loadError, setLoadError] = useState<string | null>(null);
  const [retry, setRetry] = useState(0);
  const can = useCallback((permission: string) => account?.permissions.includes(permission) ?? false, [account]);
  useEffect(() => {
    let cancelled = false;
    const expired = () => setAccount(null);
    window.addEventListener("ioc-session-expired", expired);
    void apiFetch("/api/auth/me").then(async response => {
      const current = response.status === 401 ? null : await readJson<Account>(response);
      if (!cancelled) { setAccount(current); setLoadError(null); }
    }).catch(reason => { if (!cancelled) setLoadError(reason instanceof Error ? reason.message : "Không kết nối được máy chủ."); });
    return () => { cancelled = true; window.removeEventListener("ioc-session-expired", expired); };
  }, [retry]);
  const login = async (userName: string, password: string) => {
    const account = await readJson<Account>(await apiFetch("/api/auth/login", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ userName, password }),
    }));
    resetCsrf(); setAccount(account);
  };
  const logout = async () => {
    const response = await apiFetch("/api/auth/logout", { method: "POST" });
    if (!response.ok && response.status !== 401) await readJson(response);
    resetCsrf(); setAccount(null);
  };
  if (loadError) return <main className="auth-screen"><div className="panel auth-card"><p role="alert">{loadError}</p><button onClick={() => { setLoadError(null); setRetry(r => r + 1); }}>Thử kết nối lại</button></div></main>;
  return <AuthContext.Provider value={{ account, login, logout, can }}>{children}</AuthContext.Provider>;
}

export function useAuth() {
  const value = useContext(AuthContext);
  if (!value) throw new Error("AuthProvider is required.");
  return value;
}

export function LoginScreen() {
  const { login } = useAuth();
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return <main className="auth-screen"><form className="panel auth-card" onSubmit={event => {
    event.preventDefault(); setPending(true); setError(null);
    void login(userName, password).catch(reason => setError(reason instanceof Error ? reason.message : "Không đăng nhập được.")).finally(() => { setPending(false); setPassword(""); });
  }}>
    <p className="eyebrow">GELEXIMCO · IOC</p><h1>Đăng nhập hệ thống</h1>
    <label>Tên đăng nhập<input autoFocus autoComplete="username" required maxLength={64} value={userName} onChange={e => setUserName(e.target.value)} /></label>
    <label>Mật khẩu<input type="password" autoComplete="current-password" required maxLength={128} value={password} onChange={e => setPassword(e.target.value)} /></label>
    {error && <p className="auth-error" role="alert">{error}</p>}
    <button className="save-mission" disabled={pending}>{pending ? "Đang đăng nhập…" : "Đăng nhập"}</button>
  </form></main>;
}
