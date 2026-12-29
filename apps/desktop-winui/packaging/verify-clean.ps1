# Run in a separate, 64-bit Windows PowerShell 5.1 process on Windows 11.
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$AllowUnsigned
)
$ErrorActionPreference = 'Stop'
$build = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuildNumber
if ($build -lt 22000 -or ![Environment]::Is64BitProcess -or (Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture -ne 9) {
    throw 'Requires 64-bit Windows PowerShell on Windows 11 x64'
}
if (!(Test-Path "$env:SystemRoot\System32\tar.exe")) { throw 'Windows tar.exe is missing' }
$output = (Resolve-Path -LiteralPath $OutputDirectory).Path
$setup = Join-Path $output 'Misi-Native-x64-Setup.exe'
$hashes = Get-Content -LiteralPath "$output\sha256.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$digest = (Get-FileHash -LiteralPath $setup).Hash
if ($digest -ne $hashes.'Misi-Native-x64-Setup.exe') { throw 'Setup hash mismatch' }
function Get-Publisher([string]$File) {
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($AllowUnsigned -and $signature.Status -eq 'NotSigned') { return 'Unsigned' }
    if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate) {
        throw "Expected valid timestamped signature on $File"
    }
    return $signature.SignerCertificate.Thumbprint
}
$publisher = Get-Publisher $setup
$root = [IO.Directory]::CreateDirectory((Join-Path $env:TEMP ("Misi-" + [guid]::NewGuid().ToString('N')))).FullName
$install = "$root\WinUI x64"
Write-Host "Verification directory $root"
foreach ($variable in Get-ChildItem Env:) {
    if ($variable.Name -match 'KEY|SECRET|TOKEN|PASSWORD|^NODE_|^DSH_|^MISI_|PROXY') {
        [Environment]::SetEnvironmentVariable($variable.Name, $null)
    }
}
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
foreach ($name in 'USERPROFILE','HOME','LOCALAPPDATA','APPDATA','TEMP','TMP') {
    [Environment]::SetEnvironmentVariable($name, [IO.Directory]::CreateDirectory("$root\$name").FullName)
}
function Invoke-Check([string]$File, [string]$Arguments) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -WorkingDirectory $root -PassThru
    if (!$process.WaitForExit(300000)) {
        & "$env:SystemRoot\System32\taskkill.exe" /PID $process.Id /T /F
        throw "Timeout running $File"
    }
    if ($process.ExitCode -ne 0) { throw "$File exited $($process.ExitCode)" }
}
Invoke-Check $setup "/S /D=$install"
$exe = "$install\Misi.Native.App.exe"
if ((Get-Publisher $exe) -ne $publisher) { throw 'Application publisher mismatch' }
if ((Get-FileHash -LiteralPath $exe).Hash -ne $hashes.'Misi.Native.App.exe') { throw 'Application hash mismatch' }
$report = "$root\smoke.json"
Invoke-Check $exe "--smoke-exit --smoke-report `"$report`" --profile-dir `"$root\profile`" --home-dir `"$root\home`""
$smoke = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
if (!$smoke.ok -or !$smoke.clientId -or $smoke.hostReadyMs -le 0) { throw 'Host handshake failed' }
if ($smoke.workspaceCount -lt 1 -or $smoke.workspaceReadyMs -lt $smoke.totalConnectedMs) { throw 'Workspace initialization failed' }
$node = "$install\runtime\primary-runtime\dependencies\node\bin\node.exe"
Invoke-Check $node "`"$PSScriptRoot\rpc-smoke.mjs`" `"$install`" `"$root`""
Invoke-Check "$install\Uninstall.exe" '/S'
$deadline = [DateTime]::UtcNow.AddMinutes(15)
while (Test-Path -LiteralPath $install) {
    if ([DateTime]::UtcNow -gt $deadline) { throw 'Installed files remain' }
    Start-Sleep -Milliseconds 250
}
[ordered]@{
    windowsBuild = $build
    installerSha256 = $digest
    publisher = $publisher
    connectedMs = $smoke.totalConnectedMs
    workspaceReadyMs = $smoke.workspaceReadyMs
    workspaceCount = $smoke.workspaceCount
    sessionList = $true
    removed = $true
} | ConvertTo-Json | Tee-Object "$root\result.json"
