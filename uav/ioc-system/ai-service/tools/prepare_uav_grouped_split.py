import json
import math
import random
import re
import shutil
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "outputs/datasets/UAV-Vehicle-Images-v6"
DESTINATION = ROOT / "outputs/datasets/UAV-Vehicle-Images-v6-grouped"
SPLITS = ("train", "valid", "test")
RATIOS = (0.70, 0.15, 0.15)
SOURCE_CLASS_MAP = {"car": "car", "taxi": "car", "motorcycle": "motorcycle", "bus": "bus", "truck": "truck"}
CLASSES = ("car", "motorcycle", "bus", "truck")


def source_group(image_path: Path) -> str:
    stem = image_path.name.split(".rf.")[0].removesuffix("_jpg")
    patterns = (
        (r"^(DJI_\d+)", "dji"),
        (r"^(IMG_\d+)", "img"),
        (r"^(a\d+)-", "sequence"),
        (r"^(video_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})", "video"),
    )
    for pattern, _ in patterns:
        match = re.match(pattern, stem)
        if match:
            return match.group(1)
    if stem.isdigit():
        return "numeric-sequence"
    return stem.split("-")[0]


def main() -> None:
    if not SOURCE.is_dir():
        raise FileNotFoundError(f"Dataset source not found: {SOURCE}")
    if DESTINATION.exists():
        raise FileExistsError(f"Grouped split already exists: {DESTINATION}")

    grouped_files: dict[str, list[tuple[Path, Path]]] = defaultdict(list)
    grouped_counts: dict[str, Counter[str]] = defaultdict(Counter)
    for old_split in SPLITS:
        for image_path in sorted((SOURCE / old_split).glob("*.jpg")):
            xml_path = image_path.with_suffix(".xml")
            if not xml_path.is_file():
                raise FileNotFoundError(f"Missing XML annotation: {xml_path}")
            group = source_group(image_path)
            grouped_files[group].append((image_path, xml_path))
            for obj in ET.parse(xml_path).getroot().findall("object"):
                source_name = (obj.findtext("name") or "").strip().lower()
                class_name = SOURCE_CLASS_MAP.get(source_name)
                if class_name:
                    grouped_counts[group][class_name] += 1

    group_names = sorted(grouped_files)
    totals = Counter()
    for counts in grouped_counts.values():
        totals.update(counts)
    total_images = sum(len(grouped_files[group]) for group in group_names)
    target_images = [total_images * ratio for ratio in RATIOS]
    target_classes = {
        name: [totals[name] * ratio for ratio in RATIOS]
        for name in CLASSES
    }
    fixed_group = "numeric-sequence" if "numeric-sequence" in grouped_files else None
    movable_groups = [name for name in group_names if name != fixed_group]

    def score(assignment: dict[str, int]) -> float:
        split_sizes = [0, 0, 0]
        split_classes = [Counter(), Counter(), Counter()]
        for group, split_index in assignment.items():
            split_sizes[split_index] += len(grouped_files[group])
            split_classes[split_index].update(grouped_counts[group])
        size_error = sum(
            ((split_sizes[i] - target_images[i]) / max(target_images[i], 1)) ** 2
            for i in range(3)
        )
        class_error = sum(
            ((split_classes[i][name] - target_classes[name][i]) / max(target_classes[name][i], 1)) ** 2
            for i in range(3)
            for name in CLASSES
        )
        return 4.0 * size_error + class_error

    rng = random.Random(42)
    best_assignment: dict[str, int] | None = None
    best_score = math.inf
    probabilities = RATIOS
    for _ in range(40):
        assignment = {}
        if fixed_group:
            assignment[fixed_group] = 0
        for group in movable_groups:
            assignment[group] = rng.choices(range(3), weights=probabilities, k=1)[0]
        current_score = score(assignment)
        if current_score < best_score:
            best_assignment, best_score = assignment.copy(), current_score
        for step in range(4000):
            group = rng.choice(movable_groups)
            old_split = assignment[group]
            new_split = rng.choice([i for i in range(3) if i != old_split])
            assignment[group] = new_split
            candidate_score = score(assignment)
            temperature = 0.08 * (1.0 - step / 4000) + 0.0005
            if candidate_score < current_score or rng.random() < math.exp(
                min(0.0, (current_score - candidate_score) / temperature)
            ):
                current_score = candidate_score
                if current_score < best_score:
                    best_assignment, best_score = assignment.copy(), current_score
            else:
                assignment[group] = old_split

    if best_assignment is None:
        raise RuntimeError("Could not assign source groups to splits")

    split_summary = {name: {"groups": [], "images": 0, "objects": Counter()} for name in SPLITS}
    for split_name in SPLITS:
        (DESTINATION / split_name).mkdir(parents=True, exist_ok=True)
    for group in group_names:
        split_name = SPLITS[best_assignment[group]]
        summary = split_summary[split_name]
        summary["groups"].append(group)
        summary["images"] += len(grouped_files[group])
        summary["objects"].update(grouped_counts[group])
        for image_path, xml_path in grouped_files[group]:
            for source_path in (image_path, xml_path):
                target_path = DESTINATION / split_name / source_path.name
                try:
                    target_path.hardlink_to(source_path)
                except OSError:
                    shutil.copy2(source_path, target_path)

    output = {
        "source": str(SOURCE),
        "groupingRule": "frames sharing the same original filename prefix stay in one split; numeric-only source names are kept as one group",
        "ratios": dict(zip(SPLITS, RATIOS)),
        "optimizationScore": best_score,
        "splits": {
            name: {
                "groups": sorted(details["groups"]),
                "images": details["images"],
                "objectsByClass": dict(details["objects"]),
            }
            for name, details in split_summary.items()
        },
    }
    summary_path = DESTINATION / "split-summary.json"
    summary_path.write_text(json.dumps(output, indent=2), encoding="utf-8")
    print(json.dumps(output, indent=2))


if __name__ == "__main__":
    main()
