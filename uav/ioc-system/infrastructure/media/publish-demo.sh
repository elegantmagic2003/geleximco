#!/bin/sh
# Four local sample files are replayed as independent RTSP camera publishers.
set -eu
pids=""
cleanup() {
  for pid in $pids; do kill "$pid" 2>/dev/null || true; done
  wait || true
}
trap cleanup EXIT
trap 'exit 0' INT TERM

publish() {
  ffmpeg -nostdin -hide_banner -loglevel warning -re -stream_loop -1 -i "/demo-input/$2" \
    -map 0:v:0 -an -vf 'scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,fps=15' \
    -c:v libx264 -preset veryfast -tune zerolatency -crf 23 -profile:v baseline -pix_fmt yuv420p -bf 0 -g 30 \
    -f rtsp -rtsp_transport tcp "rtsp://media-gateway:8554/camera/$1" &
  pids="$pids $!"
}

publish DEMO-LIVE-01 trungluong.mp4
publish DEMO-LIVE-02 hanoi_intersection.mp4
publish DEMO-LIVE-03 VNTraffic_Original-video.mp4
publish DEMO-LIVE-04 hoangvanthu.mp4
# Restart the group if any publisher fails, including after a gateway restart.
wait -n
exit 1
