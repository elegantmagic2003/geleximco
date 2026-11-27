import { useEffect, useRef, useState } from "react";
import { readJson } from "../api";
import { useAuth } from "../app/AuthContext";
import { apiFetch } from "../lib/apiFetch";
import SurveillanceVideo, { type SurveillanceSource } from "../components/SurveillanceVideo";

function preferences(key: string): { size: number; ids: string[] | null } {
  try {
    const value = JSON.parse(localStorage.getItem(key) || "null");
    if (value && [4, 9, 16].includes(value.size) && Array.isArray(value.ids)) {
      const ids = [...new Set<string>(value.ids.filter((id: unknown) => typeof id === "string" && /^(uav|camera)\/[A-Za-z0-9_-]{1,100}$/.test(id)))].slice(0, value.size);
      return { size: value.size, ids };
    }
  } catch { /* A blocked or outdated preference must not prevent viewing. */ }
  return { size: 4, ids: null };
}

export default function SurveillancePage() {
  const { account } = useAuth();
  const preferenceKey = `ioc.surveillance.${account?.id}`;
  const [saved] = useState(() => preferences(preferenceKey));
  const [size, setSize] = useState(saved.size);
  const [selection, setSelection] = useState<string[] | null>(saved.ids);
  const [sources, setSources] = useState<SurveillanceSource[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string>();
  const [refresh, setRefresh] = useState(0);
  const [search, setSearch] = useState("");
  const [showSources, setShowSources] = useState(true);
  const [focused, setFocused] = useState<string>();
  const screen = useRef<HTMLElement>(null);
  const selected = selection ?? sources.slice(0, size).map(source => source.id);
  const catalog = [...sources, ...selected.filter(id => !sources.some(source => source.id === id)).map(id => ({
    id, sourceType: id.startsWith("uav/") ? "Uav" as const : "FixedCamera" as const, whepEndpoint: "", ready: false,
  }))];

  useEffect(() => {
    const controller = new AbortController();
    let timer: number;
    const load = async () => {
      try {
        const items = await apiFetch("/api/surveillance/sources", { signal: controller.signal }).then(readJson<SurveillanceSource[]>);
        if (!controller.signal.aborted) {
          setSources(previous => [...items, ...previous.filter(source => !items.some(item => item.id === source.id)).map(source => ({ ...source, ready: false }))]);
          if (items.length) setSelection(previous => previous ?? items.slice(0, saved.size).map(source => source.id));
          setError(undefined);
        }
      } catch (reason) { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "Không tải được nguồn video."); }
      finally {
        if (!controller.signal.aborted) { setLoading(false); timer = window.setTimeout(() => void load(), 5000); }
      }
    };
    void load();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [refresh]);
  useEffect(() => {
    if (selection !== null) {
      try { localStorage.setItem(preferenceKey, JSON.stringify({ size, ids: selection })); } catch { /* Optional local preference. */ }
    }
  }, [preferenceKey, size, selection]);
  useEffect(() => {
    const escape = (event: KeyboardEvent) => { if (event.key === "Escape") setFocused(undefined); };
    window.addEventListener("keydown", escape);
    return () => window.removeEventListener("keydown", escape);
  }, []);

  const toggle = (id: string) => {
    const ids = selected.includes(id) ? selected.filter(value => value !== id) : [...selected, id];
    if (ids.length > 16) return;
    if (ids.length > size) setSize(ids.length <= 9 ? 9 : 16);
    if (!ids.includes(focused || "")) setFocused(undefined);
    setSelection(ids);
  };
  return <main className="surveillance-page" ref={screen}>
    <header className="surveillance-toolbar"><div><span className="eyebrow">TRUNG TÂM GIÁM SÁT</span><h1>Giám sát tổng</h1><p>{sources.filter(source => source.ready).length} nguồn đang phát · {selected.length} nguồn trên lưới</p></div>
      <div className="surveillance-tools"><button onClick={() => setShowSources(value => !value)} aria-expanded={showSources}>Nguồn video</button>
        <label>Bố cục<select aria-label="Bố cục lưới" value={size} onChange={event => { setSize(Number(event.target.value)); setSelection(selected); }}>
          {[4, 9, 16].map(count => <option key={count} value={count} disabled={selected.length > count}>{Math.sqrt(count)} × {Math.sqrt(count)}</option>)}
        </select></label>
        <button onClick={() => setRefresh(value => value + 1)}>Làm mới</button>
        <button onClick={() => void (document.fullscreenElement ? document.exitFullscreen() : screen.current!.requestFullscreen()).catch(() => setError("Không mở được toàn màn hình. Thử lại bằng thao tác trực tiếp trên trình duyệt."))}>Toàn màn hình</button>
      </div>
    </header>
    {error && <p className="surveillance-error" role="alert">{error}</p>}
    <div className={`surveillance-workspace ${showSources ? "with-sources" : ""}`}>
      {showSources && <aside className="surveillance-sources"><h2>Nguồn video</h2><input type="search" aria-label="Tìm nguồn video" placeholder="Tìm camera / UAV…" value={search} onChange={event => setSearch(event.target.value)} />
        {loading && <p role="status">Đang tải nguồn video…</p>}
        {!loading && !error && !catalog.length && <p>Chưa có nguồn video trực tiếp. Camera và UAV sẽ xuất hiện khi bắt đầu phát tín hiệu.</p>}
        {catalog.filter(source => source.id.toLowerCase().includes(search.toLowerCase())).map(source => <label key={source.id}>
          <input type="checkbox" checked={selected.includes(source.id)} disabled={!selected.includes(source.id) && selected.length >= 16} onChange={() => toggle(source.id)} />
          <span><strong>{source.id.split("/")[1]}</strong><small>{source.sourceType === "Uav" ? "UAV" : "Camera cố định"} · {source.ready ? "Có nguồn phát" : "Chờ tín hiệu"}</small></span>
        </label>)}
      </aside>}
      <section className={`surveillance-grid ${focused ? "has-focus" : ""}`} style={{ "--surveillance-columns": Math.sqrt(size) } as React.CSSProperties} aria-label="Lưới giám sát trực tiếp">
        {selected.map(id => {
          const source = catalog.find(item => item.id === id)!;
          return <SurveillanceVideo key={id} source={source} focused={focused === id} onFocus={() => setFocused(value => value === id ? undefined : id)} />;
        })}
        {Array.from({ length: size - selected.length }, (_, index) => <button type="button" key={`empty-${index}`} className="surveillance-empty" onClick={() => setShowSources(true)}><span aria-hidden="true">＋</span>Chọn nguồn video</button>)}
      </section>
    </div>
  </main>;
}
