<#
 Setup-Voicemic.ps1 - sets up the voicemic live speech engine for Vaani, for THIS Windows user, FULLY OFFLINE from the files the
 installer laid down in <install folder>\voicemic-setup\payload. No internet, no administrator rights, no permission prompt (UAC),
 no winget, no registry change (Windows long paths are not needed: every path it creates stays far below 260 characters).
   payload\python-runtime.zip   a private CPython 3.12 (python.org build, PSF licence)  -> %USERPROFILE%\.voicemic\python312
   payload\site-packages.zip    voicemic[all] + cactus-compute, onnxruntime, sounddevice, numpy, huggingface_hub, websockets ...
                                -> %USERPROFILE%\.voicemic\venv (a venv made with that Python; Vaani finds venv\Scripts\python.exe by itself)
   payload\shruti.cact          the Shruti model -> %USERPROFILE%\.voicemic\shruti.cact
   payload\libcactus.dll        the speech engine library -> the exact cache folder cactus-compute uses
                                (%USERPROFILE%\.cache\cactus\engine\<version>\<revision>, or under XDG_CACHE_HOME)
   payload\voicemic-payload.json  sizes + sha256 of these four files (checked before anything is copied) and the engine version
 Then an OFFLINE self-test (Hugging Face / pip offline, no network needed): loads the model the way Vaani does and runs a short WAV made
 with a Windows voice through the live pipeline; the first partial (live) text must appear.

 Run by hand:   powershell -ExecutionPolicy Bypass -File .\Setup-Voicemic.ps1        (Start Menu: "Vaani - Set up live speech")
 Installer:     -Silent -Source installer -LogFile <f> -StatusFile <f> -ResultFile <f> -CancelFile <f>   (no window, no prompt)
 Detection:     -DetectOnly -ResultFile <f>   writes payload= / venv= / model= / engine= lines and exits 0 (changes nothing).
 Tests:         -PayloadDir <folder> -Root <folder> -NoWavTest
 Dry run:       -DryRun checks the payload and the path length only, changes nothing in the profile (result: skipped / dry_run).

 Exit codes: 0 ready, 2 bad parameters, 11 payload missing or damaged, 12 the private Python could not be unpacked or does not start,
             13 the venv / packages could not be made, 14 the user folder path is too long, 15 model copy wrong, 16 engine library wrong,
             17 offline self-test failed, 30 cancelled, 31 overall time limit.
 Every run writes a log (default %LOCALAPPDATA%\Vaani\logs\voicemic-setup-<time>.log, profile paths shown as %USERPROFILE%) and
 a small state file voicemic-setup-result.json next to it (state ok / failed / skipped, step name, exit code, time: no text, no paths)
 that Vaani's diagnostics report.
#>
[CmdletBinding()]
param(
    [string]$PayloadDir = '',
    [string]$Root = '',
    [switch]$Silent,
    [string]$LogFile = '',
    [string]$StatusFile = '',
    [string]$ResultFile = '',
    [string]$CancelFile = '',
    [switch]$DetectOnly,
    [ValidateSet('installer', 'manual', 'startmenu', 'test')][string]$Source = 'manual',
    [ValidateSet('en', 'hi')][string]$Language = 'en',
    [switch]$NoWavTest,
    [switch]$DryRun,
    [int]$TotalTimeoutSec = 900,
    [int]$MaxPath = 250
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'VoicemicCommon.ps1')

# offline, for this process and every child (python): no Hugging Face, no pip index, no telemetry
foreach ($kv in @(@('HF_HUB_OFFLINE', '1'), @('TRANSFORMERS_OFFLINE', '1'), @('HF_HUB_DISABLE_TELEMETRY', '1'), @('CACTUS_TELEMETRY', '0'),
                  @('PIP_NO_INDEX', '1'), @('PIP_NO_INPUT', '1'), @('PYTHONNOUSERSITE', '1'))) { [Environment]::SetEnvironmentVariable($kv[0], $kv[1], 'Process') }

