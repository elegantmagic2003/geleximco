import { lazy } from "react";
import { BrowserRouter, Navigate, Route, Routes } from "react-router-dom";
import AppLayout from "./app/AppLayout";
import { OperationsProvider } from "./app/OperationsContext";
import "./styles.css";
import { AuthProvider, LoginScreen, useAuth } from "./app/AuthContext";

const DevicesPage = lazy(() => import("./pages/DevicesPage"));
const ExecutionsPage = lazy(() => import("./pages/ExecutionsPage"));
const MissionsPage = lazy(() => import("./pages/MissionsPage"));
const MonitorPage = lazy(() => import("./pages/MonitorPage"));
const AccountsPage = lazy(() => import("./pages/AccountsPage"));

export default function App() {
  return <BrowserRouter><AuthProvider><AuthenticatedApp /></AuthProvider></BrowserRouter>;
}

function AuthenticatedApp() {
  const { account, logout } = useAuth();
  if (account === undefined) return <div className="route-loading">Đang kiểm tra phiên đăng nhập…</div>;
  if (!account) return <LoginScreen />;
  if (!account.groups.includes("Admin")) return <main className="auth-screen"><div className="panel auth-card"><h1>Chưa được cấp quyền truy cập</h1><p>Tài khoản hiện chưa thuộc nhóm được phép sử dụng hệ thống.</p><button onClick={() => void logout()}>Đăng xuất</button></div></main>;
  return (
      <OperationsProvider>
        <Routes>
          <Route element={<AppLayout />}>
            <Route index element={<Navigate to="/devices" replace />} />
            <Route path="devices" element={<DevicesPage />} />
            <Route path="monitor" element={<MonitorPage />} />
            <Route path="missions" element={<MissionsPage />} />
            <Route path="executions" element={<ExecutionsPage />} />
            <Route path="accounts" element={<AccountsPage />} />
            <Route path="*" element={<Navigate to="/devices" replace />} />
          </Route>
        </Routes>
      </OperationsProvider>
  );
}
