<#
 Prove-Installer.ps1 - end-to-end proof of the Vaani installer on THIS machine without touching the real data folder:
 silent per-user install into <Scratch>\inst, file check, --selftest and --diagnostics with VAANI_DATA_DIR / VAANI_MODELS_DIR set for the
 child only, zip entry list + redaction scan + manifest check, silent uninstall, leftovers check (folder, HKCU uninstall key, data kept).
 The real %LOCALAPPDATA%\Vaani is only tested with Test-Path (never listed or opened).
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Scratch, [string]$Setup)
$ErrorActionPreference = 'Continue'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Setup) { $Setup = (Get-ChildItem (Join-Path $PSScriptRoot '..\dist\Vaani-Setup-*.exe') | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName }
$dx = Join-Path $Scratch 'dx'; $inst = Join-Path $dx 'inst'; $data = Join-Path $dx 'data'; $models = Join-Path $dx 'models'
Remove-Item $dx -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dx, $data, $models | Out-Null
$fail = New-Object System.Collections.Generic.List[string]
function Check([string]$name, [bool]$ok, [string]$detail = '') { $s = if ($ok) { 'PASS' } else { 'FAIL' }; Write-Host ("[{0}] {1} {2}" -f $s, $name, $detail); if (-not $ok) { $fail.Add($name) } }
$realData = Join-Path $env:LOCALAPPDATA 'Vaani'; $realBefore = Test-Path $realData
Write-Host "setup: $Setup"; Write-Host "real data folder exists before: $realBefore (only Test-Path, never read)"
$appId = '31D1BCB3-B8A1-453A-A641-2F427597BF98'
$uk = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$appId}_is1"
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Vaani'
Check 'uninstall key absent before' (-not (Test-Path $uk))
Check 'start menu folder absent before' (-not (Test-Path $startMenu))

Write-Host "`n--- install (silent)"
$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/CURRENTUSER', '/NORESTART', '/NOICONS', '/TASKS=""', "/DIR=$inst", "/LOG=$dx\install.log" -Wait -PassThru
Check 'installer exit code 0' ($p.ExitCode -eq 0) "exit=$($p.ExitCode)"
Check 'Vaani.exe' (Test-Path "$inst\Vaani.exe")
$wd = @(Get-ChildItem $inst -Recurse -Filter whisper.dll -ErrorAction SilentlyContinue); Check 'whisper.dll' ($wd.Count -gt 0) ($wd | ForEach-Object { $_.FullName.Substring($inst.Length + 1) }) -join ','
$gg = @(Get-ChildItem $inst -Recurse -Filter 'ggml*.dll' -ErrorAction SilentlyContinue); Write-Host "  ggml dlls: $(($gg | ForEach-Object { $_.FullName.Substring($inst.Length + 1) }) -join ', ')"
Check 'THIRD_PARTY.txt' (Test-Path "$inst\THIRD_PARTY.txt")
Check 'BUILDINFO.txt' (Test-Path "$inst\BUILDINFO.txt")
Check 'unins000.exe' (Test-Path "$inst\unins000.exe")
if (Test-Path "$inst\BUILDINFO.txt") { Get-Content "$inst\BUILDINFO.txt" | ForEach-Object { Write-Host "  buildinfo: $_" } }
Check 'uninstall key written' (Test-Path $uk)
if (Test-Path $uk) { $k = Get-ItemProperty $uk; Write-Host "  DisplayName=$($k.DisplayName) Version=$($k.DisplayVersion) Publisher=$($k.Publisher) Icon=$($k.DisplayIcon)" }

