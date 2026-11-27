import { useCallback, useEffect, useState, useRef } from "react";
import { Link, useLocation, useSearchParams } from "react-router-dom";
import { getMissionExecutions, readJson } from "../api";
import { useAuth } from "../app/AuthContext";
import { apiFetch } from "../lib/apiFetch";
import type { MissionExecution } from "../types";

type Source = "Uav" | "FixedCamera";
interface CameraSource { sourceType: Source; sourceId: string }
interface Asset {
  id: string; fileName: string; kind: "Image" | "Video"; contentType: string; fileSizeBytes: number;
  checksum?: string; sourceType: Source; sourceId: string; missionExecutionId?: string; trafficAlertId?: string;
  startedAt: string; endedAt?: string; createdAt: string; retentionUntil?: string; isProtected: boolean; status: string;
}
interface Archive { items: Asset[]; total: number }
const sources: Record<Source, string> = { Uav: "UAV", FixedCamera: "Camera cố định" };
const statuses: Record<string, string> = { Ready: "Sẵn sàng", Deleting: "Đang xóa", Missing: "Thiếu file" };
export const mediaSize = (bytes: number) => {
  const [divisor, unit] = bytes >= 1073741824 ? [1073741824, "GB"] : bytes >= 1048576 ? [1048576, "MB"] : [1024, "KB"];
  return `${(bytes / Number(divisor)).toFixed(1)} ${unit}`;
};
const time = (value?: string) => value ? new Date(value).toLocaleString("vi-VN") : "—";

