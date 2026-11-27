export const operationNavigation = [
  { to: "/devices", label: "Thiết bị", permission: "devices.read" },
  { to: "/monitor", label: "Live Monitor", permission: "camera.read" },
  { to: "/missions", label: "GIS & Planner", permission: "map.read" },
  { to: "/executions", label: "Mission Executions", permission: "executions.read" },
];

export const adminNavigation = [
  { to: "/admin/accounts", label: "Tài khoản", permission: "accounts.manage" },
  { to: "/admin/groups", label: "Nhóm quyền", permission: "groups.manage" },
  { to: "/admin/audit", label: "Nhật ký thao tác", permission: "audit.read" },
  { to: "/admin/media-storage", label: "Lưu trữ media", permission: "system.manage" },
];
