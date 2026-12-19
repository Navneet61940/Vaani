<#
 Build-Installer.ps1 - builds the FULLY OFFLINE Vaani installer (Inno Setup 6.7, per-user, no admin) in -OutDir:
   Vaani-Setup-<version>.exe + Vaani-Setup-<version>-1.bin (disk spanning, one slice) + a .sha256 per file + SHA256SUMS.txt.
   powershell -NoProfile -ExecutionPolicy Bypass -File installer\Build-Installer.ps1 [-IncludeMicLab auto|yes|no] [-NoLock]
 Version: ONE source, Directory.Build.props <Version>. Steps: publish Vaani self-contained win-x64 into the stage folder (same
 options as tools\Pack-Vaani.ps1), verify the Whisper native runtime, the offline payload (Whisper model, avatar VRM, voicemic: private Python 3.12 + packages + speech model + engine library,
 self brain: llama.cpp CPU llama-server + Qwen3.5-2B GGUF), payload-manifest.json (sizes + sha256), THIRD_PARTY.txt, BUILDINFO.txt,
 wizard art, ISCC, sha256. Nothing is downloaded: a missing source stops the build with its path.
 Every dotnet / ISCC run holds a build lock (mkdir lock dir) so two builds do not run at the same time.
 Source files (models, Python venv, llama.cpp) are NOT in the repository: pass their paths as parameters (see setup\Setup-Vaani.ps1 for how to get them).
