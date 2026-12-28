import argparse
import csv
import json
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
from scipy.optimize import linear_sum_assignment


ROOT = Path(__file__).resolve().parents[2]
CLASSES = ("car", "motorcycle", "bus", "truck")


def iou_matrix(first: list[tuple[float, ...]], second: list[tuple[float, ...]]) -> np.ndarray:
    if not first or not second:
        return np.zeros((len(first), len(second)), dtype=np.float32)
    a = np.asarray(first, dtype=np.float32)
    b = np.asarray(second, dtype=np.float32)
    lt = np.maximum(a[:, None, :2], b[None, :, :2])
    rb = np.minimum(a[:, None, 2:], b[None, :, 2:])
    size = np.maximum(rb - lt, 0)
    intersection = size[..., 0] * size[..., 1]
    area_a = (a[:, 2] - a[:, 0]) * (a[:, 3] - a[:, 1])
    area_b = (b[:, 2] - b[:, 0]) * (b[:, 3] - b[:, 1])
    return intersection / np.maximum(area_a[:, None] + area_b[None, :] - intersection, 1e-8)


def load_labels(path: Path) -> dict[int, str]:
    with path.open(newline="", encoding="utf-8-sig") as file:
        return {int(row["track_id"]): row["class_name"].strip() for row in csv.DictReader(file)}


def main() -> None:
    parser = argparse.ArgumentParser(description="Class-aware detection evaluation for the labeled VNTraffic sample.")
    parser.add_argument("--video-annotations", type=Path, default=ROOT / "infrastructure/media/demo/annotations/DEMO-CAM-06/VNTraffic_GroundTruth.txt")
    parser.add_argument("--classes", type=Path, default=ROOT / "ai-service/data/vntraffic_track_classes.csv")
    parser.add_argument("--detections", type=Path, required=True, help="detections.jsonl containing rawDetections")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--iou", type=float, default=0.5)
    args = parser.parse_args()

    labels = load_labels(args.classes)
    gt_by_frame: dict[int, list[tuple[str, tuple[float, float, float, float]]]] = defaultdict(list)
    for line_number, line in enumerate(args.video_annotations.read_text(encoding="utf-8-sig").splitlines(), 1):
        if not line.strip():
            continue
        values = [float(value) for value in line.split(",")]
        frame_id, track_id = int(values[0]), int(values[1])
        class_name = labels.get(track_id, "")
        if class_name not in CLASSES:
            continue
        x, y, width, height = values[2:6]
        gt_by_frame[frame_id].append((class_name, (x, y, x + width, y + height)))

    totals = {name: Counter() for name in CLASSES}
    evaluated_frames = set()
    class_confusion: Counter[str] = Counter()
    detection_file = args.detections.open(encoding="utf-8")
    try:
        for line in detection_file:
            if not line.strip():
                continue
            record = json.loads(line)
            frame_id = int(record["frameId"])
            if "rawDetections" not in record:
                raise ValueError("Input is missing rawDetections; rerun the video with the updated AI service.")
            evaluated_frames.add(frame_id)
            raw = [item for item in record["rawDetections"] if item["className"] in CLASSES]
            gt = gt_by_frame.get(frame_id, [])
            geometry_ious = iou_matrix([box for _, box in gt], [tuple(item["bbox"]) for item in raw])
            if geometry_ious.size:
                rows, cols = linear_sum_assignment(1.0 - geometry_ious)
                for row, col in zip(rows, cols):
                    if geometry_ious[row, col] >= args.iou:
                        class_confusion[f"{gt[row][0]}->{raw[col]['className']}"] += 1
            for class_name in CLASSES:
                class_gt = [box for label, box in gt if label == class_name]
                class_det = [item for item in raw if item["className"] == class_name]
                ious = iou_matrix(class_gt, [tuple(item["bbox"]) for item in class_det])
                matches = 0
                if ious.size:
                    rows, cols = linear_sum_assignment(1.0 - ious)
                    matches = sum(1 for row, col in zip(rows, cols) if ious[row, col] >= args.iou)
                totals[class_name]["gt"] += len(class_gt)
                totals[class_name]["predictions"] += len(class_det)
                totals[class_name]["tp"] += matches
                totals[class_name]["fn"] += len(class_gt) - matches
                totals[class_name]["fp"] += len(class_det) - matches
    finally:
        detection_file.close()

    summary = {"iouThreshold": args.iou, "confidenceThreshold": 0.4, "framesEvaluated": len(evaluated_frames), "excludedUncertainTracks": sorted(track_id for track_id, label in labels.items() if label == "uncertain"), "perClass": {}}
    combined = Counter()
    for class_name, counts in totals.items():
        combined.update(counts)
        precision = counts["tp"] / (counts["tp"] + counts["fp"]) if counts["tp"] + counts["fp"] else 0.0
        recall = counts["tp"] / counts["gt"] if counts["gt"] else 0.0
        summary["perClass"][class_name] = {**counts, "precision": precision, "recall": recall}
    summary["overall"] = {
        **combined,
        "precision": combined["tp"] / (combined["tp"] + combined["fp"]) if combined["tp"] + combined["fp"] else 0.0,
        "recall": combined["tp"] / combined["gt"] if combined["gt"] else 0.0,
    }
    summary["matchedClassConfusion"] = dict(sorted(class_confusion.items()))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary, indent=2))


if __name__ == "__main__":
    main()
