<#
 Install-Vaani.ps1 - per-user install, no admin, no secrets.
 Default target: %LOCALAPPDATA%\Programs\Vaani, Start-menu shortcut, HKCU uninstall entry.
 -TargetRoot <dir>: install into <dir>\Vaani for tests. Shortcut and registry entry are SKIPPED
 (nothing is written to the real profile / registry) and this is printed.
 -SourceDir: published folder (default: newest artifacts\Vaani-*-win-x64).
 Touches only its own folder, shortcut and registry key. User data (%APPDATA%\Vaani etc.) is never touched.
#>
[CmdletBinding()]
param(
  [string]$SourceDir,
  [string]$TargetRoot
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $SourceDir) {
  $c = Get-ChildItem (Join-Path $repo 'artifacts') -Directory -Filter 'Vaani-*-win-x64' -ErrorAction SilentlyContinue |
       Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $c) { throw 'No published folder found; run tools/Pack-Vaani.ps1 or pass -SourceDir' }
  $SourceDir = $c.FullName
}
if (-not (Test-Path (Join-Path $SourceDir 'Vaani.exe'))) { throw "Vaani.exe not found in $SourceDir" }

$redirected = [bool]$TargetRoot
$dest = if ($redirected) { Join-Path $TargetRoot 'Vaani' } else { Join-Path $env:LOCALAPPDATA 'Programs\Vaani' }

# Version from the exe
$ver = (Get-Item (Join-Path $SourceDir 'Vaani.exe')).VersionInfo.ProductVersion
if (-not $ver) { $ver = '0.0.0' }

if (Test-Path $dest) {
  # Only replace a previous Vaani install (marker file), never an arbitrary folder.
  if (-not (Test-Path (Join-Path $dest 'Vaani.exe'))) { throw "$dest exists and is not a Vaani install; refusing to touch it" }
  Remove-Item $dest -Recurse -Force
}
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $SourceDir '*') $dest -Recurse -Force
Copy-Item (Join-Path $PSScriptRoot 'Uninstall-Vaani.ps1') $dest -Force

if ($redirected) {
  "Installed to $dest (TEST MODE: Start-menu shortcut and HKCU uninstall entry SKIPPED; nothing written to the real profile)"
  return
}

$startDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$lnk = Join-Path $startDir 'Vaani.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dest 'Vaani.exe'
$s.WorkingDirectory = $dest
$s.Description = 'Vaani'
$s.Save()

$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Vaani'
New-Item -Path $key -Force | Out-Null
$size = [int]((Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
$uninst = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $dest 'Uninstall-Vaani.ps1')`""
$vals = @{
  DisplayName = 'Vaani'; DisplayVersion = $ver; Publisher = 'Vaani contributors'
  InstallLocation = $dest; DisplayIcon = (Join-Path $dest 'Vaani.exe')
  UninstallString = $uninst; QuietUninstallString = "$uninst -Quiet"
}
foreach ($k in $vals.Keys) { Set-ItemProperty -Path $key -Name $k -Value $vals[$k] }
Set-ItemProperty -Path $key -Name EstimatedSize -Value $size -Type DWord
Set-ItemProperty -Path $key -Name NoModify -Value 1 -Type DWord
Set-ItemProperty -Path $key -Name NoRepair -Value 1 -Type DWord
"Installed to $dest; shortcut $lnk; uninstall entry $key"
