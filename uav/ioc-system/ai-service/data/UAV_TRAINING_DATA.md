# UAV vehicle fine-tuning data

Source: [UAV Images of Road Vehicles](https://zenodo.org/records/7401615), version 2, DOI `10.5281/zenodo.7401615`.

The archive README identifies the images as a Roboflow export provided by a user and states **CC BY 4.0**. Zenodo also records the archive under CC BY 4.0. Attribute the dataset to Nama Ezzaalddin Mustafa and Fattah Alizadeh, University of Kurdistan Hawler, and cite the DOI when redistributing or publishing derived results.

This project fine-tunes TorchVision Faster R-CNN initialized from COCO_V1. It retains separate `car`, `motorcycle`, `bus`, and `truck` outputs. Source class `taxi` maps to `car`; the other source classes map directly. The upstream archive and extracted images/XML labels live under the ignored `ai-service/outputs/datasets/` directory.

The archive contains 2,160 images. Its original preassigned splits mixed frames from the same source clips, so the training run uses a reproducible grouped split instead: all images sharing an original clip prefix stay together. The generated split has 1,521 train images, 315 validation images, and 324 test images. See the ignored `ai-service/outputs/datasets/UAV-Vehicle-Images-v6-grouped/split-summary.json` for the group assignment. The test split is held out from gradient updates and is reported at confidence 0.4 and IoU 0.5.
