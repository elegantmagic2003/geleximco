import json
import time
from collections import Counter, defaultdict
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import cv2
import numpy as np

from app.detection.torchvision_detector import TorchvisionTrafficDetector
from app.evaluation.mot_evaluator import (
    GroundTruthObject,
    MotEvaluator,
    load_mot_ground_truth,
)
from app.tracking.byte_tracker import TrafficByteTracker


def _track_color(track_id: int | None) -> tuple[int, int, int]:
    if track_id is None:
        return (0, 165, 255)
    value = (track_id * 67 + 101) % 180
    hsv = np.array([[[value, 220, 255]]], dtype=np.uint8)
    bgr = cv2.cvtColor(hsv, cv2.COLOR_HSV2BGR)[0, 0]
    return int(bgr[0]), int(bgr[1]), int(bgr[2])


def _draw_ground_truth(frame, objects: list[GroundTruthObject]) -> None:
    for item in objects:
        x1, y1, x2, y2 = (int(value) for value in item.bbox)
        color = (0, 220, 0)
        cv2.rectangle(frame, (x1, y1), (x2, y2), color, 1)
        cv2.putText(
            frame,
            f"GT {item.track_id}",
            (x1, max(18, y1 - 4)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.45,
            color,
            1,
            cv2.LINE_AA,
        )


def _draw_predictions(frame, objects: list[dict[str, Any]]) -> None:
    for item in objects:
        x1, y1, x2, y2 = (int(value) for value in item["bbox"])
        track_id = item["trackId"]
        confidence = item["confidence"]
        label = f"ID {track_id if track_id is not None else '?'} {item['className']} {confidence:.2f}"
        color = _track_color(track_id)
        cv2.rectangle(frame, (x1, y1), (x2, y2), color, 2)
        cv2.putText(
            frame,
            label,
            (x1, max(18, y1 - 5)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.48,
            color,
            2,
            cv2.LINE_AA,
        )


def process_sample_video(
    video_path: Path,
    output_dir: Path,
    ground_truth_path: Path | None = None,
    confidence_threshold: float = 0.4,
    image_size: int = 640,
    track_activation_threshold: float = 0.25,
    high_confidence_threshold: float = 0.6,
    lost_track_buffer: int = 60,
    evaluation_iou_threshold: float = 0.5,
    max_frames: int | None = None,
    display: bool = True,
    show_ground_truth: bool = True,
    device: str = "auto",
    model_weights_path: Path | None = None,
) -> dict[str, Any]:
    video_path = video_path.resolve()
    output_dir = output_dir.resolve()
    if not video_path.is_file():
        raise FileNotFoundError(f"Input video does not exist: {video_path}")
    if ground_truth_path is not None:
        ground_truth_path = ground_truth_path.resolve()
        if not ground_truth_path.is_file():
            raise FileNotFoundError(f"Ground-truth file does not exist: {ground_truth_path}")

    output_dir.mkdir(parents=True, exist_ok=True)
    output_video_path = output_dir / "annotated.mp4"
    detections_path = output_dir / "detections.jsonl"
    evaluation_path = output_dir / "evaluation.json"
    ground_truth = load_mot_ground_truth(str(ground_truth_path)) if ground_truth_path else {}
    evaluator = MotEvaluator(evaluation_iou_threshold) if ground_truth_path else None

    capture = cv2.VideoCapture(str(video_path))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open input video: {video_path}")

    width = int(capture.get(cv2.CAP_PROP_FRAME_WIDTH))
    height = int(capture.get(cv2.CAP_PROP_FRAME_HEIGHT))
    fps = capture.get(cv2.CAP_PROP_FPS)
    if fps <= 0:
        fps = 25.0

    writer = cv2.VideoWriter(
        str(output_video_path),
        cv2.VideoWriter_fourcc(*"mp4v"),
        fps,
        (width, height),
    )
    if not writer.isOpened():
        capture.release()
        raise RuntimeError(f"Could not create output video: {output_video_path}")

    detector = TorchvisionTrafficDetector(
        device=device,
        image_size=image_size,
        weights_path=model_weights_path,
    )
    tracker = TrafficByteTracker(
        frame_rate=fps,
        activation_threshold=track_activation_threshold,
        high_confidence_threshold=high_confidence_threshold,
        lost_track_buffer=lost_track_buffer,
    )
    frame_start_time = datetime.now(timezone.utc)
    frame_id = 0
    detected_by_class: Counter[str] = Counter()
    tracked_by_class: Counter[str] = Counter()
    untracked_by_class: Counter[str] = Counter()
    track_frames: Counter[int] = Counter()
    track_classes: dict[int, str] = {}
    inference_seconds = 0.0
    stopped_by_user = False

    try:
        with detections_path.open("w", encoding="utf-8") as detections_file:
            while max_frames is None or frame_id < max_frames:
                ok, frame = capture.read()
                if not ok:
                    break

                inference_start = time.perf_counter()
                detections = detector.detect(frame, confidence_threshold)
                timestamp_seconds = frame_id / fps
                tracked_objects = tracker.update(detections, frame, timestamp_seconds)
                inference_seconds += time.perf_counter() - inference_start

                frame_timestamp = frame_start_time + timedelta(seconds=timestamp_seconds)
                frame_gt = ground_truth.get(frame_id, [])
                if evaluator is not None:
                    # DEMO-CAM-06 is a vehicle tracking sample; its MOT labels do not
                    # include class names or pedestrian annotations.
                    vehicle_tracks = [
                        item
                        for item in tracked_objects
                        if item["trackId"] is not None and item["className"] != "person"
                    ]
                    evaluator.add_frame(frame_id, frame_gt, vehicle_tracks)

                if show_ground_truth and ground_truth_path is not None:
                    _draw_ground_truth(frame, frame_gt)
                _draw_predictions(frame, tracked_objects)
                writer.write(frame)

                detections_file.write(
                    json.dumps(
                        {
                            "sessionId": output_dir.name,
                            "frameId": frame_id,
                            "timestamp": frame_timestamp.isoformat().replace("+00:00", "Z"),
                            "rawDetections": [
                                {
                                    "classId": item.class_id,
                                    "className": item.class_name,
                                    "confidence": item.confidence,
                                    "bbox": item.bbox,
                                }
                                for item in detections
                            ],
                            "objects": tracked_objects,
                        },
                        separators=(",", ":"),
                    )
                    + "\n"
                )

                for item in tracked_objects:
                    detected_by_class[str(item["className"])] += 1
                    track_id = item["trackId"]
                    if track_id is not None:
                        tracked_by_class[str(item["className"])] += 1
                        track_frames[int(track_id)] += 1
                        track_classes[int(track_id)] = str(item["className"])
                    else:
                        untracked_by_class[str(item["className"])] += 1

                if display:
                    cv2.imshow("AI sample tracking | Q to stop", frame)
                    if cv2.waitKey(1) & 0xFF == ord("q"):
                        stopped_by_user = True
                        frame_id += 1
                        break

                frame_id += 1
                if frame_id % 30 == 0:
                    print(f"Processed {frame_id} frames", flush=True)
    finally:
        capture.release()
        writer.release()
        if display:
            cv2.destroyAllWindows()

    total_processing_seconds = inference_seconds
    summary: dict[str, Any] = {
        "inputVideo": str(video_path),
        "groundTruth": str(ground_truth_path) if ground_truth_path else None,
        "model": detector.model_name,
        "tracker": "ByteTrack",
        "configuration": {
            "confidenceThreshold": confidence_threshold,
            "imageSize": image_size,
            "trackActivationThreshold": track_activation_threshold,
            "highConfidenceThreshold": high_confidence_threshold,
            "lostTrackBuffer": lost_track_buffer,
            "evaluationIouThreshold": evaluation_iou_threshold,
        },
        "outputVideo": str(output_video_path),
        "detectionsJsonl": str(detections_path),
        "framesProcessed": frame_id,
        "sourceFps": fps,
        "inferenceDevice": str(detector.device),
        "inferenceFps": frame_id / total_processing_seconds if total_processing_seconds else 0.0,
        "inferenceSeconds": total_processing_seconds,
        "detectionObservationsByClass": dict(detected_by_class),
        "assignedTrackObservationsByClass": dict(tracked_by_class),
        "detectionsWithoutTrackIdByClass": dict(untracked_by_class),
        "uniqueTrackIds": len(track_frames),
        "tracks": [
            {"trackId": track_id, "className": track_classes[track_id], "visibleFrames": visible_frames}
            for track_id, visible_frames in sorted(track_frames.items())
        ],
        "stoppedByUser": stopped_by_user,
    }
    if evaluator is not None:
        summary["trackingEvaluation"] = evaluator.summary()
        summary["trackingEvaluation"]["scope"] = (
            "vehicle tracks only; VNTraffic ground truth has no class labels"
        )

    evaluation_path.write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return summary
