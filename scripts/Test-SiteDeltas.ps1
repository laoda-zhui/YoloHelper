#Requires -Version 7.4
# Offline regression for the website's fixed lower bound and GitHub's rolling attachment list.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
function Invoke-DeltaRead([string]$Cli, [string[]]$Arguments) {
    if ($Arguments -notcontains '--paginate') { throw 'Website release enumeration must include earlier pages.' }
    return $script:sample
}
$sample = (@('v1.37.0','v1.36.17-rc','v1.36.17') + (17..10 | ForEach-Object { "v1.36.$_" })) -join "`n"
$tags = @(Get-SiteDeltaTags 'fixture' 'v1.36.18')
if (($tags -join ',') -cne 'v1.36.17,v1.36.16,v1.36.15,v1.36.14') { throw 'Unexpected coverage.' }
$manifest = @{ size = 90MB; delta = @{} }
foreach ($tag in $tags) { $manifest.delta[$tag] = @{ size = 9MB; sha256 = 'a' * 64 } }
if (@(Get-UpdateDeltaAssets $manifest 'v1.36.18' -Site).Count -ne 4) { throw 'Site lost a base.' }
function Assert-InvalidDelta([scriptblock]$Check) {
    try { & $Check | Out-Null } catch { return }
    throw 'Invalid delta input was accepted.'
}
Assert-InvalidDelta { Get-UpdateDeltaAssets $manifest 'v1.36.18' }
$manifest.delta['v1.36.14'].size = $manifest.size
Assert-InvalidDelta { Get-UpdateDeltaAssets $manifest 'v1.36.18' -Site }
$sample = 'v1.36.17'
Assert-InvalidDelta { Get-SiteDeltaTags 'fixture' 'v1.36.18' }
Write-Host 'PASS fixed site floor, four bases, GitHub limits, size and missing releases.'
