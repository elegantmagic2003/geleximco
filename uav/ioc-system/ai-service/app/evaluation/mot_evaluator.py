from collections import defaultdict
from dataclasses import dataclass

import numpy as np
from scipy.optimize import linear_sum_assignment


@dataclass(frozen=True)
class GroundTruthObject:
    track_id: int
    bbox: tuple[float, float, float, float]


def load_mot_ground_truth(path: str) -> dict[int, list[GroundTruthObject]]:
    frames: dict[int, list[GroundTruthObject]] = defaultdict(list)
    with open(path, "r", encoding="utf-8-sig") as file:
        for line_number, line in enumerate(file, start=1):
            if not line.strip():
                continue
            values = [item.strip() for item in line.split(",")]
            if len(values) < 6:
                raise ValueError(f"Invalid MOT annotation at {path}:{line_number}")

            frame_id = int(float(values[0]))
            track_id = int(float(values[1]))
            x, y, width, height = (float(value) for value in values[2:6])
            if track_id < 0 or width <= 0 or height <= 0:
                continue

            frames[frame_id].append(
                GroundTruthObject(
                    track_id=track_id,
                    bbox=(x, y, x + width, y + height),
                )
            )
    return dict(frames)


def _iou_matrix(
    first: list[tuple[float, float, float, float]],
    second: list[tuple[float, float, float, float]],
) -> np.ndarray:
    if not first or not second:
        return np.zeros((len(first), len(second)), dtype=np.float32)

    first_boxes = np.asarray(first, dtype=np.float32)
    second_boxes = np.asarray(second, dtype=np.float32)
    left_top = np.maximum(first_boxes[:, None, :2], second_boxes[None, :, :2])
    right_bottom = np.minimum(first_boxes[:, None, 2:], second_boxes[None, :, 2:])
    intersection_size = np.maximum(right_bottom - left_top, 0)
    intersection = intersection_size[..., 0] * intersection_size[..., 1]
    first_area = np.maximum(first_boxes[:, 2] - first_boxes[:, 0], 0) * np.maximum(
        first_boxes[:, 3] - first_boxes[:, 1], 0
    )
    second_area = np.maximum(second_boxes[:, 2] - second_boxes[:, 0], 0) * np.maximum(
        second_boxes[:, 3] - second_boxes[:, 1], 0
    )
    union = first_area[:, None] + second_area[None, :] - intersection
    return intersection / np.maximum(union, 1e-8)


class MotEvaluator:
    def __init__(self, iou_threshold: float = 0.5) -> None:
        self.iou_threshold = iou_threshold
        self.frames_evaluated = 0
        self.ground_truth_detections = 0
        self.predicted_detections = 0
        self.true_positives = 0
        self.false_positives = 0
        self.false_negatives = 0
        self.id_switches = 0
        self.last_prediction_by_ground_truth: dict[int, tuple[int, str]] = {}
        self.identity_cooccurrence: dict[tuple[int, str], int] = defaultdict(int)

    def add_frame(
        self,
        frame_id: int,
        ground_truth: list[GroundTruthObject],
        predictions: list[dict[str, object]],
    ) -> None:
        self.frames_evaluated += 1
        self.ground_truth_detections += len(ground_truth)
        self.predicted_detections += len(predictions)

        ious = _iou_matrix(
            [item.bbox for item in ground_truth],
            [tuple(float(value) for value in item["bbox"]) for item in predictions],
        )
        matched_ground_truth: set[int] = set()
        matched_predictions: set[int] = set()

        if ious.size:
            gt_indices, prediction_indices = linear_sum_assignment(1.0 - ious)
            for gt_index, prediction_index in zip(gt_indices, prediction_indices):
                if ious[gt_index, prediction_index] < self.iou_threshold:
                    continue
                matched_ground_truth.add(int(gt_index))
                matched_predictions.add(int(prediction_index))

                predicted_id_value = predictions[int(prediction_index)].get("trackId")
                if predicted_id_value is None:
                    continue
                ground_truth_id = ground_truth[int(gt_index)].track_id
                predicted_id = str(int(predicted_id_value))
                previous = self.last_prediction_by_ground_truth.get(ground_truth_id)
                if previous is not None and previous[1] != predicted_id:
                    self.id_switches += 1
                self.last_prediction_by_ground_truth[ground_truth_id] = (frame_id, predicted_id)
                self.identity_cooccurrence[(ground_truth_id, predicted_id)] += 1

        self.true_positives += len(matched_ground_truth)
        self.false_negatives += len(ground_truth) - len(matched_ground_truth)
        self.false_positives += len(predictions) - len(matched_predictions)

    def summary(self) -> dict[str, float | int | None]:
        gt_count = self.ground_truth_detections
        id_true_positives = 0
        gt_ids = sorted({key[0] for key in self.identity_cooccurrence})
        predicted_ids = sorted({key[1] for key in self.identity_cooccurrence})
        if gt_ids and predicted_ids:
            counts = np.zeros((len(gt_ids), len(predicted_ids)), dtype=np.float64)
            gt_index = {track_id: index for index, track_id in enumerate(gt_ids)}
            prediction_index = {track_id: index for index, track_id in enumerate(predicted_ids)}
            for (ground_truth_id, predicted_id), count in self.identity_cooccurrence.items():
                counts[gt_index[ground_truth_id], prediction_index[predicted_id]] = count
            rows, columns = linear_sum_assignment(-counts)
            id_true_positives = int(counts[rows, columns].sum())

        id_false_positives = self.predicted_detections - id_true_positives
        id_false_negatives = gt_count - id_true_positives
        idf1_denominator = 2 * id_true_positives + id_false_positives + id_false_negatives
        mota = (
            1.0
            - (self.false_negatives + self.false_positives + self.id_switches) / gt_count
            if gt_count
            else None
        )
        idf1 = 2 * id_true_positives / idf1_denominator if idf1_denominator else None

        return {
            "framesEvaluated": self.frames_evaluated,
            "groundTruthDetections": gt_count,
            "predictedDetections": self.predicted_detections,
            "truePositives": self.true_positives,
            "falsePositives": self.false_positives,
            "falseNegatives": self.false_negatives,
            "identitySwitches": self.id_switches,
            "mota": mota,
            "idf1": idf1,
            "iouThreshold": self.iou_threshold,
        }
