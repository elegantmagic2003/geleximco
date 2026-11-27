import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { readJson } from "../api";
import { useAuth } from "../app/AuthContext";
import { apiFetch } from "../lib/apiFetch";
import { mediaSize } from "./MediaPage";

interface Storage { rootPath: string; availableBytes: number; storedBytes: number; readyAssets: number; incompleteAssets: number }
export default function MediaStoragePage() {
  const { can } = useAuth();
  const [storage, setStorage] = useState<Storage>();
  const [error, setError] = useState<string>();
  useEffect(() => { void apiFetch("/api/admin/media-storage").then(readJson<Storage>).then(setStorage).catch(reason => setError(String(reason))); }, []);
  return <section className="accounts-page"><h2>Lưu trữ media</h2>{error && <p className="auth-error" role="alert">{error}</p>}
    <div className="panel account-panel"><p>File được lưu trên ổ đĩa; PostgreSQL lưu metadata, checksum và liên kết nghiệp vụ.</p>{storage && <dl className="definition-list">
      <div><dt>Thư mục</dt><dd>{storage.rootPath}</dd></div><div><dt>Ổ đĩa còn trống</dt><dd>{mediaSize(storage.availableBytes)}</dd></div>
      <div><dt>File đã lập chỉ mục</dt><dd>{storage.readyAssets} · {mediaSize(storage.storedBytes)}</dd></div><div><dt>Bản ghi chưa sẵn sàng</dt><dd>{storage.incompleteAssets}</dd></div>
    </dl>}<p>Video camera được chia thành segment khoảng 5 phút và lập chỉ mục sau khi hoàn tất. Chính sách demo: giữ 7 ngày; bản ghi được bảo toàn không tự xóa.</p>
      {can("media.read") && <Link to="/media" state={{ returnTo: "/admin/media-storage" }}>Xem lại video giám sát</Link>}
    </div></section>;
}
