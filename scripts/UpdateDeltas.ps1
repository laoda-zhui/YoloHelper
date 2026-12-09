$deltaVersionPattern = '(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)'
$deltaBudget = 32MB
$maxDeltaBases = 3

function Get-DeltaPackageName([string]$Version, [string]$BaseVersion) {
    "YoloHelper-$($Version.Substring(1))-from-$($BaseVersion.Substring(1))-win-x64-update.zip"
}

function Get-UpdateDeltaAssets($Manifest, [string]$Version) {
    if (!$Manifest.Contains('delta')) { return }
    $delta = $Manifest.delta
    if ($delta -isnot [System.Collections.IDictionary] -or $delta.Count -gt $maxDeltaBases) {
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
        if ($totalSize -gt $deltaBudget) { throw 'Incremental update files exceed the release size budget.' }
        @{
            Name = Get-DeltaPackageName $Version $tag
            BaseVersion = $tag
            Size = $patch.size
            Sha256 = $patch.sha256
        }
    }
}
