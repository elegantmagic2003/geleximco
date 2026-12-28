from dataclasses import dataclass
from pathlib import Path

import cv2
import torch
from torchvision.models.detection import (
    FasterRCNN_MobileNet_V3_Large_FPN_Weights,
    fasterrcnn_mobilenet_v3_large_fpn,
)
from torchvision.transforms.functional import to_tensor


TRAFFIC_CLASSES = {"person", "car", "motorcycle", "bus", "truck"}


@dataclass(frozen=True)
class Detection:
    bbox: tuple[float, float, float, float]
    class_id: int
    class_name: str
    confidence: float


class TorchvisionTrafficDetector:
    def __init__(
        self,
        device: str = "auto",
        image_size: int = 640,
        weights_path: Path | None = None,
    ) -> None:
        if device == "auto":
            device = "cuda" if torch.cuda.is_available() else "cpu"
        if device == "cuda" and not torch.cuda.is_available():
            raise RuntimeError("CUDA was requested but PyTorch cannot access a CUDA device.")

        self.device = torch.device(device)
        self.weights = FasterRCNN_MobileNet_V3_Large_FPN_Weights.DEFAULT
        self.labels = self.weights.meta["categories"]
        self.model = fasterrcnn_mobilenet_v3_large_fpn(
            weights=self.weights,
            min_size=image_size,
            max_size=image_size * 2,
        )
        self.model_name = "torchvision/fasterrcnn_mobilenet_v3_large_fpn:COCO_V1"
        if weights_path is not None:
            checkpoint = torch.load(weights_path, map_location="cpu", weights_only=True)
            self.model.load_state_dict(checkpoint["model_state_dict"])
            self.model_name = (
                "torchvision/fasterrcnn_mobilenet_v3_large_fpn:COCO_V1+UAV-finetune"
            )
        self.model.to(self.device).eval()

    def detect(self, frame_bgr, confidence_threshold: float = 0.15) -> list[Detection]:
        frame_rgb = cv2.cvtColor(frame_bgr, cv2.COLOR_BGR2RGB)
        image = to_tensor(frame_rgb).to(self.device)

        with torch.inference_mode():
            result = self.model([image])[0]

        boxes = result["boxes"].detach().cpu().tolist()
        labels = result["labels"].detach().cpu().tolist()
        scores = result["scores"].detach().cpu().tolist()
        detections: list[Detection] = []

        for box, class_id, confidence in zip(boxes, labels, scores):
            class_name = self.labels[class_id]
            if class_name not in TRAFFIC_CLASSES or confidence < confidence_threshold:
                continue
            detections.append(
                Detection(
                    bbox=tuple(float(value) for value in box),
                    class_id=int(class_id),
                    class_name=class_name,
                    confidence=float(confidence),
                )
            )

        return detections
