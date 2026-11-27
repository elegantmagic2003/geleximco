FROM bluenviron/mediamtx:1.21.3 AS mediamtx
# The upstream minimal image has no shell. The completion hook only needs BusyBox;
# it does not require FFmpeg or access to IOC credentials.
FROM alpine:3.23
COPY --from=mediamtx /mediamtx /mediamtx
COPY segment-complete.sh /segment-complete.sh
ENTRYPOINT ["/mediamtx"]
