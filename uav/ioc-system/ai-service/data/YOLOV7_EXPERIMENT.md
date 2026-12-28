# YOLOv7 detector experiment

This branch tests the official WongKinYiu YOLOv7 implementation against the existing TorchVision detector. It uses the same grouped UAV training, validation, and test split, with four classes: `car`, `motorcycle`, `bus`, and `truck`.

The upstream repository is GPL-3.0. It has no paid license fee, but distribution of software derived from it can carry GPL source-sharing obligations. Keep this experiment separate from the IOC product until its licensing implications are reviewed. YOLO11 was not chosen because Ultralytics lists AGPL-3.0 as the default and requires an Enterprise license for a closed-source project.

## Setup and training

Run these commands from `ai-service` in PowerShell:

```powershell
tools\setup_yolov7.ps1
.venv\Scripts\python.exe tools\prepare_yolov7_dataset.py
.venv\Scripts\python.exe tools\yolov7_compat.py train `
  --weights outputs\vendor\yolov7\yolov7.pt `
  --cfg outputs\vendor\yolov7\cfg\training\yolov7.yaml `
  --data outputs\datasets\UAV-Vehicle-Images-v6-yolov7\uav_vehicles.yaml `
  --hyp outputs\vendor\yolov7\data\hyp.scratch.p5.yaml `
  --epochs 10 --batch-size 4 --img-size 960 960 --device 0 --workers 0 `
  --image-weights --project outputs\yolov7-benchmark\train --name uav-grouped-v1
```

The converter ignores target-view pseudo-label images and uses the existing source-grouped UAV dataset. It writes a YOLO format copy under the ignored `outputs/datasets` directory.

Evaluate the best checkpoint on the held-out test split at confidence `0.4` and IoU `0.5`:

```powershell
.venv\Scripts\python.exe tools\yolov7_compat.py test `
  --data outputs\datasets\UAV-Vehicle-Images-v6-yolov7\uav_vehicles.yaml `
  --img-size 960 --batch-size 4 --conf-thres 0.4 --iou-thres 0.5 `
  --device 0 --weights outputs\yolov7-benchmark\train\uav-grouped-v1\weights\best.pt `
  --task test --project outputs\yolov7-benchmark\eval --name grouped-best-conf04 --exist-ok --verbose
```

## Inference on the sample video

```powershell
.venv\Scripts\python.exe tools\yolov7_compat.py detect `
  --weights outputs\yolov7-benchmark\train\uav-grouped-v1\weights\best.pt `
  --source ..\infrastructure\media\demo\originals\highway-aerial-pexels-29538590.mp4 `
  --img-size 960 --conf-thres 0.4 --classes 0 1 2 3 `
  --save-txt --save-conf --project outputs\yolov7-benchmark\video --name target-view
```

The fine-tuned checkpoint uses the dataset's four class IDs: car `0`, motorcycle `1`, bus `2`, and truck `3`. These are not the original COCO class IDs.

## First benchmark result

Training completed for 10 epochs. The best checkpoint is `outputs/yolov7-benchmark/train/uav-grouped-v1/weights/best.pt`.

The test split contains 324 images and 1,432 labeled vehicles. With confidence `0.4` and matching IoU `0.5`, YOLOv7 achieved precision `0.633`, recall `0.809`, mAP@0.5 `0.679`, and mAP@0.5:0.95 `0.390`. The existing Faster R-CNN grouped report on the same split and threshold reports precision `0.590` and recall `0.884`. YOLOv7 reduced false detections but missed more labeled vehicles; this is a precision/recall tradeoff, not an overall win.

Per-class test results at confidence `0.4`:

| Class | YOLOv7 precision | YOLOv7 recall | Faster R-CNN precision | Faster R-CNN recall |
| --- | ---: | ---: | ---: | ---: |
| Car | 0.653 | 0.905 | 0.603 | 0.930 |
| Motorcycle | 0.793 | 0.818 | 0.576 | 0.576 |
| Bus | 0.545 | 0.731 | 0.867 | 0.500 |
| Truck | 0.542 | 0.782 | 0.489 | 0.702 |

The sample-video render is `outputs/yolov7-benchmark/video/uav-grouped-v1/highway-aerial-pexels-29538590.mp4`; per-frame YOLO labels are in its sibling `labels` folder. This 461-frame video render has 3,489 detections at confidence `0.4` (3,360 car, 66 motorcycle, 0 bus, 63 truck). A visual spot check found that YOLOv7 still produces occasional false boxes on road markings and misses some vehicles. The sample video has no ground-truth labels, so its detection count is not an accuracy metric.

## Target-view data comparison

The previous Faster R-CNN target-view v1 report used 1,537 unique training images: the 1,521 grouped source images plus 16 `targetview_` frames. It sampled those 16 frames with weight `12`. The hard-negative v2 stage added no new images; it oversampled source-training images that its detector had falsely detected.

To test the target-view data with YOLOv7, convert the same grouped data while including and repeating target-view frames:

```powershell
.venv\Scripts\python.exe tools\prepare_yolov7_dataset.py `
  --destination outputs\datasets\UAV-Vehicle-Images-v6-yolov7-targetview-v1 `
  --include-targetview --targetview-repeat 12
```

The final controlled runs use COCO initialization, 800px, batch size 4, and 4 epochs. Both use the same 324-image test split and confidence `0.4` / IoU `0.5`:

| Training data | Precision | Recall | mAP@0.5 | mAP@0.5:0.95 |
| --- | ---: | ---: | ---: | ---: |
| 1,521 source images | 0.580 | 0.596 | 0.446 | 0.231 |
| Source images + 16 target-view frames repeated 12x | 0.507 | 0.693 | 0.474 | 0.262 |

Target-view data raised recall by 9.7 percentage points and mAP@0.5 by 2.8 points, while lowering precision by 7.3 points. It found more vehicles but also produced more false detections. This small gain does not resolve the false-positive issue. The target-view frames come from the sample video, so that full video is not a held-out evaluation after this training; the test split remains separate.

For context, raw COCO-pretrained YOLOv7 evaluated at 800px on the same test split (with vehicle labels mapped to COCO IDs) scored precision `0.334`, recall `0.139`, mAP@0.5 `0.092`, and mAP@0.5:0.95 `0.026`. The earlier source-only YOLOv7 run trained for 10 epochs at 960px scored precision `0.633`, recall `0.809`, and mAP@0.5 `0.679`. So the 4-epoch target-view model is substantially above COCO pretraining, but below the longer 10-epoch fine-tune.

The controlled target-view checkpoint is `outputs/yolov7-benchmark/train/uav-targetview-v1-weight12-800-e4/weights/best.pt`. The source-only control is `outputs/yolov7-benchmark/train/uav-grouped-800-e4-control/weights/best.pt`.
