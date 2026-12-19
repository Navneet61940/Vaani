<#
 Uninstall-Vaani.ps1 - removes the per-user install. Keeps user data unless -RemoveData.
 -TargetRoot <dir>: test mode, removes <dir>\Vaani only; no shortcut/registry/user-data changes.
 User data = %LOCALAPPDATA%\Vaani and %LOCALAPPDATA%\Vaani (only removed with -RemoveData -ConfirmDeleteAllVaaniData).
#>
[CmdletBinding()]
param(
  [string]$TargetRoot,
  [switch]$RemoveData,
  [switch]$ConfirmDeleteAllVaaniData,
  [switch]$Quiet
)
$ErrorActionPreference = 'Stop'
$redirected = [bool]$TargetRoot
$dest = if ($redirected) { Join-Path $TargetRoot 'Vaani' } else { Join-Path $env:LOCALAPPDATA 'Programs\Vaani' }

if (Test-Path $dest) {
  if (-not (Test-Path (Join-Path $dest 'Vaani.exe'))) { throw "$dest is not a Vaani install; refusing to remove" }
  $running = Get-Process -Name Vaani -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($dest, [StringComparison]::OrdinalIgnoreCase) }
  if ($running) { throw 'Vaani is running from the install folder; close it first.' }
  # The uninstaller may run from inside $dest: copy-free delete of everything else, self-delete last via cmd.
  $self = $MyInvocation.MyCommand.Path
  Get-ChildItem $dest -Force | Where-Object { $_.FullName -ne $self } | Remove-Item -Recurse -Force
  if ($self -and $self.StartsWith($dest, [StringComparison]::OrdinalIgnoreCase)) {
    Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q `"$dest`""
  } else { Remove-Item $dest -Recurse -Force }
  "Removed $dest"
} else { "Nothing installed at $dest" }

if ($redirected) { "TEST MODE: shortcut, registry and user data untouched"; return }

$lnk = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Vaani.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; "Removed shortcut" }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Vaani'
if (Test-Path $key) { Remove-Item $key -Recurse -Force; "Removed uninstall entry" }

# Real data locations (verified in VaaniPaths.Default and the first-run marker): the app profile
# %LOCALAPPDATA%\Vaani (database, audit log, settings, memory - SHARED with the older VAANI app) and %LOCALAPPDATA%\Vaani (first-run marker).
$data = @((Join-Path $env:LOCALAPPDATA 'Vaani'), (Join-Path $env:LOCALAPPDATA 'Vaani'))
if ($RemoveData -and -not $ConfirmDeleteAllVaaniData) {
  "REFUSED: -RemoveData deletes the memory, database and audit log in: " + ($data -join ', ') + ". The older VAANI app uses the first folder too. Re-run with -RemoveData -ConfirmDeleteAllVaaniData to proceed."
  return
}
if ($RemoveData) { foreach ($d in $data) { if (Test-Path $d) { Remove-Item $d -Recurse -Force; "Removed user data $d" } } }
else { "User data kept: " + ($data -join ', ') + " (use -RemoveData to delete)" }
