<#
.SYNOPSIS
Refresh the local update history from published stable GitHub releases.
.EXAMPLE
./scripts/Import-ReleaseHistory.ps1
.NOTES
The command reads GitHub releases and writes a local JSON file.
#>
#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Gh = 'gh',
    [string]$OutputPath = (Join-Path $PSScriptRoot 'release-history.json')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'laoda-zhui/YoloHelper'
$manifestName = 'YoloHelper-update.json'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$maxNotes = 64KB
$maxManifest = 512KB
$pages = & $Gh api --hostname github.com --paginate --slurp "repos/$repo/releases?per_page=100"
if ($LASTEXITCODE -ne 0) { throw 'Unable to list the published GitHub releases.' }
$releases = foreach ($page in (($pages -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable -NoEnumerate)) {
    $page | Where-Object { $_.draft -eq $false -and $_.prerelease -eq $false -and $_.tag_name -cmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' }
}
if (-not $releases) { throw 'No stable GitHub releases were found.' }

function Normalize-Notes($Text) {
    if ($Text -isnot [string]) { return '' }
    $notes = ($Text -replace '\r\n?', "`n").Trim()
    if ($utf8.GetByteCount($notes) -gt $maxNotes) { throw "Release notes exceed the 64 KiB limit for $version." }
    return $notes
}

$history = foreach ($release in ($releases | Sort-Object { [version]$_.tag_name.Substring(1) } -Descending)) {
    $version = $release.tag_name
    $notes = ''
    $english = ''
    $assets = @($release.assets | Where-Object { $_.name -ceq $manifestName -and $_.state -ceq 'uploaded' })
    if ($assets.Count -gt 1) { throw "More than one $manifestName exists for $version." }
    if ($assets.Count -eq 1) {
        $asset = $assets[0]
        if ($asset.size -lt 1 -or $asset.size -gt $maxManifest) { throw "Invalid manifest size for $version." }
        $url = "https://github.com/$repo/releases/download/$version/$manifestName"
        $response = Invoke-WebRequest $url -TimeoutSec 30 -MaximumRedirection 5
        $bytes = [byte[]]$response.Content
        $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
        if ($bytes.Length -ne $asset.size -or ($asset.digest -and $asset.digest -cne "sha256:$digest")) {
            throw "The public update manifest differs from the GitHub attachment for $version."
        }
        $manifest = $utf8.GetString($bytes) | ConvertFrom-Json -AsHashtable
        if ($manifest.version -cne $version) { throw "The manifest version does not match $version." }
        $notes = Normalize-Notes ($manifest.latest_notes ?? $manifest.notes)
        $english = Normalize-Notes ($manifest.latest_notes_en ?? $manifest.notes_en)
    }

    if (-not $notes -or -not $english) {
        $body = Normalize-Notes $release.body
        if ($body -match '(?s)^\s*##\s+简体中文\s+(?<zh>.+?)\s+##\s+English\s+(?<en>.+)$') {
            if (-not $notes) { $notes = $Matches.zh.Trim() }
            if (-not $english) { $english = $Matches.en.Trim() }
        } elseif (-not $notes -and -not $english) {
            $notes = $body
        }
    }
    if (-not $notes -and -not $english) { throw "No release notes were found for $version." }
    if (-not $notes) { $notes = $english }
    $record = [ordered]@{ version = $version; notes = $notes }
    if ($english) { $record['notes_en'] = $english }
    $record
    Write-Host "Read $version"
}

$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$output = ConvertTo-Json -InputObject @($history) -Depth 3
[IO.File]::WriteAllText($destination, "$output`n", $utf8)
Write-Host "Saved $(@($history).Count) releases to $destination."
