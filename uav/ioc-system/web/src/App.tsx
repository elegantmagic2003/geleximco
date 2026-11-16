import { lazy } from "react";
import { BrowserRouter, Navigate, Route, Routes } from "react-router-dom";
import AppLayout from "./app/AppLayout";
import { OperationsProvider } from "./app/OperationsContext";
import "./styles.css";

const DevicesPage = lazy(() => import("./pages/DevicesPage"));
const ExecutionsPage = lazy(() => import("./pages/ExecutionsPage"));
const MissionsPage = lazy(() => import("./pages/MissionsPage"));
const MonitorPage = lazy(() => import("./pages/MonitorPage"));

export default function App() {
  return (
    <BrowserRouter>
      <OperationsProvider>
        <Routes>
          <Route element={<AppLayout />}>
            <Route index element={<Navigate to="/devices" replace />} />
            <Route path="devices" element={<DevicesPage />} />
            <Route path="monitor" element={<MonitorPage />} />
            <Route path="missions" element={<MissionsPage />} />
            <Route path="executions" element={<ExecutionsPage />} />
            <Route path="*" element={<Navigate to="/devices" replace />} />
          </Route>
        </Routes>
      </OperationsProvider>
    </BrowserRouter>
  );
}
