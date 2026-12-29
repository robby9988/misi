# Run in PowerShell 7 on x64 Windows with a standalone WinUI Desktop Host target.
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$CrtDirectory,
    [Parameter(Mandatory)][string]$MakeNsis,
    [string]$BaseArchive,
    [switch]$Sign,
    [switch]$PrepareTarget,
    [ValidateSet('Full','Publish','Pack')][string]$Stage = 'Full',
    [string]$Target = "$PSScriptRoot\..\.winui-build\targets\win-x64"
)
$ErrorActionPreference = 'Stop'
if ($PrepareTarget) {
    node "$PSScriptRoot\prepare-host-target.mjs" --output $Target
    if ($LASTEXITCODE) { throw 'Standalone WinUI host target preparation failed' }
}
if (!(Test-Path -LiteralPath $Target -PathType Container)) {
    throw "Standalone WinUI host target not found: $Target. Re-run with -PrepareTarget or run 'node apps/desktop-winui/packaging/prepare-host-target.mjs'."
}
$targetRoot = (Resolve-Path -LiteralPath $Target).Path
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$app = Join-Path $output 'publish'
if ($Stage -ne 'Pack' -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1)) {
    throw "Use a fresh output directory: $output"
}
if ($Sign) {
    if ($Stage -ne 'Full' -or $BaseArchive) { throw 'Signing requires a full build from the prepared target' }
    node "$PSScriptRoot\sign.mjs" $output (Resolve-Path $CrtDirectory).Path (Resolve-Path $MakeNsis).Path $targetRoot
    if ($LASTEXITCODE) { throw 'Signed build failed. Inspect signing records before any retry.' }
    return
}
$entry = 'dsh\node_modules\@deepseek-ai\dsh-desktop-host\lib\index.js'
$node = 'runtime\primary-runtime\dependencies\node\bin\node.exe'
$inputs = @($entry, $node, 'runtime\primary-runtime\dependencies\pnpm\bin\pnpm.mjs',
    'dsh\desktop-runtime.json', 'runtime\versions.json')
$hashes = [ordered]@{}
foreach ($file in $inputs) {
    $hashes[$file] = (Get-FileHash -LiteralPath "$targetRoot\$file").Hash
}
$manifest = Get-Content "$targetRoot\dsh\desktop-runtime.json" -Raw | ConvertFrom-Json
if ($manifest.platform -ne 'win32' -or $manifest.arch -ne 'x64') { throw 'Expected a win32-x64 Desktop target' }
if ($Stage -ne 'Pack') {
    dotnet publish "$PSScriptRoot\..\src\Misi.Native.App" -c Release -p:Platform=x64 -r win-x64 --self-contained --no-restore -m:1 -o $app
    if ($LASTEXITCODE) { throw 'WinUI publish failed' }
    Copy-Item "$CrtDirectory\*.dll" -Destination $app
    if ($Stage -eq 'Publish') { return }
}
foreach ($file in Get-ChildItem -LiteralPath $app -File -Recurse -Force) {
    $relative = [IO.Path]::GetRelativePath($app, $file.FullName)
    $hashes[$relative] = (Get-FileHash -LiteralPath $file.FullName).Hash
}
foreach ($asset in Get-ChildItem "$PSScriptRoot\..\src\Misi.Native.App\Assets\Brand" -File) {
    if ($hashes["Assets\Brand\$($asset.Name)"] -ne (Get-FileHash $asset.FullName).Hash) {
        throw "Missing or stale published asset: $($asset.Name)"
    }
}
$hashes['host-bridge\launcher.mjs'] = (Get-FileHash "$PSScriptRoot\..\host-bridge\launcher.mjs").Hash
if (Test-Path -LiteralPath "$app\OfficeNative") {
    foreach ($addon in 'frame-forwarding','shared-texture-hop') {
        $binary = "OfficeNative\$addon.node"
        if (!$hashes.Contains($binary)) { throw "Missing $binary" }
        $record = Get-Content -Raw -LiteralPath "$app\OfficeNative\$addon.json" | ConvertFrom-Json
        if ($record.platform -ne 'win32-x64' -or $record.sha256 -ne $hashes["OfficeNative\$addon.node"]) {
            throw "Missing or incompatible Office transport: $addon"
        }
    }
}
foreach ($file in 'Misi.Native.App.exe','coreclr.dll','Microsoft.WindowsAppRuntime.dll','Microsoft.ui.xaml.dll','msvcp140.dll','vcruntime140_1.dll') {
    if (!(Test-Path -LiteralPath "$app\$file" -PathType Leaf)) { throw "Missing $file" }
}

