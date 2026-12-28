"""Run upstream YOLOv7 entrypoints with compatibility shims for the local PyTorch/NumPy versions."""

import runpy
import sys
from pathlib import Path

import numpy as np
import torch


ROOT = Path(__file__).resolve().parents[1]
REPOSITORY = ROOT / "outputs/vendor/yolov7"
ENTRYPOINTS = {"train.py", "test.py", "detect.py"}


def main() -> None:
    if len(sys.argv) < 2 or sys.argv[1] not in {"train", "test", "detect"}:
        raise SystemExit("Usage: python tools/yolov7_compat.py {train|test|detect} [YOLOv7 arguments]")
    if not REPOSITORY.is_dir():
        raise FileNotFoundError(f"YOLOv7 repository not found: {REPOSITORY}. Run setup_yolov7.ps1 first.")

    if not hasattr(np, "trapz"):
        np.trapz = np.trapezoid
    if not hasattr(np, "int"):
        np.int = int

    original_torch_load = torch.load

    def load_upstream_checkpoint(*args, **kwargs):
        # Upstream YOLOv7 checkpoints contain Python model objects and are trusted inputs here.
        kwargs.setdefault("weights_only", False)
        return original_torch_load(*args, **kwargs)

    torch.load = load_upstream_checkpoint
    sys.path.insert(0, str(REPOSITORY))
    entrypoint = REPOSITORY / f"{sys.argv[1]}.py"
    if entrypoint.name not in ENTRYPOINTS or not entrypoint.is_file():
        raise FileNotFoundError(f"Unsupported YOLOv7 entrypoint: {entrypoint}")
    sys.argv = [str(entrypoint), *sys.argv[2:]]
    runpy.run_path(str(entrypoint), run_name="__main__")


if __name__ == "__main__":
    main()
