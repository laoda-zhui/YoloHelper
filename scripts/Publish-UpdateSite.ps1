#Requires -Version 7.4
# Can be rerun independently after GitHub publication, including after a documentation-only commit.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$EdgeOneCli,
    [string]$GitHubCli,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')
$directory = (Get-Item -LiteralPath $ReleaseDirectory).FullName
$receipt = Get-Content -LiteralPath (Join-Path $directory 'release-receipt.json') -Raw | ConvertFrom-Json -AsHashtable
$tagName = $receipt.version
if ($tagName -cnotmatch "^v$deltaVersionPattern$" -or $receipt.commit -cnotmatch '^[0-9a-f]{40}$') {
    throw 'Invalid release receipt.'
}
$projectName = 'yolohelper-probe-7c24'
if (!$GitHubCli) {
    $tool = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease/tools/gh/gh.exe'
    $GitHubCli = if ([IO.File]::Exists($tool)) { $tool } else { 'gh' }
}
if (!$VerifyOnly) {
    if (!$EdgeOneCli) {
        $tool = 'E:\YoloStudioDev\tools\edgeone-cli\node_modules\.bin\edgeone.cmd'
        $EdgeOneCli = if ([IO.File]::Exists($tool)) { $tool } else { 'edgeone.cmd' }
    }
    $EdgeOneCli = (Get-Command $EdgeOneCli -CommandType Application).Source
}

function Assert-GitHubLatest($Feed) {
    $json = & $GitHubCli release view --repo laoda-zhui/YoloHelper --json tagName,isDraft,isPrerelease,assets
    if ($LASTEXITCODE -ne 0) { throw 'Cannot check GitHub Latest.' }
    $latest = $json | ConvertFrom-Json -AsHashtable
    if ($latest.isDraft -ne $false -or $latest.isPrerelease -ne $false -or $latest.tagName -cne $tagName) {
        throw 'The mirror may only publish the current stable GitHub release.'
    }
    $expected = @{}
    foreach ($name in $receipt.assets.Keys) { $expected[$name] = $receipt.assets[$name] }
    $expected[$feedName] = $Feed
    foreach ($name in $expected.Keys) {
        if ($name -eq 'release-notes.md') { continue }
        $asset = @($latest.assets | Where-Object name -CEQ $name)
        if ($asset.Count -ne 1 -or $asset[0].state -cne 'uploaded' -or
            $asset[0].size -ne $expected[$name].size -or $asset[0].digest -cne "sha256:$($expected[$name].sha256)") {
            throw "GitHub verification failed for $name."
        }
    }
}

function Assert-UpdateSite([string]$Site) {
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromMinutes(2)
    $client.MaxResponseContentBufferSize = $partSize
    $client.DefaultRequestHeaders.UserAgent.ParseAdd("YoloHelper/$($tagName.Substring(1))")
    try {
        $files = Get-ChildItem -LiteralPath $Site -File -Recurse | Where-Object Name -CNE 'edgeone.json' |
            Sort-Object { if ($_.Name -eq $feedName) { 0 } else { 1 } }, FullName
        foreach ($f in $files) {
            $rel = [IO.Path]::GetRelativePath($Site, $f.FullName).Replace('\','/')
            if ($rel -eq 'index.html') { $rel = '' }
            $hash = (Get-FileHash -LiteralPath $f.FullName).Hash
            for ($try = 0; ; $try++) {
                try {
                    $data = $client.GetByteArrayAsync("$mirrorRoot/$rel").GetAwaiter().GetResult()
                    if ($data.Length -ne $f.Length -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data)) -cne $hash) {
                        throw "Unexpected content for $rel."
                    }
                    Write-Host "Verified update site $($f.Name) · $($f.Length) bytes · $hash"
                    break
                } catch {
                    if ($try -ge 4) { throw }
                    Start-Sleep -Seconds (2 * ($try + 1))
                }
            }
        }
    } finally { $client.Dispose() }
}

& (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task {
    param($scratch)
    $site = Join-Path $scratch 'site'
    if (!(Test-Path -LiteralPath (Join-Path $directory $feedName) -PathType Leaf)) { throw 'Missing signed GitHub feed.' }
    $feed = New-SignedUpdateFeed $directory $tagName $receipt.assets $site
    if (!$VerifyOnly) {
        Push-Location -LiteralPath $scratch
        try {
            $workspace = (& $EdgeOneCli whoami 2>&1) -join [Environment]::NewLine
            if ($LASTEXITCODE -ne 0 -or $workspace -notmatch 'Workspace Name:\s+makers-workspace\s' -or
                $workspace -notmatch 'Plan:\s+Free\s' -or $workspace -notmatch 'Status:\s+Active\b') {
                throw 'Select the active free makers-workspace with edgeone login --site china before publishing.'
            }
            Assert-GitHubLatest $feed
            Write-Host "Deploying verified $tagName to $projectName"
            $result = & $EdgeOneCli makers deploy $site -n $projectName -e production -a overseas --skip-ai-gateway-sync --json 2>&1
            if ($LASTEXITCODE -ne 0) {
                $result | Where-Object { $_ -notmatch '(?i)https?://|secret|token|key|authorization' } | Select-Object -Last 8 | Out-Host
                throw "EdgeOne deployment failed. Resume with Publish-UpdateSite.ps1 -ReleaseDirectory '$directory'."
            }
        } finally { Pop-Location }
    }
    Assert-UpdateSite $site
    Write-Host "Verified $tagName at $mirrorRoot/"
}
