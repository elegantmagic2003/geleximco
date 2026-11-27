import { useEffect, useRef, useState } from "react";

export interface SurveillanceSource {
  id: string;
  sourceType: "Uav" | "FixedCamera";
  whepEndpoint: string;
  ready: boolean;
}

type Playback = "waiting" | "connecting" | "live" | "reconnecting";
const labels: Record<Playback, string> = { waiting: "Chờ nguồn phát", connecting: "Đang kết nối", live: "LIVE", reconnecting: "Đang kết nối lại" };

function waitForIce(peer: RTCPeerConnection, signal: AbortSignal) {
  if (peer.iceGatheringState === "complete") return Promise.resolve();
  return new Promise<void>((resolve, reject) => {
    const finish = (error?: Error) => {
      clearTimeout(timer);
      peer.removeEventListener("icegatheringstatechange", change);
      signal.removeEventListener("abort", abort);
      if (error) reject(error); else resolve();
    };
    const change = () => { if (peer.iceGatheringState === "complete") finish(); };
    const abort = () => finish(new DOMException("Aborted", "AbortError"));
    const timer = window.setTimeout(() => finish(new Error("ICE timeout")), 5000);
    peer.addEventListener("icegatheringstatechange", change);
    signal.addEventListener("abort", abort, { once: true });
    if (signal.aborted) abort(); else change();
  });
}

export default function SurveillanceVideo({ source, focused, onFocus }: {
  source: SurveillanceSource; focused: boolean; onFocus: () => void;
}) {
  const video = useRef<HTMLVideoElement>(null);
  const [playback, setPlayback] = useState<Playback>("waiting");
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (!source.ready || !source.whepEndpoint) { setPlayback("waiting"); return; }
    const element = video.current!;
    const controller = new AbortController();
    const peer = new RTCPeerConnection();
    const media = new MediaStream();
    let session: string | undefined;
    let retry: number | undefined;
    let lastTime = 0;
    let lastFrame = Date.now();
    const release = () => {
      if (session) void fetch(session, { method: "DELETE", keepalive: true }).catch(() => {});
      session = undefined;
    };
    const reconnect = () => {
      if (controller.signal.aborted || retry !== undefined) return;
      setPlayback("reconnecting");
      peer.close(); release();
      retry = window.setTimeout(() => setAttempt(value => value + 1), 3000);
    };
    setPlayback("connecting");
    element.srcObject = media;
    peer.ontrack = event => {
      media.addTrack(event.track);
      void element.play().catch(reconnect);
    };
    peer.onconnectionstatechange = () => {
      if (["failed", "disconnected"].includes(peer.connectionState)) reconnect();
    };
    const check = window.setInterval(() => {
      if (element.readyState >= 2 && element.currentTime > lastTime) {
        lastTime = element.currentTime; lastFrame = Date.now();
        if (retry === undefined) setPlayback("live");
      } else if (Date.now() - lastFrame > 12000) reconnect();
    }, 1000);
    void (async () => {
      peer.addTransceiver("video", { direction: "recvonly" });
      peer.addTransceiver("audio", { direction: "recvonly" });
      await peer.setLocalDescription(await peer.createOffer());
      await waitForIce(peer, controller.signal);
      const response = await fetch(source.whepEndpoint, {
        method: "POST", headers: { "Content-Type": "application/sdp" }, body: peer.localDescription!.sdp, signal: controller.signal,
      });
      if (!response.ok) throw new Error(`WHEP ${response.status}`);
      const location = response.headers.get("Location");
      if (location) {
        const resource = new URL(location, source.whepEndpoint);
        const endpoint = new URL(source.whepEndpoint);
        if (resource.origin === endpoint.origin && resource.pathname.startsWith(endpoint.pathname + "/")) session = resource.href;
      }
      if (controller.signal.aborted) { release(); return; }
      await peer.setRemoteDescription({ type: "answer", sdp: await response.text() });
    })().catch(() => { if (!controller.signal.aborted) reconnect(); });
    const close = () => {
      controller.abort(); clearInterval(check); clearTimeout(retry);
      peer.close(); release();
      media.getTracks().forEach(track => track.stop());
      element.srcObject = null;
    };
    window.addEventListener("pagehide", close);
    return () => { window.removeEventListener("pagehide", close); close(); };
  }, [source.ready, source.whepEndpoint, attempt]);

  return <article className={`surveillance-tile ${focused ? "focused" : ""}`} onDoubleClick={onFocus} aria-label={source.id}>
    <video ref={video} autoPlay muted playsInline aria-label={`Video ${source.id}`} />
    <header><div><small>{source.sourceType === "Uav" ? "UAV" : "CAMERA CỐ ĐỊNH"}</small><strong>{source.id.split("/")[1]}</strong></div>
      <span className={`surveillance-status ${playback}`} role="status">{labels[playback]}</span></header>
    {playback !== "live" && <div className="surveillance-video-message"><span aria-hidden="true">◉</span><p>{labels[playback]}</p></div>}
    <button className="surveillance-enlarge" type="button" onClick={onFocus} aria-label={`${focused ? "Thu nhỏ" : "Phóng lớn"} ${source.id}`}>{focused ? "Thu nhỏ" : "Phóng lớn"}</button>
  </article>;
}
