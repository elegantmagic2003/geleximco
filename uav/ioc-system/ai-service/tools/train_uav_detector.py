import argparse
import json
import random
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

import cv2
import numpy as np
import torch
from scipy.optimize import linear_sum_assignment
from torch.utils.data import DataLoader, Dataset, WeightedRandomSampler
from torchvision.models.detection import (
    FasterRCNN_MobileNet_V3_Large_FPN_Weights,
    fasterrcnn_mobilenet_v3_large_fpn,
)
from torchvision.transforms.functional import to_tensor


ROOT = Path(__file__).resolve().parents[1]
DATASET_ROOT = ROOT / "outputs/datasets/UAV-Vehicle-Images-v6-grouped"
DEFAULT_OUTPUT = ROOT / "outputs/models/fasterrcnn-uav-vehicles-grouped.pt"
COCO_LABEL_IDS = {"car": 3, "motorcycle": 4, "bus": 6, "truck": 8}
SOURCE_CLASS_MAP = {"car": "car", "taxi": "car", "motorcycle": "motorcycle", "bus": "bus", "truck": "truck"}
TRAFFIC_CLASSES = tuple(COCO_LABEL_IDS)


class VocVehicleDataset(Dataset):
    def __init__(self, split_dir: Path, exclude_prefix: str | None = None) -> None:
        self.split_dir = split_dir
        self.image_paths = sorted(
            path
            for path in split_dir.glob("*.jpg")
            if exclude_prefix is None or not path.name.startswith(exclude_prefix)
        )
        if not self.image_paths:
            raise FileNotFoundError(f"No JPG images found in {split_dir}")

    def __len__(self) -> int:
        return len(self.image_paths)

    def __getitem__(self, index: int):
        image_path = self.image_paths[index]
        frame = cv2.imread(str(image_path), cv2.IMREAD_COLOR)
        if frame is None:
            raise RuntimeError(f"Could not read {image_path}")
        image = to_tensor(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
        height, width = frame.shape[:2]
        root = ET.parse(image_path.with_suffix(".xml")).getroot()
        boxes: list[list[float]] = []
        labels: list[int] = []

        for obj in root.findall("object"):
            source_name = (obj.findtext("name") or "").strip().lower()
            class_name = SOURCE_CLASS_MAP.get(source_name)
            if class_name is None:
                continue
            box = obj.find("bndbox")
            if box is None:
                continue
            x1 = max(0.0, min(float(width), float(box.findtext("xmin", "0"))))
            y1 = max(0.0, min(float(height), float(box.findtext("ymin", "0"))))
            x2 = max(0.0, min(float(width), float(box.findtext("xmax", "0"))))
            y2 = max(0.0, min(float(height), float(box.findtext("ymax", "0"))))
            if x2 <= x1 or y2 <= y1:
                continue
            boxes.append([x1, y1, x2, y2])
            labels.append(COCO_LABEL_IDS[class_name])

        target = {
            "boxes": torch.as_tensor(boxes, dtype=torch.float32).reshape(-1, 4),
            "labels": torch.as_tensor(labels, dtype=torch.int64),
            "image_id": torch.tensor([index], dtype=torch.int64),
            "area": torch.as_tensor(
                [(box[2] - box[0]) * (box[3] - box[1]) for box in boxes], dtype=torch.float32
            ),
            "iscrowd": torch.zeros((len(boxes),), dtype=torch.int64),
        }
        return image, target


def collate_fn(batch):
    return tuple(zip(*batch))


def create_model(image_size: int, device: torch.device):
    weights = FasterRCNN_MobileNet_V3_Large_FPN_Weights.DEFAULT
    model = fasterrcnn_mobilenet_v3_large_fpn(
        weights=weights,
        min_size=image_size,
        max_size=image_size * 2,
    )
    return model.to(device), weights


def evaluate(model, dataset: Dataset, device: torch.device, confidence: float, iou_threshold: float):
    totals = {name: Counter() for name in TRAFFIC_CLASSES}
    model.eval()
    with torch.inference_mode():
        for image, target in dataset:
            result = model([image.to(device)])[0]
            gt_boxes = target["boxes"].numpy()
            gt_labels = target["labels"].numpy()
            pred_boxes = result["boxes"].detach().cpu().numpy()
            pred_labels = result["labels"].detach().cpu().numpy()
            pred_scores = result["scores"].detach().cpu().numpy()
            eligible = np.isin(pred_labels, list(COCO_LABEL_IDS.values())) & (pred_scores >= confidence)

            for class_name, class_id in COCO_LABEL_IDS.items():
                gt = gt_boxes[gt_labels == class_id]
                pred = pred_boxes[eligible & (pred_labels == class_id)]
                ious = np.zeros((len(gt), len(pred)), dtype=np.float32)
                if len(gt) and len(pred):
                    top_left = np.maximum(gt[:, None, :2], pred[None, :, :2])
                    bottom_right = np.minimum(gt[:, None, 2:], pred[None, :, 2:])
                    intersection_size = np.maximum(bottom_right - top_left, 0)
                    intersection = intersection_size[..., 0] * intersection_size[..., 1]
                    area_gt = (gt[:, 2] - gt[:, 0]) * (gt[:, 3] - gt[:, 1])
                    area_pred = (pred[:, 2] - pred[:, 0]) * (pred[:, 3] - pred[:, 1])
                    ious = intersection / np.maximum(
                        area_gt[:, None] + area_pred[None, :] - intersection, 1e-8
                    )
                matches = 0
                if ious.size:
                    rows, cols = linear_sum_assignment(1.0 - ious)
                    matches = sum(1 for row, col in zip(rows, cols) if ious[row, col] >= iou_threshold)
                totals[class_name]["gt"] += len(gt)
                totals[class_name]["predictions"] += len(pred)
                totals[class_name]["tp"] += matches
                totals[class_name]["fn"] += len(gt) - matches
                totals[class_name]["fp"] += len(pred) - matches

    combined = Counter()
    metrics = {}
    for class_name, counts in totals.items():
        combined.update(counts)
        precision = counts["tp"] / (counts["tp"] + counts["fp"]) if counts["tp"] + counts["fp"] else 0.0
        recall = counts["tp"] / counts["gt"] if counts["gt"] else 0.0
        metrics[class_name] = {**counts, "precision": precision, "recall": recall}
    metrics["overall"] = {
        **combined,
        "precision": combined["tp"] / (combined["tp"] + combined["fp"])
        if combined["tp"] + combined["fp"]
        else 0.0,
        "recall": combined["tp"] / combined["gt"] if combined["gt"] else 0.0,
    }
    return metrics


def count_hard_false_positives(
    model,
    dataset: Dataset,
    device: torch.device,
    confidence: float,
    iou_threshold: float,
) -> list[int]:
    """Count unmatched vehicle predictions per training image for hard-negative sampling."""
    false_positive_counts: list[int] = []
    model.eval()
    with torch.inference_mode():
        for image, target in dataset:
            result = model([image.to(device)])[0]
            gt_boxes = target["boxes"].numpy()
            gt_labels = target["labels"].numpy()
            pred_boxes = result["boxes"].detach().cpu().numpy()
            pred_labels = result["labels"].detach().cpu().numpy()
            pred_scores = result["scores"].detach().cpu().numpy()
            eligible = np.isin(pred_labels, list(COCO_LABEL_IDS.values())) & (pred_scores >= confidence)
            false_positives = 0

            for class_id in COCO_LABEL_IDS.values():
                gt = gt_boxes[gt_labels == class_id]
                pred = pred_boxes[eligible & (pred_labels == class_id)]
                ious = np.zeros((len(gt), len(pred)), dtype=np.float32)
                if len(gt) and len(pred):
                    top_left = np.maximum(gt[:, None, :2], pred[None, :, :2])
                    bottom_right = np.minimum(gt[:, None, 2:], pred[None, :, 2:])
                    intersection_size = np.maximum(bottom_right - top_left, 0)
                    intersection = intersection_size[..., 0] * intersection_size[..., 1]
                    area_gt = (gt[:, 2] - gt[:, 0]) * (gt[:, 3] - gt[:, 1])
                    area_pred = (pred[:, 2] - pred[:, 0]) * (pred[:, 3] - pred[:, 1])
                    ious = intersection / np.maximum(
                        area_gt[:, None] + area_pred[None, :] - intersection, 1e-8
                    )
                matches = 0
                if ious.size:
                    rows, cols = linear_sum_assignment(1.0 - ious)
                    matches = sum(
                        1 for row, col in zip(rows, cols) if ious[row, col] >= iou_threshold
                    )
                false_positives += len(pred) - matches
            false_positive_counts.append(false_positives)
    return false_positive_counts


def main() -> None:
    parser = argparse.ArgumentParser(description="Fine-tune TorchVision Faster R-CNN on UAV road-vehicle images.")
    parser.add_argument("--dataset", type=Path, default=DATASET_ROOT)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--epochs", type=int, default=6)
    parser.add_argument("--batch-size", type=int, default=2)
    parser.add_argument("--image-size", type=int, default=800)
    parser.add_argument("--learning-rate", type=float, default=0.0025)
    parser.add_argument("--confidence", type=float, default=0.4)
    parser.add_argument("--iou", type=float, default=0.5)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--resume-from", type=Path)
    parser.add_argument(
        "--target-prefix",
        default="targetview_",
        help="Filename prefix for target-view samples that should be oversampled.",
    )
    parser.add_argument("--target-sample-weight", type=float, default=12.0)
    parser.add_argument("--exclude-train-prefix")
    parser.add_argument("--hard-negative-weight", type=float, default=0.0)
    parser.add_argument("--hard-negative-max-fp", type=int, default=12)
    args = parser.parse_args()

    random.seed(args.seed)
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    if torch.cuda.is_available():
        torch.cuda.manual_seed_all(args.seed)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    train_data = VocVehicleDataset(args.dataset / "train", exclude_prefix=args.exclude_train_prefix)
    valid_data = VocVehicleDataset(args.dataset / "valid")
    test_data = VocVehicleDataset(args.dataset / "test")
    model, weights = create_model(args.image_size, device)
    if args.resume_from is not None:
        checkpoint = torch.load(args.resume_from, map_location="cpu", weights_only=True)
        model.load_state_dict(checkpoint["model_state_dict"])
        print(f"Resumed detector weights from {args.resume_from}", flush=True)
    hard_false_positives = [0] * len(train_data)
    if args.hard_negative_weight > 0:
        print("Mining hard negatives from labeled training images", flush=True)
        hard_false_positives = count_hard_false_positives(
            model, train_data, device, args.confidence, args.iou
        )
        print(
            f"Hard-negative images: {sum(count > 0 for count in hard_false_positives)}/{len(train_data)}; "
            f"unmatched detections={sum(hard_false_positives)}",
            flush=True,
        )
    sample_weights = [
        (args.target_sample_weight if path.name.startswith(args.target_prefix) else 1.0)
        + args.hard_negative_weight * min(hard_false_positives[index], args.hard_negative_max_fp)
        for index, path in enumerate(train_data.image_paths)
    ]
    sampler = WeightedRandomSampler(
        sample_weights,
        num_samples=len(train_data),
        replacement=True,
        generator=torch.Generator().manual_seed(args.seed),
    )
    train_loader = DataLoader(
        train_data,
        batch_size=args.batch_size,
        sampler=sampler,
        num_workers=0,
        pin_memory=device.type == "cuda",
        collate_fn=collate_fn,
    )
    evaluation_label = "COCO_V1 baseline" if args.resume_from is None else "starting checkpoint"
    print(f"Evaluating {evaluation_label} on held-out splits", flush=True)
    baseline_validation_metrics = evaluate(model, valid_data, device, args.confidence, args.iou)
    baseline_test_metrics = evaluate(model, test_data, device, args.confidence, args.iou)
    optimizer = torch.optim.SGD(
        [parameter for parameter in model.parameters() if parameter.requires_grad],
        lr=args.learning_rate,
        momentum=0.9,
        weight_decay=0.0005,
    )
    scheduler = torch.optim.lr_scheduler.MultiStepLR(
        optimizer,
        milestones=[max(1, args.epochs * 2 // 3)],
        gamma=0.2,
    )

    history = []
    training_arguments = {
        key: str(value) if isinstance(value, Path) else value
        for key, value in vars(args).items()
    }
    for epoch in range(1, args.epochs + 1):
        model.train()
        total_loss = 0.0
        for batch_index, (images, targets) in enumerate(train_loader, start=1):
            images = [image.to(device, non_blocking=True) for image in images]
            targets = [
                {key: value.to(device, non_blocking=True) for key, value in target.items()}
                for target in targets
            ]
            loss_dict = model(images, targets)
            loss = sum(loss_dict.values())
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), max_norm=10.0)
            optimizer.step()
            total_loss += float(loss.detach().cpu())
            if batch_index % 100 == 0 or batch_index == len(train_loader):
                print(
                    f"epoch {epoch}/{args.epochs} batch {batch_index}/{len(train_loader)} "
                    f"loss={float(loss.detach().cpu()):.4f}",
                    flush=True,
                )
        scheduler.step()
        epoch_loss = total_loss / max(1, len(train_loader))
        history.append({"epoch": epoch, "meanTrainingLoss": epoch_loss})
        print(f"epoch {epoch} complete mean_loss={epoch_loss:.4f}", flush=True)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        torch.save(
            {
                "model_state_dict": model.state_dict(),
                "model": "torchvision/fasterrcnn_mobilenet_v3_large_fpn",
                "pretrainedWeights": "COCO_V1",
                "initialCheckpoint": str(args.resume_from.resolve()) if args.resume_from else None,
                "classes": list(TRAFFIC_CLASSES),
                "sourceClassMap": SOURCE_CLASS_MAP,
                "cocoLabelIds": COCO_LABEL_IDS,
                "imageSize": args.image_size,
                "epoch": epoch,
                "dataset": "UAV Images of Road Vehicles, Zenodo 7401615, CC BY 4.0",
                "trainingArguments": training_arguments,
                "history": history,
            },
            args.output,
        )

    validation_metrics = evaluate(model, valid_data, device, args.confidence, args.iou)
    test_metrics = evaluate(model, test_data, device, args.confidence, args.iou)
    report = {
        "model": "torchvision/fasterrcnn_mobilenet_v3_large_fpn",
        "pretrainedWeights": "COCO_V1",
        "initialCheckpoint": str(args.resume_from.resolve()) if args.resume_from else None,
        "excludedTrainingPrefix": args.exclude_train_prefix,
        "hardNegativeWeight": args.hard_negative_weight,
        "dataset": "UAV Images of Road Vehicles, Zenodo 7401615, CC BY 4.0",
        "trainingImages": len(train_data),
        "validationImages": len(valid_data),
        "testImages": len(test_data),
        "configuration": {
            "epochs": args.epochs,
            "batchSize": args.batch_size,
            "imageSize": args.image_size,
            "learningRate": args.learning_rate,
        "targetSampleWeight": args.target_sample_weight,
            "confidenceThreshold": args.confidence,
            "iouThreshold": args.iou,
            "device": str(device),
        },
        "history": history,
        "baselineValidation": baseline_validation_metrics,
        "baselineTest": baseline_test_metrics,
        "validation": validation_metrics,
        "test": test_metrics,
        "checkpoint": str(args.output.resolve()),
    }
    report_path = args.output.with_suffix(".report.json")
    report_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2), flush=True)


if __name__ == "__main__":
    main()
