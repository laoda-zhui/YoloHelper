[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$ReleaseNotesPath,
    [string]$EnglishReleaseNotesPath,
    [string]$HistoryPath,
    [string[]]$DeltaPaths
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
$zip = Get-Item -LiteralPath $ZipPath
if ($zip -isnot [IO.FileInfo] -or $zip.Name -cne "YoloHelper-$($Version.Substring(1))-win-x64.zip") {
    throw 'The ZIP name does not match the release version.'
}

function Read-ReleaseNotes([string]$Path) {
    $notesFile = Get-Item -LiteralPath $Path
    if ($notesFile -isnot [IO.FileInfo] -or $notesFile.Length -gt 65536) {
        throw 'Release notes must be a UTF-8 file of at most 64 KiB.'
    }
    return [IO.File]::ReadAllText($notesFile.FullName, [Text.UTF8Encoding]::new($false, $true)).Trim()
}

$manifest = [ordered]@{
    version = $Version
    notes = Read-ReleaseNotes $ReleaseNotesPath
    size = $zip.Length
    sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip.FullName).Hash.ToLowerInvariant()
}
if ($EnglishReleaseNotesPath) {
    $manifest['notes_en'] = Read-ReleaseNotes $EnglishReleaseNotesPath
}
if ($DeltaPaths.Count) {
    $delta = [ordered]@{}
    foreach ($path in $DeltaPaths) {
        $patch = Get-Item -LiteralPath $path
        $targetVersion = [regex]::Escape($Version.Substring(1))
        if ($patch -isnot [IO.FileInfo] -or $patch.DirectoryName -ne $zip.DirectoryName -or
            $patch.Name -cnotmatch "^YoloHelper-$targetVersion-from-($deltaVersionPattern)-win-x64-update\.zip$") {
            throw 'Expected a named incremental update package beside the full ZIP.'
        }
        $baseVersion = "v$($Matches[1])"
        if ($delta.Contains($baseVersion)) { throw "Duplicate incremental update package for $baseVersion." }
        $delta[$baseVersion] = @{
            size = $patch.Length
            sha256 = (Get-FileHash -LiteralPath $patch.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    $manifest['delta'] = $delta
    Get-UpdateDeltaAssets $manifest $Version | Out-Null
}
if ($HistoryPath) {
    $historyFile = Get-Item -LiteralPath $HistoryPath
    if ($historyFile.Length -gt 512KB) { throw 'Release history exceeds 512 KiB.' }
    $notes = [IO.File]::ReadAllText($historyFile.FullName, [Text.UTF8Encoding]::new($false, $true))
    $history = @(ConvertFrom-Json -InputObject $notes -AsHashtable)
    $versions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $history) {
        if ($entry.version -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or
            !$versions.Add($entry.version) -or $entry.notes -isnot [string] -or [string]::IsNullOrWhiteSpace($entry.notes) -or
            ($null -ne $entry.notes_en -and $entry.notes_en -isnot [string])) {
            throw 'Release history has an invalid version, duplicate version, or missing notes.'
        }
    }
    $history = @($history | Where-Object { [version]$_.version.Substring(1) -lt [version]$Version.Substring(1) })
    $latest = [ordered]@{ version = $Version; notes = $manifest.notes; notes_en = $manifest.notes_en }
    $manifest['latest_notes'] = $latest.notes
    $manifest['latest_notes_en'] = $latest.notes_en
    $manifest['history'] = @($history + $latest | Sort-Object { [version]$_.version.Substring(1) })
    foreach ($language in @('notes', 'notes_en')) {
        $sections = [Collections.Generic.List[string]]::new()
        $length = 0
        foreach ($entry in ($manifest.history | Sort-Object { [version]$_.version.Substring(1) } -Descending)) {
            $body = $entry[$language]
            if ([string]::IsNullOrWhiteSpace($body)) { $body = $entry.notes }
            $section = "$($entry.version)`n$body"
            # Older clients can display at most 64 KiB of notes. Keep complete recent sections first.
            if ($sections.Count -eq 0 -and $section.Length -gt 64KB) { $section = $section.Substring(0, 64KB) }
            if ($length + $section.Length -gt 64KB) { break }
            $sections.Add($section)
            $length += $section.Length + 2
        }
        $manifest[$language] = $sections -join "`n`n"
    }
}
$destination = Join-Path $zip.DirectoryName 'YoloHelper-update.json'
$json = $manifest | ConvertTo-Json -Depth 5
if ([Text.Encoding]::UTF8.GetByteCount($json) -gt 512KB) { throw 'Update manifest exceeds 512 KiB.' }
[IO.File]::WriteAllText($destination, $json, [Text.UTF8Encoding]::new($false))
Write-Output $destination