# Remove only files installed by this build. Preserve extra files in every directory.
$remove = [Collections.Generic.List[string]]::new()
$dirs = [Collections.Generic.List[string]]::new()
$trees = @($app)
if (!$BaseArchive) { $trees += @("$targetRoot\dsh", "$targetRoot\runtime") }
foreach ($tree in $trees) {
    $base = if ($tree -eq $app) { $app } else { $targetRoot }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($tree)
    while ($pending.Count) {
        $folder = $pending.Pop()
        if ($folder -ne $app) {
            $dirs.Add('D' + [IO.Path]::GetRelativePath($base,$folder))
        }
        foreach ($item in [IO.DirectoryInfo]::new($folder).EnumerateFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input: $item" }
            if ($item -is [IO.DirectoryInfo]) {
                $pending.Push($item.FullName)
            } else {
                $relative = [IO.Path]::GetRelativePath($base,$item.FullName)
                $remove.Add('F' + $relative)
            }
        }
    }
}
$payload = "$output\payload.zip"
if ($BaseArchive) {
    # Keep only the prepared runtime trees. Replacing the whole publish tree drops stale files.
    Copy-Item -LiteralPath $BaseArchive -Destination $payload
    $archive = [IO.Compression.ZipFile]::Open($payload, 'Update')
    try {
        foreach ($entry in @($archive.Entries)) {
            if ($entry.FullName -notmatch '^(dsh|runtime)/') {
                $entry.Delete()
                continue
            }
            if ($entry.FullName -match '(^|/)\.\.(/|$)|[:\\]') { throw "Invalid path: $($entry.FullName)" }
            $relative = $entry.FullName.TrimEnd('/').Replace('/','\')
            if (!$entry.Name) { $dirs.Add("D$relative") }
            else { $remove.Add("F$relative") }
        }
        foreach ($file in Get-ChildItem -LiteralPath $app -File -Recurse -Force) {
            $name = [IO.Path]::GetRelativePath($app, $file.FullName).Replace('\','/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name)
        }
    } finally {
        $archive.Dispose()
    }
} else {
    & "$env:SystemRoot\System32\tar.exe" -acf $payload -C $app . -C $targetRoot dsh runtime
    if ($LASTEXITCODE) { throw 'Cannot archive WinUI and Desktop runtime' }
}
$dirs.Reverse()
$remove.AddRange($dirs)
[IO.File]::WriteAllLines("$output\remove.txt", $remove, [Text.UnicodeEncoding]::new($false, $false))
& "$PSScriptRoot\stage-host.ps1" -OutputDirectory $output -Hashes $hashes
& $MakeNsis /V2 "/DOUTPUT=$output" "$PSScriptRoot\setup.nsi"
if ($LASTEXITCODE) { throw 'NSIS compilation failed' }
$setup = Get-Item "$output\Misi-Native-x64-Setup.exe"
if ($Stage -eq 'Pack') {
    $hashes | ConvertTo-Json | Set-Content "$output\payload-hashes.json"
    return
}
$hashes[$setup.Name] = (Get-FileHash $setup.FullName).Hash
$hashes | ConvertTo-Json | Set-Content "$output\sha256.json"
$setup | Select-Object FullName, Length
