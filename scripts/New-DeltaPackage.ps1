#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaseZipPath,
    [Parameter(Mandatory)][string]$ZipPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')

$baseFile = Get-Item -LiteralPath $BaseZipPath
$targetFile = Get-Item -LiteralPath $ZipPath
$packagePattern = "^YoloHelper-($deltaVersionPattern)-win-x64\.zip$"
if ($baseFile -isnot [IO.FileInfo] -or $baseFile.Name -cnotmatch $packagePattern) {
    throw 'Expected a YoloHelper full ZIP for the base version.'
}
$baseVersion = "v$($Matches[1])"
if ($targetFile -isnot [IO.FileInfo] -or $targetFile.Name -cnotmatch $packagePattern) {
    throw 'Expected a YoloHelper full ZIP for the target version.'
}
$version = "v$($Matches[1])"
if ([version]$baseVersion.Substring(1) -ge [version]$version.Substring(1)) {
    throw 'An incremental update must target a newer version.'
}
$path = Join-Path $targetFile.DirectoryName (Get-DeltaPackageName $version $baseVersion)
$temporary = "$path.$([Guid]::NewGuid().ToString('N')).partial"

function Get-AppInventory([IO.Compression.ZipArchive]$Archive) {
    $files = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $expanded = 0L
    foreach ($entry in $Archive.Entries) {
        $name = $entry.FullName
        if ($name -cmatch '^ultralytics-[0-9]+(?:\.[0-9]+)+\.zip$') { continue }
        if ($name -cnotmatch '^YoloHelper/(?:[a-zA-Z0-9._-]{1,199}/)?[a-zA-Z0-9._-]{1,199}$' -or
            ($name.Split('/') | Where-Object {
                $_.EndsWith('.') -or $_.Split('.')[0] -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$' }) -or
            ($entry.ExternalAttributes -band [int][IO.FileAttributes]::ReparsePoint) -ne 0 -or
            (($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000 -or !$seen.Add($name) -or
            $files.Count -ge 1000 -or $entry.Length -lt 0 -or $entry.Length -gt 512MB - $expanded) {
            throw "Invalid application file in full ZIP: $name."
        }
        $expanded += $entry.Length
        $stream = $entry.Open()
        try {
            $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
            $files[$name] = @{ size = $entry.Length; sha256 = $digest }
        } finally { $stream.Dispose() }
    }
    if (!$files.Contains('YoloHelper/YoloHelper.exe') -or !$files.Contains('YoloHelper/YoloHelper.dll')) {
        throw 'The full ZIP is missing the YoloHelper application.'
    }
    return $files
}

$baseArchive = [IO.Compression.ZipFile]::OpenRead($baseFile.FullName)
try { $baseFiles = Get-AppInventory $baseArchive }
finally { $baseArchive.Dispose() }
$targetArchive = [IO.Compression.ZipFile]::OpenRead($targetFile.FullName)
try {
    $targetFiles = Get-AppInventory $targetArchive
    $metadata = [Text.Encoding]::UTF8.GetBytes((@{ files = $targetFiles } | ConvertTo-Json -Depth 4 -Compress))
    if ($metadata.Length -gt 512KB) { throw 'The incremental update inventory exceeds 512 KiB.' }
    $patch = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $stream = $patch.CreateEntry('YoloHelper-update-files.json').Open()
        try { $stream.Write($metadata, 0, $metadata.Length) }
        finally { $stream.Dispose() }
        foreach ($name in $targetFiles.Keys) {
            $target = $targetFiles[$name]
            # Access by the exact path so case changes produce replacement files.
            if ($baseFiles.Contains($name) -and $baseFiles[$name].size -eq $target.size -and
                $baseFiles[$name].sha256 -ceq $target.sha256) { continue }
            $source = $targetArchive.GetEntry($name).Open()
            try {
                $destination = $patch.CreateEntry($name).Open()
                try { $source.CopyTo($destination) }
                finally { $destination.Dispose() }
            } finally { $source.Dispose() }
        }
    } finally { $patch.Dispose() }
    [IO.File]::Move($temporary, $path)
    Write-Output $path
} finally {
    $targetArchive.Dispose()
    [IO.File]::Delete($temporary)
}
