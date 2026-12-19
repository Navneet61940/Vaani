<#
 Pack-Vaani.ps1 - publishes the native WPF shell self-contained (win-x64, no trimming),
 writes a SHA-256 manifest and a zip. Output: artifacts/Vaani-<version>-win-x64/
 Signed by tools/Sign-Vaani.ps1 after publish.
#>
[CmdletBinding()]
param(
  [string]$Configuration = 'Release',
  [string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutputRoot) { $OutputRoot = Join-Path $repo 'artifacts' }

# Version from Directory.Build.props
[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'No <Version> in Directory.Build.props' }

$name = "Vaani-$version-win-x64"
$out = Join-Path $OutputRoot $name
$zip = Join-Path $OutputRoot "$name.zip"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force $out | Out-Null

& dotnet publish (Join-Path $repo 'src/VAANI.Shell') -c $Configuration -r win-x64 --self-contained true `
  -p:PublishTrimmed=false -p:PublishSingleFile=false -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $out 'Vaani.exe'
if (-not (Test-Path $exe)) { throw 'Vaani.exe missing from publish output' }

# SHA-256 manifest (written outside the hashed set first, then included in the zip)
$files = Get-ChildItem $out -Recurse -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object FullName
$lines = foreach ($f in $files) {
  $rel = $f.FullName.Substring($out.Length + 1).Replace('\', '/')
  '{0}  {1}' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $rel
}
$header = "# Vaani $version win-x64 - SHA-256 manifest - signed with the build's code-signing cert - $(Get-Date -Format 'yyyy-MM-dd')"
Set-Content -Path (Join-Path $out 'SHA256SUMS.txt') -Value (@($header) + $lines) -Encoding utf8

Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal
$zh = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$zh  $name.zip" -Encoding ascii

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
"Packed: $out"
"Files: $($files.Count + 1)  Size MB: $([math]::Round($size/1MB,1))  Zip MB: $([math]::Round((Get-Item $zip).Length/1MB,1))"
"Zip: $zip  sha256=$zh"
"Signing: Authenticode (see Sign-Vaani.ps1)"