export default function MediaPage() {
  const { can } = useAuth();
  const location = useLocation();
  const video = useRef<HTMLVideoElement>(null);
  const [cameraSources, setCameraSources] = useState<CameraSource[]>([]);
  const [seekTo, setSeekTo] = useState(0);
  const [autoPlay, setAutoPlay] = useState(false);
  const [params, setParams] = useSearchParams();
  const [archive, setArchive] = useState<Archive>({ items: [], total: 0 });
  const [timeline, setTimeline] = useState<Asset[]>([]);
  const [selectedId, setSelectedId] = useState<string>();
  const [offset, setOffset] = useState(0);
  const [loading, setLoading] = useState(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string>();
  const [notice, setNotice] = useState<string>();
  const [executions, setExecutions] = useState<MissionExecution[]>([]);
  const [linkExecution, setLinkExecution] = useState("");
  const query = params.toString();
  const today = new Date().toLocaleDateString("en-CA");
  const day = params.get("day") ?? (params.has("executionId") || params.has("alertId") ? "" : today);
  const fromTime = params.get("fromTime") || "00:00";
  const toTime = params.get("toTime") || "23:59";
  const rangeStart = day ? new Date(`${day}T${fromTime}:00`).getTime() : 0;
  const rangeEnd = day ? new Date(`${day}T${toTime}:59.999`).getTime() : 0;
  const sourceValue = params.get("sourceId") ? `${params.get("sourceType") || "Uav"}/${params.get("sourceId")}` : "";
  const requestedReturn = (location.state as { returnTo?: string } | null)?.returnTo;
  const returnTo = requestedReturn && ["/devices", "/executions", "/missions", "/admin/media-storage"].includes(requestedReturn)
    ? requestedReturn : can("devices.read") ? "/devices" : can("camera.read") ? "/monitor" : "/profile";
  const selected = timeline.find(item => item.id === selectedId) ?? archive.items.find(item => item.id === selectedId);
  const load = useCallback(async (signal?: AbortSignal) => {
    const filters = new URLSearchParams(query);
    filters.delete("day"); filters.delete("fromTime"); filters.delete("toTime");
    if (day) {
      if (rangeEnd < rangeStart) throw new Error("Giờ kết thúc phải sau giờ bắt đầu.");
      filters.set("from", new Date(rangeStart).toISOString()); filters.set("to", new Date(rangeEnd).toISOString());
    }
    filters.set("offset", String(offset));
    const timelineFilters = new URLSearchParams(filters); timelineFilters.delete("offset"); timelineFilters.delete("executionId"); timelineFilters.delete("alertId");
    const [next, spans] = await Promise.all([
      apiFetch(`/api/media?${filters}`, { signal }).then(readJson<Archive>),
      sourceValue && day ? apiFetch(`/api/media/timeline?${timelineFilters}`, { signal }).then(readJson<Asset[]>) : Promise.resolve(null),
    ]);
    setArchive(next); setTimeline(spans ?? next.items);
    setSelectedId(current => (spans ?? next.items).some(item => item.id === current) ? current : next.items[0]?.id);
  }, [query, offset, day, rangeStart, rangeEnd, sourceValue]);
  useEffect(() => {
    const controller = new AbortController(); setLoading(true); setError(undefined);
    void load(controller.signal).catch(reason => { if (!controller.signal.aborted) setError(String(reason)); }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [load]);
  useEffect(() => {
    void Promise.all([
      apiFetch("/api/media/sources").then(readJson<CameraSource[]>).then(setCameraSources),
      can("media.write") && can("executions.read") ? getMissionExecutions().then(setExecutions) : Promise.resolve(),
    ]).catch(reason => setError(String(reason)));
  }, [can]);
  useEffect(() => { setLinkExecution(selected?.missionExecutionId || ""); }, [selected]);

  function filter(key: string, value: string) {
    const next = new URLSearchParams(params); if (value || key === "day") next.set(key, value); else next.delete(key);
    setSeekTo(0); setAutoPlay(false);
    setParams(next, { replace: true, state: location.state }); setOffset(0);
  }
  async function action(task: () => Promise<unknown>, message: string) {
    setPending(true); setError(undefined); setNotice(undefined);
    try { await task(); await load(); setNotice(message); }
    catch (reason) { setError(String(reason)); }
    finally { setPending(false); }
  }
  const executionOptions = (vehicleId: string, current: string) => <>
    <option value="">Không gắn chuyến bay</option>
    {current && !executions.some(e => e.id === current && e.vehicleId === vehicleId) && <option value={current}>{current.slice(0, 8)} · liên kết hiện tại</option>}
    {executions.filter(e => e.vehicleId === vehicleId).map(e => <option key={e.id} value={e.id}>{e.vehicleId} · {time(e.startedAt || e.createdAt)} · {e.status}</option>)}
  </>;
  function selectRecording(item: Asset, seconds = 0, play = false) {
    setSelectedId(item.id); setSeekTo(seconds); setAutoPlay(play);
    if (item.id === selectedId && video.current) video.current.currentTime = seconds;
  }
  return <main className="media-page">
    <Link className="media-back" to={returnTo} replace>← Quay lại</Link>
    <div className="panel media-toolbar"><div><span className="eyebrow">VIDEO ARCHIVE</span><h2>Video giám sát đã lưu</h2><p>Chọn camera hoặc UAV và khoảng thời gian để xem lại bản ghi.</p></div>
      <div className="media-actions"><button disabled={loading || pending} onClick={() => void action(() => load(), "Đã cập nhật danh sách.")}>Làm mới</button>
      </div>
    </div>
    {error && <p className="auth-error" role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}
    <form className="panel media-filters" onSubmit={event => { event.preventDefault(); setOffset(0); }}>
      <label>Camera / UAV<select aria-label="Camera / UAV" value={sourceValue} onChange={event => {
        const next = new URLSearchParams(params); const [type, id] = event.target.value.split("/");
        if (id) { next.set("sourceType", type); next.set("sourceId", id); } else { next.delete("sourceType"); next.delete("sourceId"); }
        next.delete("executionId"); setSeekTo(0); setAutoPlay(false);
        setParams(next, { replace: true, state: location.state }); setOffset(0);
      }}><option value="">Tất cả nguồn ghi hình</option>
        {sourceValue && !cameraSources.some(item => `${item.sourceType}/${item.sourceId}` === sourceValue) && <option value={sourceValue}>{params.get("sourceId")} · chưa có bản ghi</option>}
        {cameraSources.map(item => <option key={`${item.sourceType}/${item.sourceId}`} value={`${item.sourceType}/${item.sourceId}`}>{sources[item.sourceType]} · {item.sourceId}</option>)}
      </select></label>
      <label>Ngày ghi<input type="date" value={day || ""} onChange={event => filter("day", event.target.value)} /></label>
      <label>Từ giờ<input type="time" disabled={!day} value={fromTime} onChange={event => filter("fromTime", event.target.value)} /></label>
      <label>Đến giờ<input type="time" disabled={!day} value={toTime} onChange={event => filter("toTime", event.target.value)} /></label>
      <button type="button" onClick={() => { setParams({}, { replace: true, state: location.state }); setOffset(0); setSeekTo(0); setAutoPlay(false); }}>Bỏ bộ lọc</button>
      {(params.get("executionId") || params.get("alertId")) && <span className="media-context">Đang lọc theo {params.get("executionId") ? "chuyến bay" : "cảnh báo"} được chọn</span>}
    </form>
    {day && rangeEnd > rangeStart && timeline.length > 0 && <div className="panel media-timeline"><h3>Khoảng thời gian có bản ghi · {day}</h3><div className="media-time-labels">{Array.from({ length: 5 }, (_, index) => <span key={index}>{new Date(rangeStart + (rangeEnd - rangeStart) * index / 4).toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit", second: rangeEnd - rangeStart <= 3600000 ? "2-digit" : undefined })}</span>)}</div>
      <div className="media-time-track" aria-label="Các khoảng thời gian có video">{timeline.map(item => {
        const start = Math.max(0, (new Date(item.startedAt).getTime() - rangeStart) * 100 / (rangeEnd - rangeStart));
        const end = Math.min(100, (new Date(item.endedAt || item.startedAt).getTime() - rangeStart) * 100 / (rangeEnd - rangeStart));
        return <button key={item.id} title={`${item.sourceId} · ${time(item.startedAt)}`} aria-label={`Xem ${item.fileName}`} onClick={event => {
          const track = event.currentTarget.parentElement!.getBoundingClientRect();
          const at = event.detail === 0 ? new Date(item.startedAt).getTime() : rangeStart + (event.clientX - track.left) / track.width * (rangeEnd - rangeStart);
          selectRecording(item, Math.max(0, Math.min((at - new Date(item.startedAt).getTime()) / 1000, (new Date(item.endedAt || item.startedAt).getTime() - new Date(item.startedAt).getTime()) / 1000 - .1)));
        }} style={{ left: `${start}%`, width: `${Math.max(.35, end - start)}%` }} />;
      })}</div><small>{sourceValue ? "Các bản ghi của camera trong khoảng thời gian đã chọn." : "Các bản ghi trên trang hiện tại. Chọn một camera để xem đầy đủ timeline."} Nhấn vào đoạn màu xanh để xem lại.</small></div>}
    <div className="media-columns"><div className="panel media-list"><h3>{loading ? "Đang tải…" : `${archive.total} bản ghi video`}</h3>
      {!loading && !archive.items.length && <p className="empty-copy">Không có video đã lưu trong khoảng thời gian được chọn.</p>}
      {archive.items.map(item => <button className={`media-list-item ${selectedId === item.id ? "selected" : ""}`} key={item.id} onClick={() => selectRecording(item)}>
        <span className="media-file-kind">VIDEO</span><span><strong>{sources[item.sourceType]} · {item.sourceId}</strong><small>{time(item.startedAt)}{item.endedAt ? ` → ${time(item.endedAt)}` : ""}</small></span>
        <span><small>{mediaSize(item.fileSizeBytes)}</small><small>{item.isProtected ? "Được bảo toàn" : statuses[item.status] || item.status}</small></span>
      </button>)}
      {archive.total > 100 && <div className="media-actions"><button disabled={!offset || loading || pending} onClick={() => setOffset(value => Math.max(0, value - 100))}>Trang trước</button><span>{offset + 1}–{Math.min(offset + 100, archive.total)} / {archive.total}</span><button disabled={offset + 100 >= archive.total || loading || pending} onClick={() => setOffset(value => value + 100)}>Trang sau</button></div>}
    </div><aside className="panel media-detail">{selected ? <>
      <h3>{sources[selected.sourceType]} · {selected.sourceId}</h3>
      {selected.status === "Ready" ? <video ref={video} className="media-preview" key={selected.id} controls autoPlay={autoPlay} preload="metadata" src={`/api/media/${selected.id}/content`}
        onLoadedMetadata={event => { event.currentTarget.currentTime = Math.max(0, Math.min(seekTo, event.currentTarget.duration - .05)); }} onEnded={() => {
          const next = timeline.filter(item => item.sourceType === selected.sourceType && item.sourceId === selected.sourceId && item.status === "Ready" && item.startedAt > selected.startedAt)
            .sort((a, b) => a.startedAt.localeCompare(b.startedAt))[0];
          if (next && selected.endedAt && new Date(next.startedAt).getTime() - new Date(selected.endedAt).getTime() <= 2000) selectRecording(next, 0, true);
        }} onError={() => setError("Trình duyệt không phát được video. Có thể tải bản ghi xuống để kiểm tra codec.")} /> : <p role="status">{statuses[selected.status] || selected.status}</p>}
      <dl className="definition-list"><div><dt>Nguồn</dt><dd>{sources[selected.sourceType]} · {selected.sourceId}</dd></div><div><dt>Bắt đầu</dt><dd>{time(selected.startedAt)}</dd></div><div><dt>Kết thúc</dt><dd>{time(selected.endedAt)}</dd></div><div><dt>Dung lượng</dt><dd>{mediaSize(selected.fileSizeBytes)}</dd></div><div><dt>Lưu đến</dt><dd>{selected.isProtected ? "Đang bảo toàn" : selected.retentionUntil ? time(selected.retentionUntil) : "Đến khi xóa thủ công"}</dd></div></dl>
      {selected.checksum && <details><summary>Kiểm tra toàn vẹn · SHA-256</summary><code className="media-checksum">{selected.checksum}</code></details>}
      <div className="media-actions">{selected.status === "Ready" && <a className="secondary-action" href={`/api/media/${selected.id}/content?download=true`}>Tải bản ghi</a>}
        {can("media.manage") && <><button disabled={pending || selected.status === "Deleting"} onClick={() => void action(() => apiFetch(`/api/media/${selected.id}/protection`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ isProtected: !selected.isProtected }) }).then(readJson), selected.isProtected ? "Đã bỏ bảo toàn." : "Đã bảo toàn bản ghi.")}>{selected.isProtected ? "Bỏ bảo toàn" : "Bảo toàn"}</button>
          <button className="danger-action" disabled={pending || selected.isProtected} onClick={() => { if (window.confirm("Xóa vĩnh viễn bản ghi camera này?")) void action(async () => { const response = await apiFetch(`/api/media/${selected.id}`, { method: "DELETE" }); if (!response.ok) await readJson(response); }, "Đã xóa bản ghi."); }}>Xóa bản ghi</button></>}
      </div>
      {can("media.write") && selected.sourceType === "Uav" && <form className="media-links" onSubmit={event => { event.preventDefault(); void action(() => apiFetch(`/api/media/${selected.id}/links`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ missionExecutionId: linkExecution || null }) }).then(readJson), "Đã lưu liên kết."); }}>
        <h4>Liên kết bản ghi</h4><label>Chuyến bay<select disabled={selected.sourceType !== "Uav" || pending} value={linkExecution} onChange={event => setLinkExecution(event.target.value)}>{executionOptions(selected.sourceId, linkExecution)}</select></label>
        <button disabled={pending || selected.status === "Deleting" || (linkExecution === (selected.missionExecutionId || ""))}>Lưu liên kết</button>
      </form>}
      {selected.missionExecutionId && can("executions.read") && <Link to={`/executions?vehicleId=${encodeURIComponent(selected.sourceId)}`}>Xem chuyến bay</Link>}
    </> : <p className="empty-copy">Chọn bản ghi để xem lại video giám sát.</p>}</aside></div>
  </main>;
}
