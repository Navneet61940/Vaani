<#
 Verify-Payload.ps1 - checks the files the Vaani installer laid down against payload-manifest.json (next to Vaani.exe): every file's size
 and sha256. Offline, read-only except for the result file. Run by the installer after the copy; can be run by hand any time:
   powershell -NoProfile -ExecutionPolicy Bypass -File "<install folder>\Verify-Payload.ps1"
 Folders (same rules as the installer and the app): app = this script's folder; models = VAANI_MODELS_DIR, else <data>\models;
 avatar = <data>\avatar; data = VAANI_DATA_DIR, else %LOCALAPPDATA%\Vaani. Parameters override them.
 Writes <data>\logs\payload-verify-result.json: {"state":"ok|failed","checked":n,"failed":["<id>",...],"at":"...","source":"..."}
 (ids only, no paths) and prints one line per file. Exit 0 = all files match, 1 = something is missing or different.
#>
[CmdletBinding()]
param(
    [string]$AppDir = '',
    [string]$DataDir = '',
    [string]$ModelsDir = '',
    [string]$AvatarDir = '',
    [string]$ResultFile = '',
    [ValidateSet('installer', 'manual')][string]$Source = 'manual'
)
$ErrorActionPreference = 'Stop'
if (-not $AppDir) { $AppDir = Split-Path -Parent $MyInvocation.MyCommand.Path }   # $PSScriptRoot is empty in a param default on Windows PowerShell 5.1
if (-not $DataDir) { $DataDir = $(if ($env:VAANI_DATA_DIR) { $env:VAANI_DATA_DIR } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Vaani' }) }
if (-not $ModelsDir) { $ModelsDir = $(if ($env:VAANI_MODELS_DIR) { $env:VAANI_MODELS_DIR } else { Join-Path $DataDir 'models' }) }
if (-not $AvatarDir) { $AvatarDir = Join-Path $DataDir 'avatar' }
if (-not $ResultFile) { $ResultFile = Join-Path $DataDir 'logs\payload-verify-result.json' }
$dirs = @{ app = $AppDir; models = $ModelsDir; models_selfbrain = (Join-Path $ModelsDir 'selfbrain'); avatar = $AvatarDir }

$manifest = Get-Content -LiteralPath (Join-Path $AppDir 'payload-manifest.json') -Raw | ConvertFrom-Json
$failed = New-Object Collections.Generic.List[string]
$checked = 0
foreach ($f in $manifest.files) {
    $base = $dirs[[string]$f.dest]
    if (-not $base) { $failed.Add([string]$f.id); Write-Output ("FAIL {0}: unknown destination {1}" -f $f.id, $f.dest); continue }
    $p = Join-Path $base ([string]$f.path)
    $checked++
    if (-not (Test-Path -LiteralPath $p)) { $failed.Add([string]$f.id); Write-Output ("FAIL {0}: missing" -f $f.id); continue }
    $len = (Get-Item -LiteralPath $p).Length
    if ($len -ne [long]$f.bytes) { $failed.Add([string]$f.id); Write-Output ("FAIL {0}: {1} bytes, expected {2}" -f $f.id, $len, $f.bytes); continue }
    $h = (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($h -ne [string]$f.sha256) { $failed.Add([string]$f.id); Write-Output ("FAIL {0}: sha256 differs" -f $f.id); continue }
    Write-Output ("ok   {0}  {1:N0} bytes" -f $f.id, $len)
}
$state = $(if ($failed.Count -eq 0) { 'ok' } else { 'failed' })
$o = [ordered]@{ state = $state; checked = $checked; failed = @($failed); at = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); source = $Source }
try {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ResultFile) | Out-Null
    [IO.File]::WriteAllText($ResultFile, ($o | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
} catch { Write-Output ('the result file could not be written: ' + $_.Exception.Message) }
Write-Output ("PAYLOAD {0}: {1} files checked, {2} failed" -f $state.ToUpperInvariant(), $checked, $failed.Count)
exit $(if ($failed.Count -eq 0) { 0 } else { 1 })
