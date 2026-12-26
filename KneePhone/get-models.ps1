# Puts the three model files (the same family KneeTracker uses, about 100 MB) into the app before it is built.
# Takes them from KneeTracker's download cache when they are there, otherwise from their official address.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$assets = Join-Path $PSScriptRoot 'app\src\main\assets'
$cache = Join-Path $env:USERPROFILE '.cache\rtmlib\hub\checkpoints'
$site = 'https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk'
$models = @{
    'find.onnx'      = 'yolox_tiny_8xb8-300e_humanart-6f3252f9'
    'pose_fine.onnx' = 'rtmpose-m_simcc-body7_pt-body7-halpe26_700e-256x192-4d3e73dd_20230605'
    'pose_fast.onnx' = 'rtmpose-s_simcc-body7_pt-body7-halpe26_700e-256x192-7f134165_20230605'
}
New-Item -ItemType Directory -Force $assets | Out-Null
foreach ($name in $models.Keys) {
    $target = Join-Path $assets $name
    if (Test-Path $target) { continue }
    $cached = Join-Path $cache ($models[$name] + '.onnx')
    if (Test-Path $cached) { Copy-Item $cached $target; "$name copied"; continue }
    $work = Join-Path $env:TEMP ('kneephone_' + [guid]::NewGuid())
    New-Item -ItemType Directory $work | Out-Null
    Invoke-WebRequest "$site/$($models[$name]).zip" -OutFile "$work\model.zip" -UseBasicParsing
    Expand-Archive "$work\model.zip" "$work\model"
    $onnx = Get-ChildItem "$work\model" -Recurse -Filter *.onnx | Select-Object -First 1
    Copy-Item $onnx.FullName $target
    Remove-Item -Recurse -Force $work
    "$name downloaded"
}
