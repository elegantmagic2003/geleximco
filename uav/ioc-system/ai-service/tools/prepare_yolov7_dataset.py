import argparse
import json
import shutil
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

import yaml


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "outputs/datasets/UAV-Vehicle-Images-v6-grouped"
DESTINATION = ROOT / "outputs/datasets/UAV-Vehicle-Images-v6-yolov7"
SPLIT_MAP = {"train": "train", "valid": "val", "test": "test"}
CLASS_NAMES = ("car", "motorcycle", "bus", "truck")
SOURCE_CLASS_MAP = {
    "car": "car",
    "taxi": "car",
    "motorcycle": "motorcycle",
    "bus": "bus",
    "truck": "truck",
}
CLASS_IDS = {name: index for index, name in enumerate(CLASS_NAMES)}


def link_or_copy(source: Path, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    if destination.exists():
        destination.unlink()
    try:
        destination.hardlink_to(source)
    except OSError:
        shutil.copy2(source, destination)


def convert_annotation(xml_path: Path, width: int, height: int) -> tuple[list[str], Counter[str]]:
    rows: list[str] = []
    counts: Counter[str] = Counter()
    root = ET.parse(xml_path).getroot()
    for obj in root.findall("object"):
        source_name = (obj.findtext("name") or "").strip().lower()
        class_name = SOURCE_CLASS_MAP.get(source_name)
        box = obj.find("bndbox")
        if class_name is None or box is None:
            continue
        x1 = max(0.0, min(float(width), float(box.findtext("xmin", "0"))))
        y1 = max(0.0, min(float(height), float(box.findtext("ymin", "0"))))
        x2 = max(0.0, min(float(width), float(box.findtext("xmax", "0"))))
        y2 = max(0.0, min(float(height), float(box.findtext("ymax", "0"))))
        if x2 <= x1 or y2 <= y1:
            continue
        x_center = ((x1 + x2) / 2) / width
        y_center = ((y1 + y2) / 2) / height
        box_width = (x2 - x1) / width
        box_height = (y2 - y1) / height
        rows.append(
            f"{CLASS_IDS[class_name]} {x_center:.8f} {y_center:.8f} "
            f"{box_width:.8f} {box_height:.8f}"
        )
        counts[class_name] += 1
    return rows, counts


def main() -> None:
    parser = argparse.ArgumentParser(description="Convert the grouped VOC dataset to YOLOv7 format.")
    parser.add_argument("--source", type=Path, default=SOURCE)
    parser.add_argument("--destination", type=Path, default=DESTINATION)
    parser.add_argument(
        "--include-targetview",
        action="store_true",
        help="Include targetview_ pseudo-labeled training images (excluded by default).",
    )
    parser.add_argument(
        "--targetview-repeat",
        type=int,
        default=1,
        help="Effective sampling weight for targetview_ training images, implemented by repeats.",
    )
    args = parser.parse_args()
    if args.targetview_repeat < 1:
        raise ValueError("--targetview-repeat must be at least 1")
    if not args.source.is_dir():
        raise FileNotFoundError(f"Grouped dataset not found: {args.source}")

    destination = args.destination.resolve()
    allowed_root = (ROOT / "outputs" / "datasets").resolve()
    if allowed_root not in destination.parents:
        raise ValueError(f"Destination must stay inside {allowed_root}: {destination}")
    if destination.exists():
        shutil.rmtree(destination)
    totals = {split: Counter() for split in SPLIT_MAP.values()}
    image_counts = Counter()
    unique_image_counts = Counter()

    for source_split, yolo_split in SPLIT_MAP.items():
        source_dir = args.source / source_split
        for image_path in sorted(source_dir.glob("*.jpg")):
            is_targetview = image_path.name.startswith("targetview_")
            if is_targetview and not args.include_targetview:
                continue
            annotation_path = image_path.with_suffix(".xml")
            if not annotation_path.is_file():
                raise FileNotFoundError(f"Missing VOC annotation: {annotation_path}")
            root = ET.parse(annotation_path).getroot()
            size = root.find("size")
            if size is None:
                raise ValueError(f"Missing image size in {annotation_path}")
            width = int(size.findtext("width", "0"))
            height = int(size.findtext("height", "0"))
            if width <= 0 or height <= 0:
                raise ValueError(f"Invalid image size in {annotation_path}")

            rows, counts = convert_annotation(annotation_path, width, height)
            repeat_count = args.targetview_repeat if is_targetview and source_split == "train" else 1
            for repeat_index in range(repeat_count):
                suffix = f"__sample{repeat_index:02d}" if repeat_index else ""
                image_name = f"{image_path.stem}{suffix}{image_path.suffix}"
                image_dest = destination / "images" / yolo_split / image_name
                label_dest = destination / "labels" / yolo_split / f"{Path(image_name).stem}.txt"
                link_or_copy(image_path, image_dest)
                label_dest.parent.mkdir(parents=True, exist_ok=True)
                label_dest.write_text("\n".join(rows), encoding="utf-8")
                totals[yolo_split].update(counts)
                image_counts[yolo_split] += 1
            unique_image_counts[yolo_split] += 1

    yaml_path = destination / "uav_vehicles.yaml"
    dataset_path = destination.as_posix()
    data_config = {
        "train": f"{dataset_path}/images/train",
        "val": f"{dataset_path}/images/val",
        "test": f"{dataset_path}/images/test",
        "nc": len(CLASS_NAMES),
        "names": list(CLASS_NAMES),
    }
    yaml_path.write_text(yaml.safe_dump(data_config, sort_keys=False), encoding="utf-8")
    summary = {
        "source": str(args.source.resolve()),
        "destination": str(args.destination.resolve()),
        "classNames": list(CLASS_NAMES),
        "images": dict(image_counts),
        "uniqueSourceImages": dict(unique_image_counts),
        "objects": {split: dict(counts) for split, counts in totals.items()},
        "includedTargetViewPseudoLabels": args.include_targetview,
        "targetViewRepeat": args.targetview_repeat if args.include_targetview else 0,
        "yaml": str(yaml_path.resolve()),
    }
    (destination / "conversion-summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary, indent=2))


if __name__ == "__main__":
    main()