$script:VmSilent = [bool]$Silent
$script:VmStatusFile = $StatusFile
$script:VmCancelFile = $CancelFile
$script:VmDeadline = (Get-Date).AddSeconds([Math]::Max(60, $TotalTimeoutSec))
if (-not $PayloadDir) { $PayloadDir = Join-Path $PSScriptRoot 'payload' }
if (-not $Root) { $Root = Join-Path $env:USERPROFILE '.voicemic' }
$logs = Join-Path (Get-VmVaaniDataRoot) 'logs'
if (-not $LogFile) { $LogFile = Join-Path $logs ('voicemic-setup-' + (Get-VmStamp) + '.log') }
if (-not $ResultFile -and -not $DetectOnly) { $ResultFile = Join-Path $logs 'voicemic-setup-result.json' }
try { New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LogFile) | Out-Null } catch { }
$script:VmLogFile = $LogFile

$steps = @{ 2 = 'parameters'; 11 = 'payload'; 12 = 'python'; 13 = 'venv'; 14 = 'path'; 15 = 'model'; 16 = 'engine'; 17 = 'verify'; 30 = 'cancelled'; 31 = 'timeout' }

function Write-Result([string]$State, [string]$Step, [int]$Code) {
    if (-not $ResultFile) { return }
    $o = [ordered]@{ state = $State; step = $Step; exit_code = $Code; at = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); source = $Source }
    try {
        $dir = Split-Path -Parent $ResultFile
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        [IO.File]::WriteAllText($ResultFile, ($o | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
    } catch { }
}

function Exit-Setup([int]$Code) {
    if ($Source -eq 'startmenu' -and -not $Silent) { try { Write-Host ''; [void](Read-Host 'Press Enter to close this window') } catch { } }
    exit $Code
}

function Stop-Setup([int]$Code, [string]$Message) {
    $step = $steps[$Code]; if (-not $step) { $step = 'unknown' }
    if (Test-VmCancelled) { $Code = 30; $step = 'cancelled'; $Message = 'The setup was cancelled. Vaani keeps using Whisper; run "Vaani - Set up live speech" from the Start Menu later (no internet needed).' }
    elseif ((Get-Date) -gt $script:VmDeadline) { $Code = 31; $step = 'timeout'; $Message = "The setup took longer than $TotalTimeoutSec s and was stopped. Vaani keeps using Whisper; run 'Vaani - Set up live speech' from the Start Menu later." }
    Write-VmStatus ('Not finished: ' + $Message)
    Write-VmInfo ("FAILED (step $step, exit $Code): $Message") 'Red'
    Write-VmInfo 'Vaani is installed and works with Whisper (words appear after you stop speaking). Nothing was downloaded.'
    Write-VmInfo ('Log: ' + (Format-VmRedacted $script:VmLogFile))
    Write-Result 'failed' $step $Code
    Exit-Setup $Code
}

function Test-Stop { if ((Test-VmCancelled) -or ((Get-Date) -gt $script:VmDeadline)) { Stop-Setup 30 'stopped' } }

Write-VmLog ("voicemic setup (offline): source=$Source, silent=$Silent, root=$Root, payload=$PayloadDir, detect only=$DetectOnly")
$venv = Join-Path $Root 'venv'
$venvPy = Join-Path $venv 'Scripts\python.exe'
$pyDir = Join-Path $Root 'python312'
$pyExe = Join-Path $pyDir 'python.exe'
$model = Join-Path $Root 'shruti.cact'
$manifestFile = Join-Path $PayloadDir 'voicemic-payload.json'

# ---------------------------------------------------------------- detection only (changes nothing) ----------------------------------------------------------------
if ($DetectOnly) {
    $d = [ordered]@{
        payload = $(if (Test-Path -LiteralPath $manifestFile) { '1' } else { '0' })
        venv = $(if (Test-Path -LiteralPath $venvPy) { '1' } else { '0' })
        model = $(if (Test-Path -LiteralPath $model) { '1' } else { '0' })
        python_private = $(if (Test-Path -LiteralPath $pyExe) { '1' } else { '0' })
    }
    Write-VmKeyValueFile $ResultFile $d
    Write-VmLog ('detect: ' + (($d.Keys | ForEach-Object { "$_=$($d[$_])" }) -join ', '))
    $d.Keys | ForEach-Object { [Console]::Out.WriteLine("$_=$($d[$_])") }
    exit 0
}

# ---------------------------------------------------------------- 1/6 the payload in the install folder ----------------------------------------------------------------
Write-VmStatus '1/6 Checking the speech engine files in the install folder'
if (-not (Test-Path -LiteralPath $manifestFile)) { Stop-Setup 11 "the speech engine files are not in the install folder (voicemic-setup\payload\voicemic-payload.json is missing). Run the Vaani setup again." }
try { $man = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json } catch { Stop-Setup 11 ('voicemic-payload.json cannot be read: ' + $_.Exception.Message) }
$need = @('python-runtime.zip', 'site-packages.zip', 'shruti.cact', 'libcactus.dll')
foreach ($n in $need) {
    Test-Stop
    $spec = $man.files.$n
    $p = Join-Path $PayloadDir $n
    if (-not $spec) { Stop-Setup 11 "voicemic-payload.json does not describe $n" }
    if (-not (Test-Path -LiteralPath $p)) { Stop-Setup 11 "the file $n is missing from the install folder. Run the Vaani setup again." }
    $len = (Get-Item -LiteralPath $p).Length
    if ($len -ne [long]$spec.bytes) { Stop-Setup 11 "the file $n has $len bytes, expected $($spec.bytes) (damaged copy). Run the Vaani setup again." }
    $h = Get-VmSha256 $p
    if ($h -ne $spec.sha256) { Stop-Setup 11 "the file $n is damaged (sha256 differs). Run the Vaani setup again." }
    Write-VmInfo ("  $n  {0:N0} bytes  sha256 ok" -f $len)
}
$longest = [int]$man.longest_relative_path_under_voicemic_root
$fullRoot = [IO.Path]::GetFullPath($Root)
if (($fullRoot.Length + 1 + $longest) -gt $MaxPath) {
    Stop-Setup 14 ("the user folder path is too long for the speech engine files ($($fullRoot.Length + 1 + $longest) characters would be needed, the safe limit is $MaxPath). Vaani keeps using Whisper.")
}
Write-VmInfo ("longest path that will be created: {0} characters (limit {1})" -f ($fullRoot.Length + 1 + $longest), $MaxPath)
if ($DryRun) {
    Write-VmStatus 'Dry run: the speech engine files are complete; nothing was changed in the user profile'
    Write-Result 'skipped' 'dry_run' 0
    Exit-Setup 0
}
try { New-Item -ItemType Directory -Force -Path $Root | Out-Null } catch { Stop-Setup 12 ("could not create $Root : " + $_.Exception.Message) }

# ---------------------------------------------------------------- 2/6 the private Python ----------------------------------------------------------------
Write-VmStatus '2/6 Unpacking the private Python 3.12 (no internet)'
Test-Stop
$pySha = $man.files.'python-runtime.zip'.sha256
$pyMarker = Join-Path $pyDir 'vaani-payload.sha256'
$py = $null
if ((Test-Path -LiteralPath $pyMarker) -and ((Get-Content -LiteralPath $pyMarker -Raw).Trim() -eq $pySha)) {
    $py = Test-VmPythonCandidate $pyExe
    if ($py) { Write-VmInfo 'the private Python is already there (same version), reusing it' }
}
if (-not $py) {
    $tmp = $pyDir + '.new'
    try {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
        Expand-VmZip (Join-Path $PayloadDir 'python-runtime.zip') $tmp
        if (Test-Path -LiteralPath $pyDir) { Remove-Item -LiteralPath $pyDir -Recurse -Force }
        Rename-Item -LiteralPath $tmp -NewName (Split-Path -Leaf $pyDir)
        [IO.File]::WriteAllText($pyMarker, $pySha, (New-Object Text.UTF8Encoding($false)))
    } catch { Stop-Setup 12 ('the private Python could not be unpacked: ' + $_.Exception.Message) }
    $py = Test-VmPythonCandidate $pyExe
    if (-not $py) { Stop-Setup 12 'the private Python does not start (python.exe failed its version check)' }
}
Write-VmInfo ('private Python ' + $py.Version + ': ' + (Format-VmRedacted $pyExe))

# ---------------------------------------------------------------- 3/6 the venv with the packages ----------------------------------------------------------------
Write-VmStatus '3/6 Making the voicemic venv and unpacking its packages (no internet, no pip download)'
Test-Stop
$spSha = $man.files.'site-packages.zip'.sha256
$venvMarker = Join-Path $venv 'vaani-payload.sha256'
$venvKey = $pySha + ' ' + $spSha
$venvOk = $false
if ((Test-Path -LiteralPath $venvMarker) -and ((Get-Content -LiteralPath $venvMarker -Raw).Trim() -eq $venvKey) -and (Test-VmPythonCandidate $venvPy)) {
    $venvOk = $true
    Write-VmInfo 'the voicemic venv is already there (same packages), reusing it'
}
if (-not $venvOk) {
    if (Test-Path -LiteralPath $venv) {
        Write-VmInfo 'replacing the existing voicemic venv with the packages from this Vaani version'
        try { Remove-Item -LiteralPath $venv -Recurse -Force } catch { Stop-Setup 13 ('the old venv could not be removed (is Vaani or voicemic still running?): ' + $_.Exception.Message) }
    }
    $r = Invoke-VmProcess -Exe $pyExe -ArgList @('-I', '-m', 'venv', '--without-pip', $venv) -TimeoutSec 300
    if ($r.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $venvPy)) { Stop-Setup 13 ('the venv could not be made: ' + $(if ($r.TimedOut) { 'it took too long' } else { $r.LastError })) }
    Test-Stop
    try { Expand-VmZip (Join-Path $PayloadDir 'site-packages.zip') (Join-Path $venv 'Lib\site-packages') }
    catch { Stop-Setup 13 ('the packages could not be unpacked: ' + $_.Exception.Message) }
    [IO.File]::WriteAllText($venvMarker, $venvKey, (New-Object Text.UTF8Encoding($false)))
}
$r = Invoke-VmProcess -Exe $venvPy -ArgList @('-I', (Join-Path $PSScriptRoot 'verify_voicemic.py'), $model, '--import-only') -TimeoutSec 180
if ($r.ExitCode -ne 0) { Stop-Setup 13 ('the packages do not import: ' + (($r.Output | Where-Object { $_ -like 'VERIFY*' } | Select-Object -First 1), $r.LastError -join ' ')) }
Write-VmInfo (($r.Output | Where-Object { $_ -like 'VERIFY OK*' } | Select-Object -First 1))

