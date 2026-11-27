import { lazy, Suspense, type ReactNode } from "react";
import { BrowserRouter, Navigate, Route, Routes } from "react-router-dom";
import AppLayout from "./app/AppLayout";
import { OperationsProvider } from "./app/OperationsContext";
import "./styles.css";
import { AuthProvider, LoginScreen, useAuth } from "./app/AuthContext";
import AdminLayout, { AdminHome } from "./app/AdminLayout";
import { adminNavigation, operationNavigation } from "./app/navigation";

const DevicesPage = lazy(() => import("./pages/DevicesPage"));
const ExecutionsPage = lazy(() => import("./pages/ExecutionsPage"));
const MissionsPage = lazy(() => import("./pages/MissionsPage"));
const MonitorPage = lazy(() => import("./pages/MonitorPage"));
const AccountsPage = lazy(() => import("./pages/AccountsPage"));
const GroupsPage = lazy(() => import("./pages/GroupsPage"));
const ProfilePage = lazy(() => import("./pages/ProfilePage"));
const AuditPage = lazy(() => import("./pages/AuditPage"));
const MediaPage = lazy(() => import("./pages/MediaPage"));
const MediaStoragePage = lazy(() => import("./pages/MediaStoragePage"));
const SurveillancePage = lazy(() => import("./pages/SurveillancePage"));

export default function App() {
  return <BrowserRouter><AuthProvider><AuthenticatedApp /></AuthProvider></BrowserRouter>;
}

function AuthenticatedApp() {
  const { account, logout, can } = useAuth();
  if (account === undefined) return <div className="route-loading">Đang kiểm tra phiên đăng nhập…</div>;
  if (!account) return <LoginScreen />;
  if (!account.permissions.length) return <main className="auth-screen"><div className="panel auth-card"><h1>Chưa được cấp quyền truy cập</h1><p>Tài khoản hiện chưa được cấp quyền sử dụng hệ thống.</p><button onClick={() => void logout()}>Đăng xuất</button></div></main>;
  const home = operationNavigation.find(item => can(item.permission))?.to ?? (can("media.read") ? "/media" : adminNavigation.some(item => can(item.permission)) ? "/admin" : "/profile");
  return (
        <Routes>
          <Route path="admin" element={<PermissionRoute any={adminNavigation.map(item => item.permission)}><AdminLayout /></PermissionRoute>}>
            <Route index element={<AdminHome />} />
            <Route path="accounts" element={<PermissionRoute any={["accounts.manage"]}><AccountsPage /></PermissionRoute>} />
            <Route path="groups" element={<PermissionRoute any={["groups.manage"]}><GroupsPage /></PermissionRoute>} />
            <Route path="audit" element={<PermissionRoute any={["audit.read"]}><AuditPage /></PermissionRoute>} />
            <Route path="media-storage" element={<PermissionRoute any={["system.manage"]}><MediaStoragePage /></PermissionRoute>} />
            <Route path="*" element={<AdminHome />} />
          </Route>
          <Route path="accounts" element={<Navigate to="/admin/accounts" replace />} />
          <Route path="groups" element={<Navigate to="/admin/groups" replace />} />
          <Route path="media" element={<PermissionRoute any={["media.read"]}><Suspense fallback={<div className="route-loading">Đang tải video giám sát…</div>}><MediaPage /></Suspense></PermissionRoute>} />
          <Route path="surveillance" element={<PermissionRoute any={["camera.read"]}><Suspense fallback={<div className="route-loading">Đang tải giám sát tổng…</div>}><SurveillancePage key={account.id} /></Suspense></PermissionRoute>} />
          <Route element={<OperationsProvider><AppLayout /></OperationsProvider>}>
            <Route index element={<Navigate to={home} replace />} />
            <Route path="devices" element={<PermissionRoute any={["devices.read"]}><DevicesPage /></PermissionRoute>} />
            <Route path="monitor" element={<PermissionRoute any={["camera.read"]}><MonitorPage /></PermissionRoute>} />
            <Route path="missions" element={<PermissionRoute any={["map.read"]}><MissionsPage /></PermissionRoute>} />
            <Route path="executions" element={<PermissionRoute any={["executions.read"]}><ExecutionsPage /></PermissionRoute>} />
            <Route path="profile" element={<ProfilePage />} />
            <Route path="*" element={<Navigate to={home} replace />} />
          </Route>
        </Routes>
  );
}

function PermissionRoute({ any, children }: { any: string[]; children: ReactNode }) {
  const { can } = useAuth();
  return any.some(can) ? children : <div className="panel account-panel" role="alert">Bạn chưa được cấp quyền xem màn hình này.</div>;
}
