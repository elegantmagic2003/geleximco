#!/bin/sh
set -eu
# The same persistent directory contains the MP4 and a tiny completion marker.
# Atomic rename prevents IOC reading a partially written duration.
printf '%s\n' "$MTX_SEGMENT_DURATION" > "$MTX_SEGMENT_PATH.complete.tmp"
mv "$MTX_SEGMENT_PATH.complete.tmp" "$MTX_SEGMENT_PATH.complete"
