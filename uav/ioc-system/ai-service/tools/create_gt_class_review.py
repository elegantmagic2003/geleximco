import csv
from collections import defaultdict
from pathlib import Path

import cv2
import numpy as np


ROOT = Path(__file__).resolve().parents[2]
VIDEO = ROOT / "infrastructure/media/demo/originals/VNTraffic_Original-video.mp4"
GT = ROOT / "infrastructure/media/demo/annotations/DEMO-CAM-06/VNTraffic_GroundTruth.txt"
OUT = Path(__file__).resolve().parents[1] / "outputs/label-review"
CLASSES = ("person", "car", "motorcycle", "bus", "truck", "uncertain")


def main() -> None:
    by_id = defaultdict(list)
    with GT.open(encoding="utf-8-sig") as file:
        for line in file:
            if not line.strip():
                continue
            values = [float(value) for value in line.split(",")]
            frame_id, track_id = int(values[0]), int(values[1])
            x, y, width, height = values[2:6]
            by_id[track_id].append((frame_id, x, y, width, height))

    OUT.mkdir(parents=True, exist_ok=True)
    individual_dir = OUT / "individual"
    individual_dir.mkdir(parents=True, exist_ok=True)
    labels_file = OUT / "track_classes.csv"
    with labels_file.open("w", newline="", encoding="utf-8-sig") as file:
        writer = csv.writer(file)
        writer.writerow(("track_id", "class_name", "review_notes"))
        for track_id in sorted(by_id):
            writer.writerow((track_id, "", ""))

    capture = cv2.VideoCapture(str(VIDEO))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open {VIDEO}")

    track_ids = sorted(by_id)
    columns, rows = 4, 4
    tile_width, tile_height = 360, 230
    per_page = columns * rows
    for page_start in range(0, len(track_ids), per_page):
        page_ids = track_ids[page_start:page_start + per_page]
        sheet = np.full((rows * tile_height, columns * tile_width, 3), 245, dtype=np.uint8)
        for local_index, track_id in enumerate(page_ids):
            frame_id, x, y, width, height = max(
                by_id[track_id], key=lambda item: item[3] * item[4]
            )
            capture.set(cv2.CAP_PROP_POS_FRAMES, frame_id)
            ok, frame = capture.read()
            if not ok:
                continue

            margin_x = max(20, int(width * 0.5))
            margin_y = max(20, int(height * 0.5))
            left = max(0, int(x - margin_x))
            top = max(0, int(y - margin_y))
            right = min(frame.shape[1], int(x + width + margin_x))
            bottom = min(frame.shape[0], int(y + height + margin_y))
            crop = frame[top:bottom, left:right]
            labeled_crop = crop.copy()
            crop_box = (int(x - left), int(y - top), int(x + width - left), int(y + height - top))
            cv2.rectangle(labeled_crop, crop_box[:2], crop_box[2:], (0, 0, 255), 3)
            cv2.putText(
                labeled_crop,
                f"Track {track_id} | frame {frame_id}",
                (8, 24),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.7,
                (0, 0, 255),
                2,
                cv2.LINE_AA,
            )
            cv2.imwrite(str(individual_dir / f"track-{track_id:03d}.jpg"), labeled_crop)

            x_offset = (local_index % columns) * tile_width
            y_offset = (local_index // columns) * tile_height
            content_height = tile_height - 32
            scale = min(tile_width / crop.shape[1], content_height / crop.shape[0])
            resized = cv2.resize(
                crop,
                (int(crop.shape[1] * scale), int(crop.shape[0] * scale)),
            )
            image_x = x_offset + (tile_width - resized.shape[1]) // 2
            image_y = y_offset + 30 + (content_height - resized.shape[0]) // 2
            sheet[image_y:image_y + resized.shape[0], image_x:image_x + resized.shape[1]] = resized

            cv2.rectangle(
                sheet,
                (int(x_offset + (x - left) * scale + (tile_width - crop.shape[1] * scale) // 2),
                 int(y_offset + 30 + (y - top) * scale + (content_height - crop.shape[0] * scale) // 2)),
                (int(x_offset + (x + width - left) * scale + (tile_width - crop.shape[1] * scale) // 2),
                 int(y_offset + 30 + (y + height - top) * scale + (content_height - crop.shape[0] * scale) // 2)),
                (0, 0, 255),
                2,
            )
            cv2.putText(
                sheet,
                f"Track {track_id} | frame {frame_id} | {width:.0f}x{height:.0f}",
                (x_offset + 8, y_offset + 22),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.55,
                (15, 15, 15),
                1,
                cv2.LINE_AA,
            )

        page_number = page_start // per_page + 1
        cv2.imwrite(str(OUT / f"tracks-{page_number:02d}.jpg"), sheet)

    capture.release()
    (OUT / "README.txt").write_text(
        "Review tracks-*.jpg; the red rectangle is the ground-truth box.\n"
        f"Fill class_name in {labels_file.name} with one of: {', '.join(CLASSES)}.\n"
        "Use uncertain if the object cannot be identified from the video.\n",
        encoding="utf-8",
    )
    print(f"Created {len(track_ids)} review rows and {(len(track_ids) + per_page - 1) // per_page} sheets in {OUT}")


if __name__ == "__main__":
    main()
