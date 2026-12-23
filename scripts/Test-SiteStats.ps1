#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$Screenshots,
    [switch]$Online,
    [string]$EdgeOneCli = 'E:\YoloStudioDev\tools\edgeone-cli\node_modules\.bin\edgeone.cmd'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')
$directory = (Get-Item -LiteralPath $ReleaseDirectory).FullName
$receipt = Get-Content -LiteralPath (Join-Path $directory 'release-receipt.json') -Raw | ConvertFrom-Json -AsHashtable
if (!(Test-Path -LiteralPath (Join-Path $directory $feedName))) { throw 'Missing released signed feed.' }
if ($Screenshots) { $Screenshots = [IO.Directory]::CreateDirectory($Screenshots).FullName }
& (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Task {
    param($scratch)
    $site = Join-Path $scratch 'site'
    New-SignedUpdateFeed $directory $receipt.version $receipt.assets $site | Out-Null
    Add-StatsDependency $site $EdgeOneCli
    & node (Join-Path $PSScriptRoot 'qa/site-stats.cjs') $site "$Screenshots"
    if ($LASTEXITCODE) { throw 'Statistics regression failed.' }
    if ($Online) {
        $protected = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/Stats/admin.bin'
        $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($protected),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
        try {
            [Text.Encoding]::UTF8.GetString($raw) | & node (Join-Path $PSScriptRoot 'qa/site-stats-live.cjs') $site "$Screenshots"
            if ($LASTEXITCODE) { throw 'Live browser regression failed.' }
        } finally { [Array]::Clear($raw) }
    }
}
