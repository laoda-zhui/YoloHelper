[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$ReleaseNotesPath
)

$ErrorActionPreference = 'Stop'
$zip = Get-Item -LiteralPath $ZipPath
$notesFile = Get-Item -LiteralPath $ReleaseNotesPath
if ($zip -isnot [IO.FileInfo] -or $zip.Name -cne "YoloHelper-$($Version.Substring(1))-win-x64.zip") {
    throw 'The ZIP name does not match the release version.'
}
if ($notesFile -isnot [IO.FileInfo] -or $notesFile.Length -gt 65536) {
    throw 'Release notes must be a UTF-8 file of at most 64 KiB.'
}

$notes = [IO.File]::ReadAllText($notesFile.FullName, [Text.UTF8Encoding]::new($false, $true))
$manifest = [ordered]@{
    version = $Version
    notes = $notes.Trim()
    size = $zip.Length
    sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip.FullName).Hash.ToLowerInvariant()
}
$destination = Join-Path $zip.DirectoryName 'YoloHelper-update.json'
[IO.File]::WriteAllText($destination, ($manifest | ConvertTo-Json -Depth 2), [Text.UTF8Encoding]::new($false))
Write-Output $destination
