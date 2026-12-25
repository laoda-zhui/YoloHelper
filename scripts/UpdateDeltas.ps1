$deltaVersionPattern = '(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)'
$deltaBudget = 32MB
$maxDeltaBases = 3
$firstSiteVersion = [version]'1.36.14'

function Get-DeltaPackageName([string]$Version, [string]$BaseVersion) {
    "YoloHelper-$($Version.Substring(1))-from-$($BaseVersion.Substring(1))-win-x64-update.zip"
}

function Get-UpdateDeltaAssets($Manifest, [string]$Version, [switch]$Site) {
    if (!$Manifest.Contains('delta')) { return }
    $delta = $Manifest.delta
    if ($delta -isnot [System.Collections.IDictionary] -or (!$Site -and $delta.Count -gt $maxDeltaBases)) {
        throw 'Invalid incremental update list in the manifest.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $totalSize = 0L
    foreach ($tag in $delta.Keys) {
        $patch = $delta[$tag]
        if ($tag -cnotmatch "^v$deltaVersionPattern$" -or !$seen.Add($tag) -or
            [version]$tag.Substring(1) -ge [version]$Version.Substring(1) -or
            $patch -isnot [System.Collections.IDictionary] -or ($patch.size -isnot [long] -and $patch.size -isnot [int]) -or
            $patch.size -le 0 -or $patch.size -ge $Manifest.size -or
            $patch.sha256 -isnot [string] -or $patch.sha256 -cnotmatch '^[0-9a-f]{64}$') {
            throw "Invalid incremental update metadata for $tag."
        }
        $totalSize += $patch.size
        if (!$Site -and $totalSize -gt $deltaBudget) { throw 'Incremental update files exceed the release size budget.' }
        @{
            Name = Get-DeltaPackageName $Version $tag
            BaseVersion = $tag
            Size = $patch.size
            Sha256 = $patch.sha256
        }
    }
}

function Invoke-DeltaRead([string]$Cli, [string[]]$Arguments) {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $result = & $Cli @Arguments 2>&1
        if ($LASTEXITCODE -eq 0) { return ($result -join "`n") }
        if ($attempt -lt 3) { Start-Sleep -Seconds (2 * $attempt) }
    }
    throw "GitHub release $($Arguments[1]) failed after three attempts."
}

# Fetch only public stable releases. The local cache is optional and never the authority for online builds.
function Get-RecentDeltaTags([string]$Cli, [string]$Target) {
    $list = Invoke-DeltaRead $Cli @('release','list','--repo','laoda-zhui/YoloHelper','--exclude-drafts','--exclude-pre-releases','--limit','30','--json','tagName')
    ($list | ConvertFrom-Json).tagName | Where-Object {
        $_ -cmatch "^v$deltaVersionPattern$" -and [version]$_.Substring(1) -ge [version]'1.20.0' -and
        [version]$_.Substring(1) -lt [version]$Target.Substring(1)
    } | Sort-Object { [version]$_.Substring(1) } -Descending -Unique | Select-Object -First $maxDeltaBases
}

# The site spans all compatible stable clients, independently of the rolling GitHub attachment list.
function Get-SiteDeltaTags([string]$Cli, [string]$Target) {
    if ($Target -cnotmatch "^v$deltaVersionPattern$") { throw 'Invalid target version.' }
    $published = Invoke-DeltaRead $Cli @('api','--paginate','repos/laoda-zhui/YoloHelper/releases?per_page=100',
        '--jq','.[] | select(.draft==false and .prerelease==false) | .tag_name')
    $tags = $published -split '\r?\n' | Where-Object {
        $_ -cmatch "^v$deltaVersionPattern$" -and [version]$_.Substring(1) -ge $firstSiteVersion -and
        [version]$_.Substring(1) -lt [version]$Target.Substring(1)
    } | Sort-Object { [version]$_.Substring(1) } -Descending -Unique
    if ([version]$Target.Substring(1) -gt $firstSiteVersion -and "v$firstSiteVersion" -notin $tags) {
        throw "GitHub did not return the first compatible release v$firstSiteVersion."
    }
    $tags
}

function Restore-DeltaBase([string]$Cli, [string]$Root, [string]$Tag) {
    if ($Tag -cnotmatch "^v$deltaVersionPattern$") { throw 'Invalid base tag.' }
    $name = "YoloHelper-$($Tag.Substring(1))-win-x64.zip"
    $data = Invoke-DeltaRead $Cli @('release','view',$Tag,'--repo','laoda-zhui/YoloHelper','--json','tagName,isDraft,isPrerelease,assets')
    $public = $data | ConvertFrom-Json
    $file = @($public.assets | Where-Object name -CEQ $name)
    if ($public.tagName -cne $Tag -or $public.isDraft -ne $false -or $public.isPrerelease -ne $false -or
        $file.Count -ne 1 -or $file[0].state -cne 'uploaded' -or $file[0].size -le 0 -or $file[0].size -gt 256MB -or
        $file[0].digest -cnotmatch '^sha256:[0-9a-f]{64}$') { throw "Invalid public base ZIP for $Tag." }
    $asset = @{ size = $file[0].size; sha256 = $file[0].digest.Substring(7) }
    $folder = [IO.Directory]::CreateDirectory((Join-Path $Root $Tag)).FullName
    $path = Join-Path $folder $name
    if (![IO.File]::Exists($path)) {
        Write-Host "Restoring $name from GitHub"
        $temp = "$path.$([guid]::NewGuid().ToString('N')).partial"
        try {
            Invoke-DeltaRead $Cli @('release','download',$Tag,'--repo','laoda-zhui/YoloHelper','--pattern',$name,'--output',$temp,'--clobber') | Out-Null
            if ((Get-Item -LiteralPath $temp).Length -ne $asset.size -or
                (Get-FileHash -LiteralPath $temp).Hash -ine $asset.sha256) { throw "Download failed verification for $Tag." }
            [IO.File]::Move($temp,$path)
        } finally { [IO.File]::Delete($temp) }
    } elseif ((Get-Item -LiteralPath $path).Length -ne $asset.size -or (Get-FileHash -LiteralPath $path).Hash -ine $asset.sha256) {
        throw "Local ZIP differs from GitHub for $Tag. Preserving it without using it."
    }
    $asset
}
