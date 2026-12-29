# Replace the startup bundles in the private archive, preserving the prepared Desktop target.
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][System.Collections.IDictionary]$Hashes
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$archive = [IO.Compression.ZipFile]::Open("$OutputDirectory\payload.zip", 'Update')
$manifest = [Collections.Generic.List[string]]::new()
$manifest.AddRange([IO.File]::ReadAllLines("$OutputDirectory\remove.txt", [Text.Encoding]::Unicode))
$versions = [ordered]@{}
try {
    foreach ($project in 'apps/desktop-host','apps/cli','packages/boot/app-boot','packages/bundle/desktop-app','packages/memory/command-memory','packages/memory/memory-local',
        'packages/api/workspace-controller','packages/boot/plugin-registry-probe','packages/session/session-tool-results',
        'packages/session/session-status','packages/host/directory-picker',
        'packages/host/directory-picker-browse','packages/experimental/forge-panel','packages/experimental/forge-bundle',
        'packages/experimental/office-preview','packages/experimental/frame-forwarding','packages/experimental/office-frame-forwarding-bundle') {
        $source = "$repo/$project"
        $package = Get-Content "$source/package.json" -Raw | ConvertFrom-Json
        $prefix = "dsh/node_modules/$($package.name)"
        $reader = [IO.StreamReader]::new($archive.GetEntry("$prefix/package.json").Open())
        try { $installed = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($installed.version -ne $package.version) { throw "Version mismatch for $project" }
        $versions[$package.name] = $installed.version
        $old = @($archive.Entries | Where-Object {
            $_.FullName.StartsWith("$prefix/lib/") -and $_.FullName.EndsWith('.js') -and
                !$_.FullName.StartsWith("$prefix/lib/types/")
        })
        foreach ($entry in $old) {
            $relative = $entry.FullName.Replace('/','\')
            if (!$manifest.Remove("F$relative")) { throw "Untracked archive entry: $relative" }
            $entry.Delete()
        }
        $files = @(Get-ChildItem "$source/lib/*.js")
        if (!$files.Count) { throw "Missing built JavaScript for $project" }
        if ($project -eq 'packages/boot/app-boot') {
            $files += Get-Item "$source/lib/worker/profile-resolution-bootstrap.js"
        }
        foreach ($file in $files) {
            $name = "$prefix/" + [IO.Path]::GetRelativePath($source,$file.FullName).Replace('\','/')
            $relative = $name.Replace('/','\')
            $Hashes[$relative] = (Get-FileHash $file.FullName).Hash
            $manifest.Insert(0, "F$relative")
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$name)
        }
    }
} finally {
    $archive.Dispose()
}
[IO.File]::WriteAllLines("$OutputDirectory\remove.txt", $manifest, [Text.UnicodeEncoding]::new($false, $false))
$versions | ConvertTo-Json | Set-Content "$OutputDirectory\versions.json"