#>
[CmdletBinding()]
param(
  [string]$Configuration = 'Release',
  [string]$Stage = (Join-Path $env:TEMP 'vaani-stage'),
  [string]$OutDir = (Join-Path $repo 'dist'),
  [string]$Iscc = (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
  [ValidateSet('auto', 'yes', 'no')][string]$IncludeMicLab = 'auto',
  [string]$LockDir = (Join-Path $env:TEMP 'vaani-build.lock'),
  [switch]$NoLock,
  # ---- offline payload (everything in the installer, no download at install time or first run). Pass the local source paths. ----
  [string]$WhisperModel = '',
  [long]$WhisperBytes = 574041195,
  [string]$AvatarVrm = '',
  [string]$VoicemicVenv = '',
  [string]$ShrutiModel = (Join-Path $env:USERPROFILE '.voicemic\shruti.cact'),
  [string]$VcRedist = '',
  [string]$LlamaDir = '',
  [string]$LlamaBuild = 'b13171',
  # optional screen-brain GGUF: Vaani prefers this file and turns SCREEN FIRST on by default when it is installed
  [string]$SelfbrainModel = '',
  [long]$SelfbrainBytes = 1285207680,
  [string]$SelfbrainSha256 = '76cc2374e8ff22190d84c8a899d96b5b28dc39a77a4d0e7379fcf613a50bbc0b',
  # the generic Qwen3.5-2B: it answers small questions and triages; both models sit on the GPU only when they fit
  [string]$TriageModel = '',
  [long]$TriageBytes = 1280835840,
  [string]$TriageSha256 = 'aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223',
  # CCTV: the person / face models (docs\MODELS.md) go into <install>\models\vision, where Vaani looks for them
  [string]$VisionModels = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }

function Invoke-Locked([scriptblock]$Body) {
  if ($NoLock) { & $Body; return }
  New-Item -ItemType Directory -Force (Split-Path $LockDir -Parent) | Out-Null
  $waited = 0
  while ($true) {
    try { New-Item -ItemType Directory $LockDir -ErrorAction Stop | Out-Null; break } catch { Start-Sleep -Seconds 15; $waited += 15; if ($waited % 120 -eq 0) { Write-Host "  waiting for build lock ($waited s)" } }
  }
  try { & $Body } finally { Remove-Item $LockDir -Force -Recurse -ErrorAction SilentlyContinue }
}

# --- version (one place) ---
[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'No <Version> in Directory.Build.props' }
if (-not (Test-Path $Iscc)) { throw "ISCC.exe not found: $Iscc" }
$sha = (& git -C $repo rev-parse --short HEAD 2>$null); if (-not $sha) { $sha = 'unknown' }
$dirty = if (@(& git -C $repo status --porcelain 2>$null).Count -gt 0) { '+uncommitted' } else { '' }
Write-Host "Vaani installer build: version $version, git $sha$dirty"

# --- publish ---
Step 'publish Vaani (self-contained win-x64, no trimming)'
if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
New-Item -ItemType Directory -Force $Stage, $OutDir | Out-Null
Invoke-Locked {
  & dotnet publish (Join-Path $repo 'src/VAANI.Shell') -c $Configuration -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o $Stage -nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}
if (-not (Test-Path (Join-Path $Stage 'Vaani.exe'))) { throw 'Vaani.exe missing from publish output' }

# --- Whisper native runtime must be in the output ---
Step 'whisper native runtime check'
$wdll = @(Get-ChildItem $Stage -Recurse -Filter 'whisper.dll' -ErrorAction SilentlyContinue)
$ggml = @(Get-ChildItem $Stage -Recurse -Filter 'ggml*.dll' -ErrorAction SilentlyContinue)
if ($wdll.Count -eq 0) { throw 'whisper.dll missing from the publish output (Whisper.net.Runtime not copied) - speech recognition would not work' }
$wdll | ForEach-Object { Write-Host "  $($_.FullName.Substring($Stage.Length + 1))  $([math]::Round($_.Length/1MB,2)) MB" }
$ggml | ForEach-Object { Write-Host "  $($_.FullName.Substring($Stage.Length + 1))" }

# --- MicLab: only when it exists AND builds cleanly now ---
Step "VaaniMicLab decision (-IncludeMicLab $IncludeMicLab)"
$micDecision = 'not included'
$micProj = Join-Path $repo 'src/VAANI.MicLab/VAANI.MicLab.csproj'
if ($IncludeMicLab -eq 'no') { $micDecision = 'not included (switch -IncludeMicLab no)' }
elseif (-not (Test-Path $micProj)) { $micDecision = 'not included (src/VAANI.MicLab does not exist)'; if ($IncludeMicLab -eq 'yes') { throw $micDecision } }
else {
  $micTmp = Join-Path (Split-Path $Stage -Parent) '_vaani-miclab-publish'
  if (Test-Path $micTmp) { Remove-Item $micTmp -Recurse -Force }
  $ok = $false
  Invoke-Locked {
    & dotnet publish $micProj -c $Configuration -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o $micTmp -nologo -v q 2>&1 | Select-Object -Last 8 | ForEach-Object { Write-Host "  mic: $_" }
    $script:micExit = $LASTEXITCODE
  }
  if ($script:micExit -eq 0 -and (Test-Path (Join-Path $micTmp 'VaaniMicLab.exe'))) {
    $dst = Join-Path $Stage 'MicLab'; New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $micTmp '*') $dst -Recurse -Force
    $micDecision = 'INCLUDED in <install>\MicLab\VaaniMicLab.exe (built cleanly)'
  } else {
    if ($IncludeMicLab -eq 'yes') { throw 'VaaniMicLab does not build cleanly and -IncludeMicLab yes was given' }
    $micDecision = "NOT included: src/VAANI.MicLab exists but did not build cleanly (exit $($script:micExit)) - the owner's ML agent is still working on it"
  }
  if (Test-Path $micTmp) { Remove-Item $micTmp -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host "  MicLab: $micDecision" -ForegroundColor Yellow


# --- offline payload helpers ---
function Get-Sha([string]$p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant() }
$manifestFiles = New-Object System.Collections.Generic.List[object]
function Add-Manifest([string]$Id, [string]$File, [string]$Dest, [string]$RelPath, [string]$Sha = '') {
  if (-not (Test-Path -LiteralPath $File)) { throw "payload file missing: $File" }
  if (-not $Sha) { $Sha = Get-Sha $File }
  $manifestFiles.Add([pscustomobject][ordered]@{ id = $Id; path = $RelPath; dest = $Dest; bytes = (Get-Item -LiteralPath $File).Length; sha256 = $Sha })
}
if (-not $VcRedist) {
  $VcRedist = Get-ChildItem 'C:\Program Files*\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC14*.CRT' -Directory -ErrorAction SilentlyContinue |
    Sort-Object { [version](Split-Path (Split-Path (Split-Path $_.FullName -Parent) -Parent) -Leaf) } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
$crt = @('vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'msvcp140_1.dll')
if (-not $VcRedist -or -not (Test-Path (Join-Path $VcRedist 'msvcp140.dll'))) { throw 'Visual C++ redist folder (Microsoft.VC14x.CRT, x64) not found: pass -VcRedist. onnxruntime and llama.cpp need msvcp140.dll app-local on a PC without the VC++ redistributable.' }
Write-Host "  Visual C++ runtime (app-local, redistributable): $VcRedist"

# --- voicemic: offline setup scripts + payload (private Python 3.12, packages, Shruti model, engine library) ---
Step 'voicemic setup + OFFLINE payload (tools\voicemic-sidecar\setup -> voicemic-setup, payload from this PC)'
$vmSrc = Join-Path $repo 'tools\voicemic-sidecar\setup'
$vmDst = Join-Path $Stage 'voicemic-setup'
$vmFiles = @('Setup-Voicemic.ps1', 'VoicemicCommon.ps1', 'verify_voicemic.py')
New-Item -ItemType Directory -Force $vmDst | Out-Null
foreach ($f in $vmFiles) {
  $src = Join-Path $vmSrc $f
  if (-not (Test-Path $src)) { throw "voicemic setup file missing: $src" }
  Copy-Item $src (Join-Path $vmDst $f) -Force
  Write-Host "  $f  $((Get-Item $src).Length) bytes"
}
if (-not (Test-Path (Join-Path $Stage 'voicemic-sidecar\server.py'))) { throw 'voicemic-sidecar\server.py missing from the publish output' }
$cfg = Get-Content (Join-Path $VoicemicVenv 'pyvenv.cfg') | Where-Object { $_ -match '^\s*home\s*=' } | Select-Object -First 1
$buildPy = Join-Path (($cfg -split '=', 2)[1].Trim()) 'python.exe'
if (-not (Test-Path $buildPy)) { throw "the base Python of $VoicemicVenv was not found: $buildPy" }
$vmPayload = Join-Path $vmDst 'payload'
& $buildPy -I (Join-Path $PSScriptRoot 'Build-Payload.py') --venv $VoicemicVenv --out $vmPayload --shruti $ShrutiModel --vcredist $VcRedist | ForEach-Object { Write-Host "  $_" }
if ($LASTEXITCODE -ne 0) { throw "Build-Payload.py failed ($LASTEXITCODE)" }
$vmMan = Get-Content (Join-Path $vmPayload 'voicemic-payload.json') -Raw | ConvertFrom-Json
foreach ($n in @('python-runtime.zip', 'site-packages.zip', 'shruti.cact', 'libcactus.dll', 'voicemic-payload.json')) {
  Add-Manifest ('voicemic_' + ($n -replace '[^A-Za-z0-9]', '_')) (Join-Path $vmPayload $n) 'app' ('voicemic-setup\payload\' + $n)
}
# the same offline check the installer runs, here with the build PC's own venv (Hugging Face offline): the sources really load
$eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$env:HF_HUB_OFFLINE = '1'
$vr = & (Join-Path $VoicemicVenv 'Scripts\python.exe') -I (Join-Path $vmSrc 'verify_voicemic.py') $ShrutiModel 2>&1 | ForEach-Object { "$_" }
$vrc = $LASTEXITCODE; $ErrorActionPreference = $eap
Write-Host "  source check: $($vr | Select-Object -Last 1)"
if ($vrc -ne 0) { throw 'the voicemic sources do not load offline on the build PC' }

# --- self brain payload (runtime wiring is a later task): llama.cpp CPU llama-server + model ---
Step "self brain: llama.cpp $LlamaBuild CPU x64 (hash-checked against the release zip) + $(Split-Path $SelfbrainModel -Leaf)"
$llDst = Join-Path $Stage 'selfbrain\llama'
New-Item -ItemType Directory -Force $llDst | Out-Null
$llZip = Join-Path $LlamaDir "llama-$LlamaBuild-bin-win-cpu-x64.zip"
$llBin = Join-Path $LlamaDir 'bin'
if (-not (Test-Path $llZip)) { throw "llama.cpp release zip missing: $llZip" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipSha = @{}
$z = [IO.Compression.ZipFile]::OpenRead($llZip)
try {
  foreach ($e in $z.Entries) {
    $s = $e.Open(); try { $sha = [Security.Cryptography.SHA256]::Create(); $zipSha[$e.FullName] = ([BitConverter]::ToString($sha.ComputeHash($s)) -replace '-', '').ToLowerInvariant() } finally { $s.Dispose() }
  }
} finally { $z.Dispose() }
$llFiles = @('llama-server.exe', 'llama-server-impl.dll', 'llama-common.dll', 'llama.dll', 'mtmd.dll', 'ggml.dll', 'ggml-base.dll', 'ggml-rpc.dll', 'libomp.dll', 'LICENSE-LLVM-OpenMP') +
  @(Get-ChildItem $llBin -Filter 'ggml-cpu-*.dll' | ForEach-Object Name)
foreach ($f in $llFiles) {
  $src = Join-Path $llBin $f
  if (-not (Test-Path $src)) { throw "llama.cpp file missing: $src" }
  $h = Get-Sha $src
  if (-not $zipSha.ContainsKey($f) -or $zipSha[$f] -ne $h) { throw "llama.cpp file $f does not match the release zip ($llZip)" }
  Copy-Item $src (Join-Path $llDst $f) -Force
  Add-Manifest ('llama_' + ($f -replace '[^A-Za-z0-9]', '_')) (Join-Path $llDst $f) 'app' ('selfbrain\llama\' + $f) $h
}
foreach ($f in $crt) { Copy-Item (Join-Path $VcRedist $f) (Join-Path $llDst $f) -Force; Add-Manifest ('llama_' + ($f -replace '[^A-Za-z0-9]', '_')) (Join-Path $llDst $f) 'app' ('selfbrain\llama\' + $f) }
Copy-Item (Join-Path $PSScriptRoot 'licenses\LICENSE-llama.cpp.txt') (Join-Path $llDst 'LICENSE-llama.cpp.txt') -Force
Add-Manifest 'llama_license' (Join-Path $llDst 'LICENSE-llama.cpp.txt') 'app' 'selfbrain\llama\LICENSE-llama.cpp.txt'
Write-Host "  $($llFiles.Count) llama.cpp files match the release zip; + app-local VC++ runtime + LICENSE-llama.cpp.txt"
$eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$llVer = (& (Join-Path $llDst 'llama-server.exe') --version 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
$llc = $LASTEXITCODE; $ErrorActionPreference = $eap
if ($llc -ne 0) { throw "the staged llama-server.exe does not run: $llVer" }
Write-Host "  llama-server --version: $(($llVer -split "`n" | Where-Object { $_ -match 'version' } | Select-Object -First 1))"
# owner 2026-12-17 (4 GB VRAM laptops): the CUDA 12.4 backend of the SAME build (ggml-cuda.dll + cuBLAS + cudart, taken straight from the two release zips). Vaani only uses it when
# llama-server --list-devices shows a card with room for the model (measured: 1.5-1.6 GB per 2B model, 0.11-0.18 s per call, 210 tok/s); no NVIDIA card / too little VRAM = the CPU, as before.
foreach ($cz in @(@{ Zip = "llama-$LlamaBuild-bin-win-cuda-12.4-x64.zip"; Files = @('ggml-cuda.dll') }, @{ Zip = 'cudart-llama-bin-win-cuda-12.4-x64.zip'; Files = @('cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll') })) {
  $czPath = Join-Path $LlamaDir $cz.Zip
  if (-not (Test-Path $czPath)) { throw "CUDA release zip missing: $czPath" }
  $czh = [IO.Compression.ZipFile]::OpenRead($czPath)
  try {
    foreach ($f in $cz.Files) {
      $ent = $czh.Entries | Where-Object { $_.FullName -eq $f } | Select-Object -First 1
      if (-not $ent) { throw "$f is not in $($cz.Zip)" }
      $dstF = Join-Path $llDst $f
      [IO.Compression.ZipFileExtensions]::ExtractToFile($ent, $dstF, $true)
      Add-Manifest ('llama_' + ($f -replace '[^A-Za-z0-9]', '_')) $dstF 'app' ('selfbrain\llama\' + $f) (Get-Sha $dstF)
    }
  } finally { $czh.Dispose() }
}
$cudaState = 'bundled: CUDA 12.4 (ggml-cuda.dll, cublas, cudart) of build ' + $LlamaBuild
$vulkan = @(Get-ChildItem $LlamaDir -Filter "llama-$LlamaBuild-bin-win-vulkan-x64.zip" -ErrorAction SilentlyContinue)
$vulkanState = if ($vulkan.Count -gt 0) { 'NOT bundled (measured slower than the CPU for the Qwen3.5-2B); ' + $cudaState } else { "missing: llama-$LlamaBuild-bin-win-vulkan-x64.zip is not on the build PC (not downloaded)" }
Write-Host "  Vulkan build: $vulkanState" -ForegroundColor Yellow

# --- big data files (installed into the data folder, kept on uninstall like other user data) ---
Step 'big data files: Whisper model, avatar VRM, self brain model (sizes + sha256)'
if (-not (Test-Path $WhisperModel) -or (Get-Item $WhisperModel).Length -ne $WhisperBytes) { throw "Whisper model missing or wrong size (expected $WhisperBytes bytes): $WhisperModel" }
if ((Split-Path $WhisperModel -Leaf) -notlike 'ggml-*.bin') { throw "the Whisper model must be named ggml-*.bin: $WhisperModel" }
if (-not (Test-Path $AvatarVrm) -or $AvatarVrm -notlike '*.vrm') { throw "avatar VRM missing: $AvatarVrm" }
if (-not (Test-Path $SelfbrainModel) -or (Get-Item $SelfbrainModel).Length -ne $SelfbrainBytes) { throw "self brain model missing or wrong size (expected $SelfbrainBytes bytes): $SelfbrainModel" }
$sbSha = Get-Sha $SelfbrainModel
if ($sbSha -ne $SelfbrainSha256) { throw "self brain model sha256 $sbSha, expected $SelfbrainSha256" }
Add-Manifest 'whisper_model' $WhisperModel 'models' (Split-Path $WhisperModel -Leaf)
Add-Manifest 'avatar_vrm' $AvatarVrm 'avatar' (Split-Path $AvatarVrm -Leaf)
Add-Manifest 'selfbrain_model' $SelfbrainModel 'models_selfbrain' (Split-Path $SelfbrainModel -Leaf) $sbSha
if (-not (Test-Path $TriageModel) -or (Get-Item $TriageModel).Length -ne $TriageBytes) { throw "generic 2B model missing or wrong size (expected $TriageBytes bytes): $TriageModel" }
$trSha = Get-Sha $TriageModel
if ($trSha -ne $TriageSha256) { throw "generic 2B model sha256 $trSha, expected $TriageSha256" }
if ((Split-Path $TriageModel -Leaf) -ne 'Qwen3.5-2B-Q4_K_M.gguf') { throw 'the generic 2B must be named Qwen3.5-2B-Q4_K_M.gguf (the name Vaani looks for)' }
Add-Manifest 'triage_model' $TriageModel 'models_selfbrain' (Split-Path $TriageModel -Leaf) $trSha
$manifestFiles | Where-Object { $_.dest -ne 'app' } | ForEach-Object { Write-Host ("  {0,-16} {1,14:N0}  {2}" -f $_.id, $_.bytes, $_.sha256) }
# --- CCTV vision models (owner 2026-12-15: "models in the installer: yes"): hash-checked against docs\MODELS.md, with their LICENSE files ---
Step "CCTV vision models (YOLOX-Nano Apache-2.0, YuNet MIT, SFace Apache-2.0) from $VisionModels"
$vision = [ordered]@{
  'yolox_nano.onnx' = 'c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d'
  'face_detection_yunet_2023mar.onnx' = '8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4'
  'face_recognition_sface_2021dec.onnx' = '0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79'
  'YOLOX_LICENSE.txt' = '0ec3668d3274bcf29e8a29e9576d5a2cd96fc78d3c5bec4387355a796e5d9088'
  'YUNET_LICENSE.txt' = 'c83b8120c50ccbd4c4f96edf53141bdd566ebb8f8e9227e415326aa1b1aba958'
  'SFACE_LICENSE.txt' = 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30'
}
$visDst = Join-Path $Stage 'models\vision'
New-Item -ItemType Directory -Force $visDst | Out-Null
foreach ($f in $vision.Keys) {
  $src = Join-Path $VisionModels $f
  if (-not (Test-Path -LiteralPath $src)) { throw "vision model missing: $src (tools\vision-models\Get-VisionModels.ps1 -Target $VisionModels)" }
  $h = Get-Sha $src
  if ($h -ne $vision[$f]) { throw "vision model $f has sha256 $h, docs\MODELS.md records $($vision[$f])" }
  Copy-Item -LiteralPath $src (Join-Path $visDst $f) -Force
  Add-Manifest ('vision_' + ($f -replace '[^A-Za-z0-9]', '_')) (Join-Path $visDst $f) 'app' ('models\vision\' + $f) $h
  Write-Host ("  {0,-38} {1,12:N0}  {2}" -f $f, (Get-Item -LiteralPath $src).Length, $h)
}
Copy-Item (Join-Path $PSScriptRoot 'Verify-Payload.ps1') (Join-Path $Stage 'Verify-Payload.ps1') -Force
Copy-Item (Join-Path $PSScriptRoot 'vaani-config.json') (Join-Path $Stage 'vaani-config.json') -Force   # default configuration (settings seeded once + voice tunables), read by Vaani at start
$manifest = [ordered]@{
  schema = 1; vaani_version = $version; built_utc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
  note = 'Everything Vaani needs is in the installer: nothing is downloaded at install time or at first run. dest: app = install folder, models / models_selfbrain / avatar = data folder.'
  llama_cpp = [ordered]@{ build = $LlamaBuild; variant = 'cpu-x64 + cuda-12.4 backend'; license = 'MIT'; vulkan = $vulkanState; release_zip_sha256 = (Get-Sha $llZip) }
  voicemic = [ordered]@{ python = $vmMan.python_version; engine_version = $vmMan.engine_version; engine_revision = $vmMan.engine_revision; versions = $vmMan.versions; packages = $vmMan.packages.Count }
  total_bytes = ($manifestFiles | Measure-Object -Property bytes -Sum).Sum
  files = $manifestFiles
}
[IO.File]::WriteAllText((Join-Path $Stage 'payload-manifest.json'), ($manifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
Write-Host ("  payload-manifest.json: {0} files, {1:N0} bytes" -f $manifestFiles.Count, $manifest.total_bytes)

# --- THIRD_PARTY.txt ---
Step 'THIRD_PARTY.txt'
$nuget = Join-Path $env:USERPROFILE '.nuget\packages'
$assets = Join-Path $repo 'src\VAANI.Shell\obj\project.assets.json'
$tp = New-Object System.Collections.Generic.List[string]
$tp.Add("Vaani $version - third-party components bundled in this installer")
$tp.Add("Generated by installer\Build-Installer.ps1 from the package metadata (nuspec) found in the NuGet cache. Vaani itself: MIT licence.")
$tp.Add('')
$tp.Add('== .NET runtime (self-contained, files in the install folder)')
$tp.Add('   Copyright (c) .NET Foundation and Contributors / Microsoft. MIT License. https://github.com/dotnet/runtime/blob/main/LICENSE.TXT')
$tp.Add('')
$tp.Add('== NuGet packages found in the build (id, version, authors, licence)')
if (Test-Path $assets) {
  $j = Get-Content $assets -Raw | ConvertFrom-Json
  $pk = foreach ($p in $j.libraries.PSObject.Properties) { if ($p.Value.type -eq 'package') { $p.Name } }
  foreach ($nm in ($pk | Sort-Object)) {
    $id, $ver = $nm -split '/', 2
    $nuspec = Join-Path $nuget ("{0}\{1}\{0}.nuspec" -f $id.ToLowerInvariant(), $ver)
    $lic = 'licence: see the package page on nuget.org'; $auth = ''
    if (Test-Path $nuspec) {
      [xml]$x = Get-Content $nuspec; $m = $x.package.metadata
      $auth = "$($m.authors)"
      if ($m.license) { $lic = "licence: $($m.license.'#text')" } elseif ($m.licenseUrl) { $lic = "licence: $($m.licenseUrl)" }
    }
    $tp.Add("   $id $ver - $auth - $lic")
  }
} else { $tp.Add('   (project.assets.json not found - package list unavailable)') }
$tp.Add('')
$tp.Add('Whisper.net / whisper.cpp / ggml (speech recognition engine): MIT. Bundled model ' + (Split-Path $WhisperModel -Leaf) + ' (OpenAI Whisper weights, MIT; ggml conversion by the whisper.cpp project).')
$tp.Add('NAudio (microphone capture): MIT.  ONNX Runtime: MIT.')
$tp.Add('Avatar model ' + (Split-Path $AvatarVrm -Leaf) + ': bundled as provided by the owner (VRM).')
$tp.Add('== OFFLINE payload (everything is in this installer; nothing is downloaded at install time or at first run)')
$tp.Add('voicemic ' + $vmMan.versions.voicemic + ' live speech engine (includes the Silero VAD model, MIT), in voicemic-setup\payload\site-packages.zip with its Python packages:')
$tp.Add('   ' + (($vmMan.packages | Sort-Object) -join ', '))
$tp.Add('   (each package keeps its own licence file inside its *.dist-info folder; every file was checked against the package RECORD sha256)')
$tp.Add('Python ' + $vmMan.python_version + ' (python.org CPython, PSF License; LICENSE.txt inside voicemic-setup\payload\python-runtime.zip).')
$tp.Add('Shruti speech model (shruti.cact) and the Cactus engine library libcactus.dll ' + $vmMan.engine_version + ' (cactus-compute), as cached on the build PC.')
$tp.Add('Microsoft Visual C++ runtime (msvcp140*.dll, vcruntime140*.dll) from the Visual Studio redist folder, app-local next to Python and llama.cpp (redistributable).')
$tp.Add('NVIDIA CUDA 12.4 runtime libraries (cudart64_12.dll, cublas64_12.dll, cublasLt64_12.dll; redistributable under the NVIDIA CUDA Toolkit EULA) and ggml-cuda.dll of llama.cpp ' + $LlamaBuild + ' (MIT), selfbrain\llama; used only when an NVIDIA GPU with enough free memory is present.')
$tp.Add('llama.cpp ' + $LlamaBuild + ' CPU x64 (selfbrain\llama, MIT, LICENSE-llama.cpp.txt; libomp.dll: LICENSE-LLVM-OpenMP). Vulkan build: ' + $vulkanState + '.')
$tp.Add('Self brain model ' + (Split-Path $SelfbrainModel -Leaf) + ' (Qwen3.5-2B fine-tuned with LoRA on Vaani window-work data, GGUF Q4_K_M) - licence: see the model card of the Qwen3.5 release it is derived from.')
$tp.Add('')
$tp.Add('== CCTV vision models (in models\vision; sources, licenses and SHA-256: docs\MODELS.md of the Vaani repository)')
$tp.Add('YOLOX-Nano person detector, yolox_nano.onnx (Megvii, https://github.com/Megvii-BaseDetection/YOLOX) - Apache License 2.0, text in models\vision\YOLOX_LICENSE.txt.')
$tp.Add('YuNet face detector, face_detection_yunet_2023mar.onnx (OpenCV Zoo, Copyright (c) 2020 Shiqi Yu) - MIT License, text in models\vision\YUNET_LICENSE.txt.')
$tp.Add('SFace face recognition, face_recognition_sface_2021dec.onnx (OpenCV Zoo) - Apache License 2.0, text in models\vision\SFACE_LICENSE.txt.')
Set-Content (Join-Path $Stage 'THIRD_PARTY.txt') $tp -Encoding utf8
$tp | ForEach-Object { Write-Host "  $_" }

# --- build info ---
$bi = @("Vaani $version", "git: $sha$dirty", "built (UTC): $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ss'))Z", "MicLab: $micDecision", 'signing: unsigned (no code-signing certificate)',
  ("offline payload: {0} files, {1:N0} bytes (payload-manifest.json)" -f $manifestFiles.Count, $manifest.total_bytes), "llama.cpp: $LlamaBuild cpu-x64; vulkan: $vulkanState")
Set-Content (Join-Path $Stage 'BUILDINFO.txt') $bi -Encoding utf8

# --- art + ISCC ---
Step 'wizard art'
$art = Join-Path $PSScriptRoot 'art'
& (Join-Path $PSScriptRoot 'make-art.ps1') -OutDir $art

Step 'Inno Setup (disk spanning: Vaani-Setup-<version>.exe + -1.bin)'
Get-ChildItem $OutDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "Vaani-Setup-$version*" -or $_.Name -eq 'SHA256SUMS.txt' } | Remove-Item -Force
$wm = $manifestFiles | Where-Object { $_.id -eq 'whisper_model' }; $av = $manifestFiles | Where-Object { $_.id -eq 'avatar_vrm' }; $sb = $manifestFiles | Where-Object { $_.id -eq 'selfbrain_model' }; $tr = $manifestFiles | Where-Object { $_.id -eq 'triage_model' }
Invoke-Locked {
  & $Iscc /Q "/DStage=$Stage" "/DAppVersion=$version" "/DOutDir=$OutDir" "/DArtDir=$art" `
    "/DWhisperModel=$WhisperModel" "/DWhisperName=$($wm.path)" "/DWhisperBytes=$($wm.bytes)" "/DWhisperSha=$($wm.sha256)" `
    "/DAvatarVrm=$AvatarVrm" "/DAvatarName=$($av.path)" "/DAvatarBytes=$($av.bytes)" "/DAvatarSha=$($av.sha256)" `
    "/DSelfbrainModel=$SelfbrainModel" "/DSelfbrainName=$($sb.path)" "/DSelfbrainBytes=$($sb.bytes)" "/DSelfbrainSha=$($sb.sha256)" `
    "/DTriageModel=$TriageModel" "/DTriageName=$($tr.path)" "/DTriageBytes=$($tr.bytes)" "/DTriageSha=$($tr.sha256)" `
    (Join-Path $PSScriptRoot 'Vaani.iss')
  if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }
}
$exe = Join-Path $OutDir "Vaani-Setup-$version.exe"
if (-not (Test-Path $exe)) { throw "installer not produced: $exe" }
$set = @(Get-Item $exe) + @(Get-ChildItem $OutDir -Filter "Vaani-Setup-$version-*.bin" | Sort-Object Name)
$sums = New-Object System.Collections.Generic.List[string]
Write-Host ''
foreach ($f in $set) {
  $h = Get-Sha $f.FullName
  Set-Content "$($f.FullName).sha256" "$h  $($f.Name)" -Encoding ascii
  $sums.Add("$h  $($f.Name)")
  Write-Host ("{0,-34} {1,15:N0} bytes  {2}" -f $f.Name, $f.Length, $h)
}
Set-Content (Join-Path $OutDir 'SHA256SUMS.txt') $sums -Encoding ascii
Write-Host ("Total: {0:N0} bytes in {1} files. Copy the WHOLE folder {2} (all Vaani-Setup-{3}* files side by side) and run Vaani-Setup-{3}.exe." -f ($set | Measure-Object Length -Sum).Sum, $set.Count, $OutDir, $version)
Write-Host "MicLab:    $micDecision"
