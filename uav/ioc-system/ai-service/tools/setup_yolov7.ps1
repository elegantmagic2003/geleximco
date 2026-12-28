$ErrorActionPreference = "Stop"

$AiServiceRoot = Split-Path -Parent $PSScriptRoot
$VendorRoot = Join-Path $AiServiceRoot "outputs\vendor"
$YoloRepository = Join-Path $VendorRoot "yolov7"
$YoloV7Commit = "a207844b1ce82d204ab36d87d496728d3d2348e7"
$WeightsPath = Join-Path $YoloRepository "yolov7.pt"
$Python = Join-Path $AiServiceRoot ".venv\Scripts\python.exe"

New-Item -ItemType Directory -Force -Path $VendorRoot | Out-Null
if (-not (Test-Path (Join-Path $YoloRepository ".git"))) {
    if (Test-Path $YoloRepository) {
        throw "Unexpected directory exists at $YoloRepository; move it before setup."
    }
    git clone --no-checkout https://github.com/WongKinYiu/yolov7.git $YoloRepository
}

$CurrentCommit = git -C $YoloRepository rev-parse HEAD 2>$null
if ($CurrentCommit -ne $YoloV7Commit) {
    git -C $YoloRepository fetch --depth 1 origin $YoloV7Commit
    git -C $YoloRepository checkout --detach $YoloV7Commit
}

if (-not (Test-Path $WeightsPath)) {
    Invoke-WebRequest `
        -Uri "https://github.com/WongKinYiu/yolov7/releases/download/v0.1/yolov7.pt" `
        -OutFile $WeightsPath
}

if (-not (Test-Path $Python)) {
    throw "AI service virtual environment not found at $Python"
}
& $Python -m pip install pandas seaborn thop tensorboard

Write-Host "YOLOv7 repository: $YoloRepository"
Write-Host "COCO checkpoint: $WeightsPath"
