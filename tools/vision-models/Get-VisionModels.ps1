# Downloads Vaani's three CCTV vision models (docs\MODELS.md) with their LICENSE files into -Target and checks every SHA-256.
# A file whose hash differs is deleted and the script fails (Vaani would refuse it anyway).
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\vision-models\Get-VisionModels.ps1 -Target "$env:LOCALAPPDATA\Vaani\models\vision"
param([Parameter(Mandatory = $true)][string]$Target)
$ErrorActionPreference = 'Stop'
$files = @(
    @{ Name = 'yolox_nano.onnx'; Url = 'https://github.com/Megvii-BaseDetection/YOLOX/releases/download/0.1.1rc0/yolox_nano.onnx'; Sha = 'c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d' },
    @{ Name = 'YOLOX_LICENSE.txt'; Url = 'https://raw.githubusercontent.com/Megvii-BaseDetection/YOLOX/main/LICENSE'; Sha = '0ec3668d3274bcf29e8a29e9576d5a2cd96fc78d3c5bec4387355a796e5d9088' },
    @{ Name = 'face_detection_yunet_2023mar.onnx'; Url = 'https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx'; Sha = '8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4' },
    @{ Name = 'YUNET_LICENSE.txt'; Url = 'https://raw.githubusercontent.com/opencv/opencv_zoo/main/models/face_detection_yunet/LICENSE'; Sha = 'c83b8120c50ccbd4c4f96edf53141bdd566ebb8f8e9227e415326aa1b1aba958' },
    @{ Name = 'face_recognition_sface_2021dec.onnx'; Url = 'https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx'; Sha = '0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79' },
    @{ Name = 'SFACE_LICENSE.txt'; Url = 'https://raw.githubusercontent.com/opencv/opencv_zoo/main/models/face_recognition_sface/LICENSE'; Sha = 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30' }
)
New-Item -ItemType Directory -Force $Target | Out-Null
foreach ($f in $files) {
    $p = Join-Path $Target $f.Name
    if (-not (Test-Path $p) -or (Get-FileHash $p -Algorithm SHA256).Hash.ToLower() -ne $f.Sha) {
        Invoke-WebRequest -Uri $f.Url -OutFile $p -UseBasicParsing -UserAgent 'generic-client'
    }
    $h = (Get-FileHash $p -Algorithm SHA256).Hash.ToLower()
    if ($h -ne $f.Sha) { Remove-Item $p -Force; throw "$($f.Name): SHA-256 $h is not the recorded $($f.Sha) (the file was removed)" }
    Write-Host "OK $($f.Name) $h"
}