# ---------------------------------------------------------------- 4/6 the Shruti model ----------------------------------------------------------------
Write-VmStatus '4/6 Copying the Shruti speech model (about 30 MB)'
Test-Stop
$mSpec = $man.files.'shruti.cact'
if ((Test-Path -LiteralPath $model) -and ((Get-Item -LiteralPath $model).Length -eq [long]$mSpec.bytes) -and ((Get-VmSha256 $model) -eq $mSpec.sha256)) {
    Write-VmInfo 'the Shruti model is already there (same file)'
} else {
    try { Copy-VmFileChecked (Join-Path $PayloadDir 'shruti.cact') $model $mSpec.sha256 } catch { Stop-Setup 15 ('the model could not be copied: ' + $_.Exception.Message) }
}
Write-VmInfo ('model: ' + (Format-VmRedacted $model) + (' ({0:N0} bytes, sha256 ok)' -f (Get-Item -LiteralPath $model).Length))

# ---------------------------------------------------------------- 5/6 the engine library in cactus-compute's cache ----------------------------------------------------------------
Write-VmStatus '5/6 Placing the speech engine library where the engine looks for it'
Test-Stop
$q = "import json; from cactus.agent import fetch; print(json.dumps({'dir': fetch.engine_cache_dir(), 'lib': fetch.lib_name(), 'v': fetch.ENGINE_VERSION, 'r': fetch.ENGINE_REVISION}))"
$r = Invoke-VmProcess -Exe $venvPy -ArgList @('-I', '-c', $q) -TimeoutSec 120
$info = $null
try { $info = ($r.Output | Where-Object { $_ -like '{*' } | Select-Object -Last 1) | ConvertFrom-Json } catch { }
if ($r.ExitCode -ne 0 -or -not $info) { Stop-Setup 16 ('the engine cache folder could not be found: ' + $r.LastError) }
if ($info.v -ne $man.engine_version -or $info.r -ne $man.engine_revision) { Stop-Setup 16 ("the engine library in the payload is for $($man.engine_version)/$($man.engine_revision), the installed cactus-compute wants $($info.v)/$($info.r)") }
$libDst = Join-Path $info.dir $info.lib
$lSpec = $man.files.'libcactus.dll'
if ((Test-Path -LiteralPath $libDst) -and ((Get-VmSha256 $libDst) -eq $lSpec.sha256)) {
    Write-VmInfo 'the engine library is already in the cache (same file)'
} else {
    try { Copy-VmFileChecked (Join-Path $PayloadDir 'libcactus.dll') $libDst $lSpec.sha256 } catch { Stop-Setup 16 ('the engine library could not be copied: ' + $_.Exception.Message) }
}
Write-VmInfo ('engine library: ' + (Format-VmRedacted $libDst) + " (engine $($info.v), sha256 ok)")

