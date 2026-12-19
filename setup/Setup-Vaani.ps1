<#
.SYNOPSIS
  Prepares everything Vaani needs on this PC: data folders, the speech-to-text model, the self brain
  (llama.cpp server + a small local model) and, optionally, the camera vision models.

.PARAMETER WhisperModel
  small       ggml-small-q5_1.bin (190 MB, good on ordinary PCs)            [default]
  large-turbo ggml-large-v3-turbo-q5_0.bin (574 MB, best accuracy, needs a stronger PC)
  none        skip

.PARAMETER LlamaBackend
  cpu (default), vulkan (any modern GPU), cuda (NVIDIA, CUDA 12.4 runtime build).

.PARAMETER AppDir
  Folder that contains Vaani.exe (the install folder or the build output). The llama.cpp server is placed in
  <AppDir>\selfbrain\llama. Detected automatically when omitted; without it the models are still downloaded.

.PARAMETER SkipSelfBrain / WithVision / Force
  Skip the self brain; also fetch the three CCTV vision models; download again even if a file exists.

.PARAMETER WithPiperVoice
  Optional: install the Piper text-to-speech engine (MIT licence, rhasspy/piper release 2023.11.14-2) and the Hindi female
  voice "priyamvada" (hi_IN-priyamvada-medium, about 60 MB). The voice is licensed CC BY-NC-SA 4.0 (NON-COMMERCIAL): it is
  downloaded to this PC only after the notice below is printed and is never part of Vaani or its installer. Nothing is
  downloaded unless this switch is given. See docs\VOICES.md.
