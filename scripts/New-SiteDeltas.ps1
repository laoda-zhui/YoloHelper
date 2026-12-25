#Requires -Version 7.4
# Add direct patches to an already published website without replacing GitHub assets.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReleaseDirectory, [string]$GitHubCli)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')
$dir = (Get-Item -LiteralPath $ReleaseDirectory).FullName
$root = Split-Path $dir
if (!$GitHubCli) {
    $local = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/tools/gh/gh.exe'
    $GitHubCli = if ([IO.File]::Exists($local)) { $local } else { 'gh' }
}
$receipt = Get-Content -LiteralPath (Join-Path $dir 'release-receipt.json') -Raw | ConvertFrom-Json -AsHashtable
$tag = $receipt.version
if ($tag -cnotmatch "^v$deltaVersionPattern$" -or [version]$tag.Substring(1) -lt [version]'1.36.15') { throw 'Unsupported target.' }
$destination = Join-Path $dir 'site-deltas'
$published = & $GitHubCli release view --repo laoda-zhui/YoloHelper --json tagName,assets | ConvertFrom-Json
$source = @($published.assets | Where-Object name -CEQ $feedName)
if ($LASTEXITCODE -or $published.tagName -cne $tag -or $source.Count -ne 1 -or
    $source[0].digest -cne "sha256:$($receipt.assets[$feedName].sha256)" -or
    (Get-FileHash -LiteralPath (Join-Path $dir $feedName)).Hash -ine $receipt.assets[$feedName].sha256) {
    throw 'Expected the original GitHub Latest feed.'
}
New-SignedUpdateFeed $dir $tag $receipt.assets | Out-Null
$tags = @(Get-SiteDeltaTags $GitHubCli $tag | Where-Object {
    !$receipt.deltaBases -or !$receipt.deltaBases[$_]
})
if (!$tags.Count) { Write-Host 'All supported website versions already covered.'; return }
if (Test-Path -LiteralPath $destination) {
    $existing = Get-Content -LiteralPath (Join-Path $destination 'bases.json') -Raw | ConvertFrom-Json -AsHashtable
    $missing = @($tags | Where-Object { !$existing.Contains($_) })
    if ($missing.Count) { throw "Existing site supplement is incomplete ($missing). Preserve it outside the release folder and regenerate." }
    Write-Host "Reusing website supplement for $tags"
    return
}
$stage = [IO.Directory]::CreateDirectory((Join-Path $dir ('.extra-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $zip = "YoloHelper-$($tag.Substring(1))-win-x64.zip"
    $copy = Join-Path $stage $zip
    [IO.File]::Copy((Join-Path $dir $zip),$copy)
    $bases = [ordered]@{}
    foreach ($from in $tags) {
        $bases[$from] = Restore-DeltaBase $GitHubCli $root $from
        $old = Join-Path $root "$from/YoloHelper-$($from.Substring(1))-win-x64.zip"
        & (Join-Path $PSScriptRoot 'New-DeltaPackage.ps1') -BaseZipPath $old -ZipPath $copy
    }
    [IO.File]::Delete($copy)
    Write-UpdateReceipt (Join-Path $stage 'bases.json') $bases
    New-SignedUpdateFeed $dir $tag $receipt.assets -SignSupplement $stage | Out-Null
    [IO.Directory]::Move($stage,$destination)
    Write-Host "Prepared signed website patches for $tags"
} finally {
    if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage,$true) }
}