Write-Host "`n--- selftest (child env only)"
function Run-Vaani([string[]]$a, [int]$timeoutSec = 120) {
  $psi = New-Object Diagnostics.ProcessStartInfo; $psi.FileName = "$inst\Vaani.exe"; $psi.WorkingDirectory = $inst; $psi.UseShellExecute = $false
  $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
  $psi.Arguments = ($a | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
  $psi.EnvironmentVariables['VAANI_DATA_DIR'] = $data; $psi.EnvironmentVariables['VAANI_MODELS_DIR'] = $models
  $pr = [Diagnostics.Process]::Start($psi)
  $so = $pr.StandardOutput.ReadToEndAsync(); $se = $pr.StandardError.ReadToEndAsync()
  if (-not $pr.WaitForExit($timeoutSec * 1000)) { & taskkill /F /T /PID $pr.Id | Out-Null; return [pscustomobject]@{ Exit = -999; Out = 'TIMEOUT'; Err = '' } }
  return [pscustomobject]@{ Exit = $pr.ExitCode; Out = $so.Result; Err = $se.Result }
}
$png = Join-Path $dx 'inst-selftest.png'
$r = Run-Vaani @('--selftest', $png, '--fake-runtime')
Check 'selftest exit 0' ($r.Exit -eq 0) "exit=$($r.Exit) $($r.Out.Trim()) $($r.Err.Trim())"
Check 'selftest png' ((Test-Path $png) -and (Get-Item $png).Length -gt 10000) $png

Write-Host "`n--- diagnostics"
$zip = Join-Path $dx 'diag.zip'
$r = Run-Vaani @('--diagnostics', $zip) 180
Write-Host "  exit=$($r.Exit) out=$($r.Out.Trim()) err=$($r.Err.Trim())"
Check 'diagnostics exit 0' ($r.Exit -eq 0)
Check 'diagnostics zip' (Test-Path $zip)
if (Test-Path $zip) {
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $z = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
    Write-Host "  entries ($($z.Entries.Count)):"; $z.Entries | ForEach-Object { Write-Host ("    {0}  {1} B" -f $_.FullName, $_.Length) }
    $user = $env:USERNAME
    $pat = 'CF_Authorization', 'Bearer ', 'apikey', 'api_key', 'eyJ', 'sk-', 'cookie', "\\Users\\$user", "/Users/$user"
    $hits = New-Object System.Collections.Generic.List[string]
    $mf = $null
    foreach ($e in $z.Entries) {
      $ext = [IO.Path]::GetExtension($e.Name).ToLower()
      if ($ext -in '.wav', '.png', '.bin') { continue }
      $sr = New-Object IO.StreamReader($e.Open()); $txt = $sr.ReadToEnd(); $sr.Dispose()
      if ($e.Name -eq 'manifest.json') { $mf = $txt }
      $lineNo = 0
      foreach ($line in ($txt -split "`n")) { $lineNo++
        foreach ($x in $pat) { if ($line -imatch [regex]::Escape($x)) { $hits.Add("$($e.FullName):$lineNo matches '$x' :: " + $line.Substring(0, [Math]::Min(140, $line.Length))) } }
        if ($user -and $line -imatch ('(?<![A-Za-z0-9])' + [regex]::Escape($user) + '(?![A-Za-z0-9])')) { $hits.Add("$($e.FullName):$lineNo contains the Windows user name") }
      }
    }
    Write-Host "  redaction scan hits: $($hits.Count)"; $hits | Select-Object -First 40 | ForEach-Object { Write-Host "    $_" }
    Check 'redaction scan clean' ($hits.Count -eq 0)
    if ($mf) {
      $m = $mf | ConvertFrom-Json; $bad = 0; $n = 0
      $items = if ($m.entries) { $m.entries } elseif ($m.files) { $m.files } else { $m }
      foreach ($it in $items) {
        $nm = if ($it.name) { $it.name } else { $it.path }; if (-not $nm -or -not $it.sha256) { continue }
        $e = $z.GetEntry($nm); if (-not $e) { $bad++; Write-Host "    manifest entry missing in zip: $nm"; continue }
        $ms = New-Object IO.MemoryStream; $s = $e.Open(); $s.CopyTo($ms); $s.Dispose()
        $hh = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($ms.ToArray())).Replace('-', '').ToLower(); $n++
        if ($hh -ne "$($it.sha256)".ToLower()) { $bad++; Write-Host "    sha mismatch: $nm" }
      }
      Check 'manifest sha256 verified' ($bad -eq 0 -and $n -gt 0) "checked=$n bad=$bad"
    } else { Check 'manifest.json present' $false }
  } finally { $z.Dispose() }
}
$r = Run-Vaani @('--health-check') 120
Write-Host "  health-check exit=$($r.Exit)"; ($r.Out -split "`n" | Select-Object -First 30) | ForEach-Object { Write-Host "    $_" }

Write-Host "`n--- uninstall (silent)"
$u = Start-Process "$inst\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', "/LOG=$dx\uninstall.log" -Wait -PassThru
Start-Sleep -Seconds 3
Check 'uninstaller exit 0' ($u.ExitCode -eq 0) "exit=$($u.ExitCode)"
Check 'install folder gone' (-not (Test-Path $inst))
Check 'data folder kept' (Test-Path $data) $data
Check 'uninstall key removed' (-not (Test-Path $uk))
Check 'start menu folder absent after' (-not (Test-Path $startMenu))
Check 'real data folder state unchanged' ((Test-Path $realData) -eq $realBefore)
Write-Host "`nRESULT: $(if ($fail.Count -eq 0) { 'ALL PASS' } else { 'FAILED: ' + ($fail -join '; ') })"
