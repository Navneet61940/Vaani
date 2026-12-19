# Vision models used by Vaani's CCTV feature

Vaani detects people and recognises known faces on camera pictures with three small ONNX models, run on the CPU with
ONNX Runtime (Microsoft.ML.OnnxRuntime, MIT). All three licenses allow commercial use. The model files are NOT in git
(42.6 MB together): `tools\vision-models\Get-VisionModels.ps1` downloads them and checks every SHA-256 below, and Vaani
itself refuses a file whose SHA-256 differs (`VAANI.Native.Camera.VisionModels.Pinned`).

Vaani looks for them in: `%VAANI_VISION_MODELS%`, then `<data>\models\vision`, then `<install folder>\models\vision`.
Without them the CCTV watch still works (the camera's own human / motion events + Vaani's picture-change check) and says
it cannot tell who came.

| File | What | License (file checked 2026-12-15) | Source URL | SHA-256 | Size |
|---|---|---|---|---|---|
| `yolox_nano.onnx` | YOLOX-Nano person detector (Megvii, COCO, 0.91 M params, 416x416) | Apache-2.0 (`YOLOX/LICENSE`, sha256 0ec3668d3274bcf29e8a29e9576d5a2cd96fc78d3c5bec4387355a796e5d9088) | https://github.com/Megvii-BaseDetection/YOLOX/releases/download/0.1.1rc0/yolox_nano.onnx | `c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d` | 3,659,407 |
| `face_detection_yunet_2023mar.onnx` | YuNet face detector + 5 landmarks (OpenCV Zoo, 640x640) | MIT (`opencv_zoo/models/face_detection_yunet/LICENSE`, Copyright (c) 2020 Shiqi Yu; sha256 c83b8120c50ccbd4c4f96edf53141bdd566ebb8f8e9227e415326aa1b1aba958) | https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx | `8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4` | 232,589 |
| `face_recognition_sface_2021dec.onnx` | SFace face feature (128 numbers, 112x112 aligned face; same person when cosine >= 0.363) | Apache-2.0 (`opencv_zoo/models/face_recognition_sface/LICENSE`, sha256 cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30) | https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx | `0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79` | 38,696,353 |

NOT used: YOLOv5 / YOLOv8 / YOLO11 (Ultralytics, AGPL-3.0).

Attribution to ship with an installer: the Apache-2.0 texts of YOLOX and SFace and the MIT text of YuNet (the three
LICENSE files above, kept next to the models by the fetch script as `*_LICENSE.txt`).

## Measured on a development PC ( CPU only, 14 logical cores, 1/4 of them for ONNX Runtime)

person detection 12.2 ms per 640x360 camera frame, face detection 17.2 ms per frame, face feature 9.1 ms per face
(`VAANI.Tests.Cctv.VisionModelTests.Milliseconds_per_frame_on_this_PC_CPU`).

## Test fixtures

`src\VAANI.Tests\Cctv\Fixtures\obama_a.jpg`, `obama_b.jpg`, `biden_a.jpg`: official portraits of US presidents, works of
the US federal government (public domain), from Wikimedia Commons (`Special:FilePath/President_Barack_Obama.jpg`,
`Official_portrait_of_Barack_Obama.jpg`, `Joe_Biden_presidential_portrait.jpg`, 480 px wide). Used only to prove that two
different photos of one man match and another man does not.