# ---------------------------------------------------------------- 6/6 offline self-test ----------------------------------------------------------------
Write-VmStatus '6/6 Offline test: loading the model and making live text from a test recording'
Test-Stop
$wav = $null
if (-not $NoWavTest) {
    $wav = Join-Path ([IO.Path]::GetTempPath()) ('vaani-voicemic-test-' + (Get-VmStamp) + '.wav')
    $why = New-VmTestWav $wav 'Hello Vaani, what time is it now? Please open the calendar.'
    if ($why) { Write-VmInfo ("the live-text test cannot run: $why (the model load is still tested)") 'Yellow'; $wav = $null }
}
$vargs = @('-I', (Join-Path $PSScriptRoot 'verify_voicemic.py'), $model)
if ($wav) { $vargs += @('--wav', $wav, '--language', $Language) }
$r = Invoke-VmProcess -Exe $venvPy -ArgList $vargs -TimeoutSec 300
if ($wav) { try { Remove-Item -LiteralPath $wav -Force } catch { } }
$okLine = ($r.Output | Where-Object { $_ -like 'VERIFY OK*' } | Select-Object -First 1)
if ($r.ExitCode -ne 0 -or -not $okLine) {
    $bad = ($r.Output | Where-Object { $_ -like 'VERIFY FAILED*' } | Select-Object -First 1)
    Stop-Setup 17 ('the offline test failed: ' + $(if ($bad) { $bad } elseif ($r.TimedOut) { 'it took too long' } else { $r.LastError }))
}
Write-VmInfo $okLine 'Green'
Write-Result 'ok' $(if ($wav -or $NoWavTest) { 'done' } else { 'done_no_wav' }) 0

Write-VmStatus 'Live speech engine (voicemic) is ready'
Write-VmInfo ''
Write-VmInfo "DONE (offline). Vaani finds it by itself: when Vaani starts it asks once whether to use it (or Settings > Speech > Speech recognition engine = voicemic, then 'Check engine')." 'Green'
Write-VmInfo ('Python for Vaani: ' + (Format-VmRedacted $venvPy))
Write-VmInfo ('Log: ' + (Format-VmRedacted $script:VmLogFile))
Exit-Setup 0
