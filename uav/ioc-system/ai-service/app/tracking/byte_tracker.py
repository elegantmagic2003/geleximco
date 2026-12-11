import numpy as np
import supervision as sv
from trackers import ByteTrackTracker

from app.detection.torchvision_detector import Detection


class TrafficByteTracker:
    """ByteTrack state owned by one processed video session."""

    def __init__(
        self,
        frame_rate: float,
        lost_track_buffer: int = 60,
        activation_threshold: float = 0.25,
        high_confidence_threshold: float = 0.6,
    ) -> None:
        self._tracker = ByteTrackTracker(
            lost_track_buffer=lost_track_buffer,
            frame_rate=frame_rate,
            track_activation_threshold=activation_threshold,
            minimum_consecutive_frames=2,
            high_conf_det_threshold=high_confidence_threshold,
        )

    def update(
        self,
        detections: list[Detection],
        frame: np.ndarray,
        timestamp: float,
    ) -> list[dict[str, object]]:
        boxes = np.asarray([item.bbox for item in detections], dtype=np.float32).reshape(-1, 4)
        confidences = np.asarray([item.confidence for item in detections], dtype=np.float32)
        class_ids = np.asarray([item.class_id for item in detections], dtype=np.int32)
        by_class_id = {item.class_id: item.class_name for item in detections}

        tracked = self._tracker.update(
            sv.Detections(xyxy=boxes, confidence=confidences, class_id=class_ids),
            timestamp=timestamp,
        )

        result: list[dict[str, object]] = []
        tracker_ids = tracked.tracker_id
        if tracker_ids is None:
            tracker_ids = np.full(len(tracked), -1, dtype=np.int32)

        for box, confidence, class_id, tracker_id in zip(
            tracked.xyxy,
            tracked.confidence,
            tracked.class_id,
            tracker_ids,
        ):
            result.append(
                {
                    "trackId": int(tracker_id) if int(tracker_id) >= 0 else None,
                    "classId": int(class_id),
                    "className": by_class_id.get(int(class_id), "unknown"),
                    "confidence": float(confidence) if confidence is not None else None,
                    "bbox": [float(value) for value in box],
                }
            )
        return result
