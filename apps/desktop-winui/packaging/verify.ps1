# Run in a separate PowerShell 7 process. All application state belongs to a new temporary directory.
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$output = (Resolve-Path $OutputDirectory).Path
$fixture = (Resolve-Path "$PSScriptRoot\..\src\Misi.Native.Tests\fixture\desktop-native-ext-fixture-1.0.0.tgz").Path
$setup = "$output\Misi-Native-x64-Setup.exe"
$hashes = Get-Content "$output\sha256.json" -Raw | ConvertFrom-Json -AsHashtable
if ((Get-FileHash $setup).Hash -ne $hashes['Misi-Native-x64-Setup.exe']) { throw 'Setup hash mismatch' }
Add-Type -Path "$PSScriptRoot\LimitedJob.cs"
$root = [IO.Directory]::CreateTempSubdirectory('Misi-Verify-').FullName
$install = "$root\WinUI x64"
Write-Host "Verification root $root"
foreach ($variable in Get-ChildItem Env:) {
    if ($variable.Name -match 'KEY|SECRET|TOKEN|PASSWORD|^NODE_|^DSH_|^MISI_|PROXY') {
        [Environment]::SetEnvironmentVariable($variable.Name, $null)
    }
}
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
foreach ($name in 'USERPROFILE','HOME','LOCALAPPDATA','APPDATA','TEMP','TMP') {
    $path = [IO.Directory]::CreateDirectory("$root\$name").FullName
    [Environment]::SetEnvironmentVariable($name, $path)
}
function Run-Setup([string]$File, [string]$Arguments) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -WorkingDirectory $root -PassThru
    if (!$process.WaitForExit(900000)) {
        $process.Kill($true)
        $process.WaitForExit()
        throw "Timeout running $File"
    }
    if ($process.ExitCode) { throw "$File exited $($process.ExitCode)" }
}
Run-Setup $setup "/S /D=$install"
foreach ($file in $hashes.Keys) {
    if ($file -eq 'Misi-Native-x64-Setup.exe') { continue }
    if ((Get-FileHash -LiteralPath "$install\$file").Hash -ne $hashes[$file]) { throw "Mismatch: $file" }
}
$exe = "$install\Misi.Native.App.exe"
$iconImages = [LimitedJob]::VerifyIcon($exe, "$install\Assets\Brand\Misi.ico")
$brandFiles = @($hashes.Keys | Where-Object { $_ -like 'Assets\Brand\*' })
$hashes | ConvertTo-Json | Set-Content "$output\verified-sha256.json"
$report = "$root\smoke.json"
$argsText = "--smoke-exit --smoke-report `"$report`" --profile-dir `"$root\profile`" --home-dir `"$root\home`""
$appPeak = [LimitedJob]::Run($exe, $argsText, $root, $true)
$smoke = Get-Content $report -Raw | ConvertFrom-Json
if (!$smoke.ok -or !$smoke.clientId -or $smoke.hostReadyMs -le 0) { throw 'Host handshake failed' }
if ($smoke.workspaceCount -lt 1 -or $smoke.workspaceReadyMs -lt $smoke.totalConnectedMs) { throw 'Workspace initialization failed' }
$node = "$install\runtime\primary-runtime\dependencies\node\bin\node.exe"
$rpcArgs = "`"$PSScriptRoot\rpc-smoke.mjs`" `"$install`" `"$root`""
$rpcArgs += " `"$fixture`""
$env:MISI_VERIFY_ROOT = $install
$env:MISI_VERIFY_TRACE = "$root\loaded.jsonl"
# Keep the package manager's Node cache with the isolated profile.
$env:NODE_COMPILE_CACHE = "$root\package-cache"
$env:NODE_OPTIONS = '--import=' + [Uri]::new("$PSScriptRoot\trace-startup.mjs").AbsoluteUri
try {
    $rpcPeak = [LimitedJob]::Run($node, $rpcArgs, $root)
} finally {
    $env:NODE_OPTIONS = $null
    $env:NODE_COMPILE_CACHE = $null
}
$loaded = Get-Content $env:MISI_VERIFY_TRACE | ForEach-Object { $_ | ConvertFrom-Json }
foreach ($module in $loaded) {
    if ($hashes[$module.path.Replace('/','\')] -ne $module.hash) { throw "Unexpected module: $($module.path)" }
}
foreach ($path in 'dsh-desktop-host/lib/index.js','dsh/lib/profile-boot-*.js','dsh-app-boot/lib/index.js','dsh-hmr/lib/index.js',
    'dsh-api-workspace-controller/lib/index.js','dsh-goal/lib/index.js','dsh-subagent/lib/index.js',
    'dsh-client-remote-connection/lib/index.js') {
    if (!($loaded.path -like "dsh/node_modules/@deepseek-ai/$path")) { throw "Missing startup module: $path" }
}
Copy-Item $env:MISI_VERIFY_TRACE "$output\loaded.jsonl"
$uninstall = Start-Process "$install\Uninstall.exe" -ArgumentList '/S' -WorkingDirectory $root -PassThru -Wait
if ($uninstall.ExitCode -or (Test-Path $install)) { throw 'Uninstall failed or left installed files behind' }
$survivors = @(Get-Process | Where-Object { $_.Path -like "$root\*" })
if ($survivors.Count) { throw 'Processes still running from the verification directory' }
# NSIS runs a temporary copy of its uninstaller. Record and remove it only in this private test tree.
$temporaryFiles = @(Get-ChildItem -LiteralPath $env:TMP,$env:TEMP -Recurse -Force -File)
foreach ($file in $temporaryFiles) {
    if ($file.DirectoryName -ne "$env:TMP\~nsu.tmp" -or $file.Name -notmatch '^Un_[A-Z]\.exe$') {
        throw "Unexpected temporary file after uninstall: $($file.Name)"
    }
    Remove-Item -LiteralPath $file.FullName
}
foreach ($dir in Get-ChildItem -LiteralPath $env:TMP,$env:TEMP -Force -Directory) {
    [IO.Directory]::Delete($dir.FullName)
}
[ordered]@{
    setupSha256 = $hashes['Misi-Native-x64-Setup.exe']
    installedHashesMatched = $true
    installedFilesChecked = $hashes.Count - 1
    brandFilesChecked = $brandFiles.Count
    embeddedIconImages = $iconImages
    visibleClientWidth = [LimitedJob]::WindowWidth
    visibleClientHeight = [LimitedJob]::WindowHeight
    windowReadyMs = $smoke.windowReadyMs
    appWorkingSetMiB = $smoke.appWorkingSetMiB
    appPrivateCommitMiB = $smoke.appPrivateCommitMiB
    appLoadedWebView2Dll = $smoke.appLoadedWebView2Dll
    affinityMask = 3
    jobLimitBytes = 4GB
    appPeakJobBytes = $appPeak
    hostReadyMs = $smoke.hostReadyMs
    connectedMs = $smoke.totalConnectedMs
    workspaceReadyMs = $smoke.workspaceReadyMs
    workspaceCount = $smoke.workspaceCount
    rpc = 'session/list'
    extensionInstalledFromLoopback = $true
    rpcPeakJobBytes = $rpcPeak
    survivingProcesses = 0
    installDirectoryRemoved = !(Test-Path $install)
    tempFilesBeforeCleanup = @($temporaryFiles.Name)
    tempEntriesAfterCleanup = @(Get-ChildItem -LiteralPath $env:TMP,$env:TEMP -Force).Count
} | ConvertTo-Json | Tee-Object "$output\acceptance.json"