#>
[CmdletBinding()]
param(
  [ValidateSet('small','large-turbo','none')][string]$WhisperModel = 'small',
  [ValidateSet('cpu','vulkan','cuda')][string]$LlamaBackend = 'cpu',
  [string]$AppDir,
  [switch]$SkipSelfBrain,
  [switch]$WithVision,
  [switch]$WithPiperVoice,
  [switch]$Force,
  [switch]$Help
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
if ($Help) { Get-Help $MyInvocation.MyCommand.Path -Detailed; return }

$repo = Split-Path -Parent $PSScriptRoot
$dataRoot = if ($env:VAANI_DATA_DIR) { $env:VAANI_DATA_DIR } else { Join-Path $env:LOCALAPPDATA 'Vaani' }
$models = if ($env:VAANI_MODELS_DIR) { $env:VAANI_MODELS_DIR } else { Join-Path $dataRoot 'models' }
$failures = New-Object System.Collections.Generic.List[string]

function Step($t) { Write-Host ""; Write-Host "== $t" -ForegroundColor Cyan }
function Get-Remote([string]$Url, [string]$Out, [long]$ExpectedMinBytes) {
  if ((Test-Path $Out) -and -not $Force -and (Get-Item $Out).Length -ge $ExpectedMinBytes) { Write-Host "ok (already there) $Out"; return }
  $tmp = "$Out.part"
  Write-Host "downloading $Url"
  Invoke-WebRequest -Uri $Url -OutFile $tmp -UseBasicParsing -UserAgent 'vaani-setup'
  $len = (Get-Item $tmp).Length
  if ($len -lt $ExpectedMinBytes) { Remove-Item $tmp -Force; throw "$Url gave only $len bytes (expected at least $ExpectedMinBytes); file removed" }
  Move-Item $tmp $Out -Force
  Write-Host ("ok {0} ({1:N0} MB)" -f $Out, ($len / 1MB))
}
function Run-Step([string]$Name, [scriptblock]$Body) {
  try { & $Body } catch { $failures.Add("$Name : $($_.Exception.Message)"); Write-Host "FAILED: $Name - $($_.Exception.Message)" -ForegroundColor Red }
}

Step 'Folders'
Run-Step 'folders' {
  foreach ($d in @($dataRoot, $models, (Join-Path $models 'selfbrain'), (Join-Path $models 'vision'))) { New-Item -ItemType Directory -Force $d | Out-Null }
  Write-Host "data   : $dataRoot"; Write-Host "models : $models"
}

Step 'Speech-to-text model (Whisper)'
Run-Step 'whisper' {
  switch ($WhisperModel) {
    'none' { Write-Host 'skipped' }
    'small' { Get-Remote 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin' (Join-Path $models 'ggml-small-q5_1.bin') 150MB }
    'large-turbo' { Get-Remote 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin' (Join-Path $models 'ggml-large-v3-turbo-q5_0.bin') 500MB }
  }
}

if (-not $SkipSelfBrain) {
  Step 'Self brain: local model (Qwen3.5-2B, Q4_K_M, about 1.2 GB)'
  Run-Step 'selfbrain-model' {
    Get-Remote 'https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/main/Qwen3.5-2B-Q4_K_M.gguf' (Join-Path $models 'selfbrain\Qwen3.5-2B-Q4_K_M.gguf') 1000MB
  }

  Step "Self brain: llama.cpp server ($LlamaBackend build)"
  Run-Step 'llama-server' {
    if (-not $AppDir) {
      $cands = @((Join-Path $env:LOCALAPPDATA 'Programs\Vaani')) +
               @(Get-ChildItem (Join-Path $repo 'src\VAANI.Shell\bin') -Recurse -Filter 'Vaani.exe' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | ForEach-Object { $_.DirectoryName })
      $AppDir = $cands | Where-Object { $_ -and (Test-Path (Join-Path $_ 'Vaani.exe')) } | Select-Object -First 1
    }
    if (-not $AppDir) { throw 'Vaani.exe was not found. Build or install Vaani first, then run again with -AppDir <folder with Vaani.exe> (the models above are already in place).' }
    $dest = Join-Path $AppDir 'selfbrain\llama'
    if ((Test-Path (Join-Path $dest 'llama-server.exe')) -and -not $Force) { Write-Host "ok (already there) $dest"; return }
    $pattern = switch ($LlamaBackend) { 'cpu' { '^llama-.*-bin-win-cpu-x64\.zip$' } 'vulkan' { '^llama-.*-bin-win-vulkan-x64\.zip$' } 'cuda' { '^llama-.*-bin-win-cuda-12\.4-x64\.zip$' } }
    $rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=8' -UserAgent 'vaani-setup'
    $asset = $null
    foreach ($r in $rel) { $asset = $r.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1; if ($asset) { break } }
    if (-not $asset) { throw "No llama.cpp Windows asset matched $pattern in the latest releases" }
    $zip = Join-Path ([IO.Path]::GetTempPath()) $asset.name
    Get-Remote $asset.browser_download_url $zip 5MB
    New-Item -ItemType Directory -Force $dest | Out-Null
    Expand-Archive -Path $zip -DestinationPath $dest -Force
    Remove-Item $zip -Force
    if (-not (Test-Path (Join-Path $dest 'llama-server.exe'))) { throw "llama-server.exe is not inside $($asset.name)" }
    if ($LlamaBackend -eq 'cuda') { Write-Host 'Note: the CUDA build also needs the matching cudart DLLs (llama.cpp releases carry them as a separate cudart-*.zip) - or choose -LlamaBackend vulkan.' -ForegroundColor Yellow }
    Write-Host "ok $dest ($($asset.name))"
  }
}

if ($WithVision) {
  Step 'Camera vision models (optional)'
  Run-Step 'vision' { & (Join-Path $repo 'tools\vision-models\Get-VisionModels.ps1') -Target (Join-Path $models 'vision') }
}

if ($WithPiperVoice) {
  Step 'Optional voice: Piper, Hindi female (priyamvada)'
  Run-Step 'piper' {
    Write-Host 'LICENCE NOTICE: the voice model "hi_IN-priyamvada-medium" (rhasspy/piper-voices on Hugging Face) is licensed' -ForegroundColor Yellow
    Write-Host '  CC BY-NC-SA 4.0 = NON-COMMERCIAL use only, with attribution, shared alike. The Piper program itself is MIT.' -ForegroundColor Yellow
    Write-Host '  It reads Hindi and Hinglish best; English words are spoken with a Hindi accent. See docs\VOICES.md.' -ForegroundColor Yellow
    $piperRoot = Join-Path $models 'piper'
    $voiceDir = Join-Path $piperRoot 'voices'
    New-Item -ItemType Directory -Force $piperRoot, $voiceDir | Out-Null
    $exe = Join-Path $piperRoot 'piper\piper.exe'
    if ((Test-Path $exe) -and -not $Force) { Write-Host "ok (already there) $exe" }
    else {
      $zip = Join-Path ([IO.Path]::GetTempPath()) 'piper_windows_amd64.zip'
      Get-Remote 'https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip' $zip 15MB
      Expand-Archive -Path $zip -DestinationPath $piperRoot -Force   # the zip holds one folder, "piper"
      Remove-Item $zip -Force
      if (-not (Test-Path $exe)) { throw "piper.exe is not inside the downloaded zip (expected $exe)" }
    }
    $base = 'https://huggingface.co/rhasspy/piper-voices/resolve/main/hi/hi_IN/priyamvada/medium'
    Get-Remote "$base/hi_IN-priyamvada-medium.onnx" (Join-Path $voiceDir 'hi_IN-priyamvada-medium.onnx') 50MB
    Get-Remote "$base/hi_IN-priyamvada-medium.onnx.json" (Join-Path $voiceDir 'hi_IN-priyamvada-medium.onnx.json') 1KB
    Write-Host "ok Piper is in $piperRoot. In Vaani: Settings > Voice > Piper voice (Hindi, female)."
  }
}

Step 'Summary'
if ($failures.Count -eq 0) {
  Write-Host 'Everything requested is in place.' -ForegroundColor Green
} else {
  Write-Host 'Some steps failed:' -ForegroundColor Red; $failures | ForEach-Object { Write-Host "  - $_" }
}
Write-Host @"

Next:
  1. Start Vaani. Open Settings > Brain and paste the key of the cloud brain(s) you use:
     OpenRouter, Gemini, Claude (Anthropic) or OpenAI. Pick a model and press Test. Keys stay on this PC (Windows DPAPI).
  2. Settings > Voice: pick your microphone, say the wake word "Vaani".
  3. Run  Vaani diagnostics  (Settings > Diagnostics) if anything does not respond.
"@
if ($failures.Count -gt 0) { exit 1 }
