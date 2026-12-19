# VoicemicCommon.ps1 - helpers for Setup-Voicemic.ps1 (the offline voicemic setup). Dot-sourced, never run alone.
# Windows PowerShell 5.1 compatible, ASCII only. Nothing here uses the network.

$script:VmLogFile = ''
$script:VmStatusFile = ''
$script:VmCancelFile = ''
$script:VmSilent = $false
$script:VmDeadline = [DateTime]::MaxValue

function Get-VmVaaniDataRoot {
    $o = $env:VAANI_DATA_DIR
    if ($o -and $o.Trim().Length -gt 0) { return [IO.Path]::GetFullPath($o.Trim()) }
    return (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Vaani')
}

function Get-VmStamp { return (Get-Date).ToString('yyyyMMdd-HHmmss') }

# Log lines carry the profile placeholder instead of the user's real folder (the same rule as Vaani's diagnostics).
function Format-VmRedacted([string]$Text) {
    if ($null -eq $Text) { return '' }
    $t = $Text
    foreach ($pair in @(@($env:LOCALAPPDATA, '%LOCALAPPDATA%'), @($env:APPDATA, '%APPDATA%'), @($env:USERPROFILE, '%USERPROFILE%'))) {
        $v = $pair[0]
        if ($v -and $v.Length -gt 3) { $t = $t.Replace($v, $pair[1]) }
    }
    return $t
}

function Write-VmLog([string]$Message) {
    if (-not $script:VmLogFile) { return }
    $line = '{0} {1}' -f (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss'), (Format-VmRedacted $Message)
    try { [IO.File]::AppendAllText($script:VmLogFile, $line + "`r`n", (New-Object Text.UTF8Encoding($false))) } catch { }
}

# One short line of progress: the status file (the installer shows it), stdout as "STATUS: ..." (the installer reads it live) and the log.
function Write-VmStatus([string]$Message) {
    Write-VmLog ('STATUS ' + $Message)
    if ($script:VmStatusFile) { try { [IO.File]::WriteAllText($script:VmStatusFile, $Message, (New-Object Text.UTF8Encoding($false))) } catch { } }
    if ($script:VmSilent) { [Console]::Out.WriteLine('STATUS: ' + $Message) }
    else { Write-Host ''; Write-Host ('== ' + $Message) -ForegroundColor Cyan }
}

function Write-VmInfo([string]$Message, [string]$Color = '') {
    Write-VmLog $Message
    if ($script:VmSilent) { [Console]::Out.WriteLine($Message) }
    elseif ($Color) { Write-Host $Message -ForegroundColor $Color }
    else { Write-Host $Message }
}

function Test-VmCancelled { return ($script:VmCancelFile -and (Test-Path -LiteralPath $script:VmCancelFile)) }

# Quotes one argument for a Windows command line (CommandLineToArgvW rules).
function ConvertTo-VmArg([string]$Arg) {
    if ($null -eq $Arg) { return '""' }
    if ($Arg.Length -gt 0 -and $Arg -notmatch '[\s"]') { return $Arg }
    $sb = New-Object Text.StringBuilder
    [void]$sb.Append('"')
    $bs = 0
    foreach ($ch in $Arg.ToCharArray()) {
        if ($ch -eq '\') { $bs++; continue }
        if ($ch -eq '"') { [void]$sb.Append('\' * ($bs * 2 + 1)); [void]$sb.Append('"'); $bs = 0; continue }
        if ($bs -gt 0) { [void]$sb.Append('\' * $bs); $bs = 0 }
        [void]$sb.Append($ch)
    }
    if ($bs -gt 0) { [void]$sb.Append('\' * ($bs * 2)) }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Stop-VmTree([int]$ProcessId) {
    try { & "$env:SystemRoot\System32\taskkill.exe" /PID $ProcessId /T /F 2>&1 | Out-Null } catch { }
}

# Runs a program with a time limit, without a window, reading its output live. Every line goes to the log; $OnLine (optional) sees each line
# (used to turn pip's "Downloading ..." into a status line). A cancel file or the overall deadline stops the whole process tree.
# Returns ExitCode (-1 when stopped), TimedOut, Cancelled, Output (all lines), LastError (last non-empty stderr line).
function Invoke-VmProcess {
    param(
        [Parameter(Mandatory = $true)][string]$Exe,
        [string[]]$ArgList = @(),
        [int]$TimeoutSec = 600,
        [hashtable]$Environment = @{},
        [scriptblock]$OnLine = $null,
        [string]$WorkingDirectory = ''
    )
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.Arguments = (($ArgList | ForEach-Object { ConvertTo-VmArg $_ }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }
    $psi.EnvironmentVariables['PYTHONIOENCODING'] = 'utf-8'
    $psi.EnvironmentVariables['PYTHONUTF8'] = '1'
    foreach ($k in $Environment.Keys) { $psi.EnvironmentVariables[$k] = [string]$Environment[$k] }
    Write-VmLog ('run: ' + $Exe + ' ' + $psi.Arguments)
    $p = New-Object Diagnostics.Process
    $p.StartInfo = $psi
    try { [void]$p.Start() } catch {
        Write-VmLog ('could not start: ' + $_.Exception.Message)
        return [pscustomobject]@{ ExitCode = -2; TimedOut = $false; Cancelled = $false; Output = @(); LastError = ('could not start ' + [IO.Path]::GetFileName($Exe) + ': ' + $_.Exception.Message) }
    }
    $limit = (Get-Date).AddSeconds([Math]::Max(1, $TimeoutSec))
    if ($script:VmDeadline -lt $limit) { $limit = $script:VmDeadline }
    $lines = New-Object Collections.Generic.List[string]
    $lastErr = ''
    $tOut = $p.StandardOutput.ReadLineAsync()
    $tErr = $p.StandardError.ReadLineAsync()
    $timedOut = $false; $cancelled = $false; $killedAt = $null
    while ($tOut -or $tErr) {
        $moved = $false
        if ($tOut -and $tOut.IsCompleted) {
            $l = $tOut.Result
            if ($null -eq $l) { $tOut = $null } else { $lines.Add($l); Write-VmLog ('  | ' + $l); if ($OnLine) { try { & $OnLine $l } catch { } }; $tOut = $p.StandardOutput.ReadLineAsync() }
            $moved = $true
        }
        if ($tErr -and $tErr.IsCompleted) {
            $l = $tErr.Result
            if ($null -eq $l) { $tErr = $null } else { $lines.Add($l); Write-VmLog ('  ! ' + $l); if ($l.Trim()) { $lastErr = $l.Trim() }; if ($OnLine) { try { & $OnLine $l } catch { } }; $tErr = $p.StandardError.ReadLineAsync() }
            $moved = $true
        }
        if ($null -eq $killedAt) {
            if (Test-VmCancelled) { $cancelled = $true; $killedAt = Get-Date; Stop-VmTree $p.Id }
            elseif ((Get-Date) -gt $limit) { $timedOut = $true; $killedAt = Get-Date; Stop-VmTree $p.Id }
        } elseif (((Get-Date) - $killedAt).TotalSeconds -gt 15) { break }   # a grandchild still holds the pipe: stop waiting for it
        if (-not $moved) { Start-Sleep -Milliseconds 150 }
    }
    [void]$p.WaitForExit(10000)
    $code = -1
    if (-not $timedOut -and -not $cancelled -and $p.HasExited) { $code = $p.ExitCode }
    Write-VmLog ('exit: ' + $code + $(if ($timedOut) { ' (time limit reached)' } elseif ($cancelled) { ' (cancelled)' } else { '' }))
    return [pscustomobject]@{ ExitCode = $code; TimedOut = $timedOut; Cancelled = $cancelled; Output = $lines.ToArray(); LastError = $lastErr }
}

# Waits $Seconds but wakes up for a cancel request. Returns $false when cancelled.
function Wait-VmBackoff([int]$Seconds) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) { if (Test-VmCancelled) { return $false }; Start-Sleep -Milliseconds 250 }
    return $true
}

# ---------------------------------------------------------------- checking a python.exe (64-bit 3.9 - 3.13) ----------------------------------------------------------------

$script:VmProbeCode = "import sys; print('%d.%d' % sys.version_info[:2], sys.maxsize > 2**32, sys.executable)"

# Runs one candidate; returns @{ Exe = <python.exe>; Version = '3.12' } or $null.
function Test-VmPythonCandidate([string]$Exe, [string[]]$PreArgs = @()) {
    if (-not $Exe) { return $null }
    if (($Exe -match '[\\/]') -and -not (Test-Path -LiteralPath $Exe)) { return $null }
    if ($Exe -match '\\WindowsApps\\') { return $null }   # the Microsoft Store stub only opens the Store
    $r = Invoke-VmProcess -Exe $Exe -ArgList ($PreArgs + @('-c', $script:VmProbeCode)) -TimeoutSec 30
    if ($r.ExitCode -ne 0) { return $null }
    foreach ($line in $r.Output) {
        if ($line -match '^3\.(9|10|11|12|13) True (.+)$') {
            $real = $Matches[2].Trim()
            if ($real -match '\\WindowsApps\\') { return $null }
            return @{ Exe = $real; Version = ('3.' + $Matches[1]) }
        }
    }
    return $null
}

# ---------------------------------------------------------------- offline payload helpers ----------------------------------------------------------------

function Get-VmSha256([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# Unpacks a zip into a folder (created; files already there are overwritten). .NET ZipFile: fast, no Expand-Archive progress bar.
function Expand-VmZip([string]$Zip, [string]$Destination) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    $z = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $dest = [IO.Path]::GetFullPath($Destination).TrimEnd('\') + '\'
        foreach ($e in $z.Entries) {
            $target = [IO.Path]::GetFullPath((Join-Path $dest $e.FullName))
            if (-not $target.StartsWith($dest, [StringComparison]::OrdinalIgnoreCase)) { throw "unsafe path in the zip: $($e.FullName)" }
            if ($e.FullName.EndsWith('/') -or $e.FullName.EndsWith('\')) { New-Item -ItemType Directory -Force -Path $target | Out-Null; continue }
            $dir = Split-Path -Parent $target
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
        }
        Write-VmLog ("unpacked {0} files from {1}" -f $z.Entries.Count, [IO.Path]::GetFileName($Zip))
    } finally { $z.Dispose() }
}

# Copies to <dst>.part, checks the sha256, then replaces <dst>. Throws on a mismatch (the .part file is removed).
function Copy-VmFileChecked([string]$Source, [string]$Destination, [string]$Sha256) {
    $dir = Split-Path -Parent $Destination
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $part = $Destination + '.part'
    Copy-Item -LiteralPath $Source -Destination $part -Force
    $h = Get-VmSha256 $part
    if ($h -ne $Sha256) { Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue; throw "the copy of $([IO.Path]::GetFileName($Source)) is damaged (sha256 $h)" }
    Move-Item -LiteralPath $part -Destination $Destination -Force
}

# A short 16 kHz 16-bit mono WAV spoken by a Windows voice (offline, System.Speech). Returns '' when written, else the reason.
function New-VmTestWav([string]$Path, [string]$Text) {
    try {
        Add-Type -AssemblyName System.Speech
        $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
        try {
            $voices = @($s.GetInstalledVoices() | Where-Object { $_.Enabled })
            if ($voices.Count -eq 0) { return 'Windows has no voice installed to speak the test sentence' }
            $en = $voices | Where-Object { $_.VoiceInfo.Culture.Name -like 'en-*' } | Select-Object -First 1
            if ($en) { $s.SelectVoice($en.VoiceInfo.Name) }
            $fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
            $s.SetOutputToWaveFile($Path, $fmt)
            $s.Speak($Text)
            $s.SetOutputToNull()
        } finally { $s.Dispose() }
        if (-not (Test-Path -LiteralPath $Path) -or (Get-Item -LiteralPath $Path).Length -lt 16000) { return 'the Windows voice wrote no audio' }
        Write-VmLog ('test WAV: ' + (Get-Item -LiteralPath $Path).Length + ' bytes, voice ' + $(if ($en) { $en.VoiceInfo.Name } else { 'default' }))
        return ''
    } catch { return ('the Windows voice could not make the test WAV (' + $_.Exception.Message + ')') }
}

function Write-VmKeyValueFile([string]$Path, [System.Collections.Specialized.OrderedDictionary]$Values) {
    if (-not $Path) { return }
    $text = ($Values.Keys | ForEach-Object { '{0}={1}' -f $_, $Values[$_] }) -join "`r`n"
    try {
        $dir = Split-Path -Parent $Path
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        [IO.File]::WriteAllText($Path, $text + "`r`n", (New-Object Text.UTF8Encoding($false)))
    } catch { }
}
