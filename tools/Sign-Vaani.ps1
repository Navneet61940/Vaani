<#
 Sign-Vaani.ps1 - Authenticode-signs every Vaani-owned exe/dll in a folder (SHA-256, RFC3161 timestamp).
 Usage: Sign-Vaani.ps1 -Path <folder>
 Uses the code-signing cert "CN=Vaani (self-signed)" from CurrentUser\My (self-signed; swap in a CA-issued
 OV/EV cert by passing -Subject). Self-signed = identity + tamper proof, NOT automatic AV reputation.
#>
param([Parameter(Mandatory)][string]$Path, [string]$Subject='CN=Vaani (self-signed)',
      [string]$TimestampUrl='http://timestamp.digicert.com')
$ErrorActionPreference='Stop'
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object Subject -eq $Subject | Sort-Object NotAfter -Descending | Select-Object -First 1
if(-not $cert){ throw "No code-signing cert '$Subject' in CurrentUser\My" }
$files = Get-ChildItem $Path -Recurse -File -Include 'Vaani*.exe','VAANI.*.dll' | Where-Object { $_.FullName -notmatch '\\(runtimes|selfbrain|voicemic-sidecar)\\' }
$n=0
foreach($f in $files){
  $r = Set-AuthenticodeSignature -FilePath $f.FullName -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampUrl
  if($r.Status -eq 'HashMismatch' -or -not $r.SignerCertificate){ throw "Sign failed: $($f.Name) $($r.StatusMessage)" }
  $n++
}
"Signed $n files with $($cert.Thumbprint)"
