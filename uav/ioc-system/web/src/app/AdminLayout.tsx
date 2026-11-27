import { Suspense } from "react";
import { Link, NavLink, Navigate, Outlet } from "react-router-dom";
import { useAuth } from "./AuthContext";
import AccountActions from "./AccountActions";
import { adminNavigation, operationNavigation } from "./navigation";

export default function AdminLayout() {
  const { can } = useAuth();
  const operationsHome = operationNavigation.find(item => can(item.permission))?.to ?? (can("media.read") ? "/media" : undefined);
  return <main className="app-shell admin-shell">
    <header className="topbar">
      <div className="brand"><div className="brand-mark">GX</div><div><p>GELEXIMCO · IOC</p><h1>Quản trị hệ thống</h1></div></div>
      <div className="admin-header-actions">
        {operationsHome && <Link className="admin-back" to={operationsHome}>← Về điều hành</Link>}
        <AccountActions />
      </div>
    </header>
    <div className="admin-workspace">
      <aside className="panel admin-sidebar"><h2>Quản trị</h2><nav aria-label="Điều hướng quản trị">
        {adminNavigation.filter(item => can(item.permission)).map(item => <NavLink key={item.to} to={item.to}>{item.label}</NavLink>)}
      </nav></aside>
      <div className="admin-content"><Suspense fallback={<div className="route-loading panel">Đang tải màn hình quản trị…</div>}><Outlet /></Suspense></div>
    </div>
  </main>;
}

export function AdminHome() {
  const { can } = useAuth();
  return <Navigate to={adminNavigation.find(item => can(item.permission))?.to ?? "/profile"} replace />;
}
