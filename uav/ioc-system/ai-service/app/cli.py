import argparse
import json
from pathlib import Path

from app.video.sample_processor import process_sample_video


ROOT = Path(__file__).resolve().parents[2]
SAMPLE_DIR = ROOT / "infrastructure" / "media" / "demo"
DEFAULT_VIDEO = SAMPLE_DIR / "originals" / "VNTraffic_Original-video.mp4"
DEFAULT_GROUND_TRUTH = SAMPLE_DIR / "annotations" / "DEMO-CAM-06" / "VNTraffic_GroundTruth.txt"
DEFAULT_OUTPUT = Path(__file__).resolve().parents[1] / "outputs" / "vntraffic-tracking"


def main() -> None:
    parser = argparse.ArgumentParser(
        description="Run pretrained traffic detection and ByteTrack on a local video sample."
    )
    parser.add_argument("--video", type=Path, default=DEFAULT_VIDEO)
    parser.add_argument("--ground-truth", type=Path, default=DEFAULT_GROUND_TRUTH)
    parser.add_argument("--no-ground-truth", action="store_true")
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--confidence", type=float, default=0.4)
    parser.add_argument("--image-size", type=int, default=640)
    parser.add_argument("--track-activation-threshold", type=float, default=0.25)
    parser.add_argument("--high-confidence-threshold", type=float, default=0.6)
    parser.add_argument("--lost-track-buffer", type=int, default=60)
    parser.add_argument("--iou-threshold", type=float, default=0.5)
    parser.add_argument("--max-frames", type=int)
    parser.add_argument("--device", choices=("auto", "cuda", "cpu"), default="auto")
    parser.add_argument(
        "--weights",
        type=Path,
        help="Optional fine-tuned TorchVision checkpoint produced by tools/train_uav_detector.py.",
    )
    parser.add_argument("--no-display", action="store_true")
    parser.add_argument("--hide-ground-truth", action="store_true")
    args = parser.parse_args()

    ground_truth_path = None if args.no_ground_truth else args.ground_truth
    summary = process_sample_video(
        video_path=args.video,
        output_dir=args.output_dir,
        ground_truth_path=ground_truth_path,
        confidence_threshold=args.confidence,
        image_size=args.image_size,
        track_activation_threshold=args.track_activation_threshold,
        high_confidence_threshold=args.high_confidence_threshold,
        lost_track_buffer=args.lost_track_buffer,
        evaluation_iou_threshold=args.iou_threshold,
        max_frames=args.max_frames,
        display=not args.no_display,
        show_ground_truth=not args.hide_ground_truth,
        device=args.device,
        model_weights_path=args.weights,
    )
    console_summary = {key: value for key, value in summary.items() if key != "tracks"}
    print(json.dumps(console_summary, indent=2))


if __name__ == "__main__":
    main()
