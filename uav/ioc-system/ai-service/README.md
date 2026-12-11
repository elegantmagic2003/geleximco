# AI Service

Python environment is isolated in `.venv` and is not committed to Git.

## Activate the environment

From the repository root in PowerShell:

```powershell
.\ai-service\.venv\Scripts\Activate.ps1
```

After activation, use `python` and `python -m pip` normally. In a new terminal,
activate the environment again. To leave it, run `deactivate`.

## Recreate dependencies

Use Python 3.14 on Windows for the current setup:

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
python -m pip install -r requirements.txt
python -m pip install torch torchvision --index-url https://download.pytorch.org/whl/cu130
```

The PyTorch command installs the CUDA 13.0 build. If CUDA is unavailable on a
different machine, install the CPU build from the official PyTorch selector.

## Process the labeled sample video

The default input is `infrastructure/media/demo/originals/VNTraffic_Original-video.mp4`.
The default ground truth is the matching MOT-format file at
`infrastructure/media/demo/annotations/DEMO-CAM-06/VNTraffic_GroundTruth.txt`.
This is a tracking evaluation workflow; it does not train or fine-tune model weights.

From the `ai-service` directory:

```powershell
python -m app.cli
```

The command opens an annotated preview. Press `q` to stop early. It writes:

- `outputs/vntraffic-tracking/annotated.mp4`: prediction boxes and IDs, with ground truth in green.
- `outputs/vntraffic-tracking/detections.jsonl`: one JSON metadata record per processed frame.
- `outputs/vntraffic-tracking/evaluation.json`: detection and identity metrics against the ground truth.

The VNTraffic text labels have no class IDs, so evaluation compares vehicle tracks
only (person predictions are excluded from these metrics). It is an evaluation
sample, not detector-training data.

Run a short headless check with:

```powershell
python -m app.cli --max-frames 60 --no-display
```

To choose another source video, set `--video` and, when available, its matching
MOT-format labels with `--ground-truth`. Use `--no-ground-truth` to disable
tracking evaluation for an unlabeled video.

## Current sample run

On the local RTX 5050, the complete 510-frame sample ran at about 14.6 inference
frames/second with `--confidence 0.4`. The current evaluation reported MOTA 0.469,
IDF1 0.574, and 156 identity switches. These are baseline measurements for this
pretrained COCO detector and ByteTrack configuration; they show tracking is active,
but the pretrained detector still misses many annotated vehicles. No fine-tuning
has been performed.

## Verify the environment

```powershell
python -c "import fastapi, cv2, torch; print(fastapi.__version__, cv2.__version__, torch.__version__); print('CUDA:', torch.cuda.is_available())"
```
