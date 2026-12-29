param([Parameter(Mandatory)][string]$Target)
$ErrorActionPreference = 'Stop'
$pending = [Collections.Generic.Stack[IO.FileSystemInfo]]::new()
$pending.Push([IO.DirectoryInfo]::new($Target))
while ($pending.Count) {
    $item = $pending.Pop()
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input: $item" }
    if ($item -is [IO.DirectoryInfo]) {
        foreach ($child in $item.EnumerateFileSystemInfos()) { $pending.Push($child) }
    }
}
