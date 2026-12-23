#Requires -Version 7.4
# First run -Configure before deployment, then -Activate once. Without either switch
# login + verify the live store using a disposable key, with no production event.
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(ParameterSetName='Configure',Mandatory)][switch]$Configure,
    [Parameter(ParameterSetName='Configure')][string]$EdgeOneCli,
    [Parameter(ParameterSetName='Activate',Mandatory)][switch]$Activate
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')
$folder = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/Stats'
$keyFile = Join-Path $folder 'admin.bin'
$scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
if ($Configure) {
    $cli = Resolve-UpdateSiteCli $EdgeOneCli
    & (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task {
        param($scratch)
        Push-Location -LiteralPath $scratch
        try {
            $link = & $cli makers link -n yolohelper-probe-7c24 --mode link_existing --skip-env-sync --json 2>&1
            if ($LASTEXITCODE -or (($link -join ' ') -notmatch 'makers-okfxc8t7ipcx')) { throw 'Could not verify the existing download site.' }
            function Read-StatsSettings {
                $settings = (& $cli makers env ls -e production 2>&1) -join [Environment]::NewLine
                if ($LASTEXITCODE -or !$settings) { throw 'Cannot check the production settings.' }
                return $settings
            }
            $settings = Read-StatsSettings
            $exists = $settings.Contains('YH_STATS_ADMIN_SHA256')
            if (![IO.File]::Exists($keyFile)) {
                if ($exists) { throw 'An administrator is already configured. Use the original Windows account.' }
                [void][IO.Directory]::CreateDirectory($folder)
                $raw = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
                $secret = 'yh_' + [Convert]::ToBase64String($raw).TrimEnd('=').Replace('+','-').Replace('/','_')
                $bytes = [Text.Encoding]::UTF8.GetBytes($secret)
                $encrypted = [Security.Cryptography.ProtectedData]::Protect($bytes,$null,$scope)
                $stream = [IO.File]::Open($keyFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
                try { $stream.Write($encrypted) } finally { $stream.Dispose() }
            }
            $bytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile),$null,$scope)
            $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
            [Array]::Clear($bytes)
            if (!$exists) {
                $result = & $cli makers env set YH_STATS_ADMIN_SHA256 $digest -e production 2>&1
                if ($LASTEXITCODE -ne 0) { throw 'Could not save the admin digest.' }
                $settings = Read-StatsSettings
            }
            if (!$settings.Contains("YH_STATS_ADMIN_SHA256=$digest")) { throw 'Administrator setting does not match this machine. No rotation attempted.' }
            Write-Host 'Verified the admin digest in production and encrypted the key for the current Windows user.'
        } finally { Pop-Location }
    }
    return
}
if (![IO.File]::Exists($keyFile)) { throw 'Missing local stats key. Use the original Windows account.' }
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
function Send-StatsRequest($Fields, [int]$Expected = 200) {
    $body = $Fields | ConvertTo-Json -Compress
    try {
        $r = Invoke-WebRequest -Uri "$mirrorRoot/api/stats" -Method Post -ContentType 'application/json' -Headers @{Origin=$mirrorRoot; 'X-YH-Stats'='1'} -Body $body -MaximumRedirection 0 -WebSession $session -TimeoutSec 35 -SkipHttpErrorCheck
    } catch { throw "Stats request failed for $($Fields.op). Check the connection." }
    if ($r.StatusCode -ne $Expected -or $r.Headers['Content-Type'] -notmatch 'application/json') {
        $reason = if ($r.Content -match '"error":"([a-z_]+)"') { $Matches[1] } else { 'response' }
        throw "Stats $($Fields.op) failed with HTTP $($r.StatusCode) ($reason)."
    }
    return $r.Content | ConvertFrom-Json
}
$null = Send-StatsRequest @{op='report'} 401
$secret = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile),$null,$scope))
$auth = Send-StatsRequest @{op='login';key=$secret}
$secret = $null
try {
    $op = if ($Activate) { 'activate' } else { 'check' }
    $check = Send-StatsRequest @{op=$op}
    if (!$check.ok -or !$check.since) { throw 'Storage is not active.' }
    $data = Send-StatsRequest @{op='report';from=$auth.day;to=$auth.day}
    if ($data.timeline.Count -ne 24 -or $data.products.Count -ne 2) { throw 'Unexpected report.' }
    Write-Host "Verified private login, Blob read/write, cleanup and hourly reports. Collecting since $($data.since) (UTC+8)."
} finally {
    $null = Send-StatsRequest @{op='logout'}
}
$null = Send-StatsRequest @{op='report'} 401
Write-Host 'Verified logout. Unauthenticated reports are denied.'
