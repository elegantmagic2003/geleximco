import { Suspense } from "react";
import { NavLink, Outlet } from "react-router-dom";
import { useOperations } from "./OperationsContext";
import { useAuth } from "./AuthContext";
import AccountActions from "./AccountActions";
import { operationNavigation } from "./navigation";

export default function AppLayout() {
  const { connectionState, error, setError } = useOperations();
  const { can } = useAuth();

  return (
    <main className="app-shell">
      <header className="topbar">
        <div className="brand">
          <div className="brand-mark">GX</div>
          <div>
            <p>GELEXIMCO · IOC</p>
            <h1>UAV Operations</h1>
          </div>
        </div>
        <nav className="app-navigation" aria-label="Điều hướng chính">
          {operationNavigation.filter(item => can(item.permission)).map(item => <NavLink key={item.to} to={item.to}>{item.label}</NavLink>)}
        </nav>
        <div className="system-status">
          <AccountActions />
          <span className={`connection-indicator ${connectionState === "Trực tuyến" ? "online" : ""}`} />
          <div>
            <small>REALTIME LINK</small>
            <strong>{connectionState}</strong>
          </div>
          <div className="header-separator" />
          <div>
            <small>ENVIRONMENT</small>
            <strong>SIMULATOR</strong>
          </div>
        </div>
      </header>

      {error && (
        <div className="error-banner">
          <span>{error}</span>
          <button onClick={() => setError(null)}>Đóng</button>
        </div>
      )}

      <Suspense fallback={<div className="route-loading panel">Đang tải màn hình...</div>}>
        <Outlet />
      </Suspense>
    </main>
  );
}
