#Requires -Version 7.4
# Can be rerun independently after GitHub publication, including after a documentation-only commit.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$EdgeOneCli,
    [string]$GitHubCli,
    [switch]$VerifyOnly,
    [switch]$Redeploy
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
if ($VerifyOnly -and $Redeploy) { throw 'Choose verification or redeployment, not both.' }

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

function Test-StatsBuild($Client, [string]$Site) {
    $page = [IO.File]::ReadAllText((Join-Path $Site 'index.html'))
    if ($page -cnotmatch '/usage\.js\?v=([A-F0-9]{16})') { return $false }
    $revision = $Matches[1]
    $info = $Client.GetStringAsync("$mirrorRoot/api/stats").GetAwaiter().GetResult() | ConvertFrom-Json
    if ($info.version -cne $tagName -or $info.build -cne $revision -or $info.configured -ne $true) { return $false }
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$mirrorRoot/api/stats")
    try {
        $request.Headers.Add('Origin', $mirrorRoot)
        $request.Headers.Add('X-YH-Stats', '1')
        $request.Content = [Net.Http.StringContent]::new('{"op":"report"}',[Text.Encoding]::UTF8,'application/json')
        $response = $Client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            return [int]$response.StatusCode -eq 401 -and ($body | ConvertFrom-Json).error -ceq 'login'
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

function Test-CurrentUpdateSite([string]$Site) {
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [timespan]::FromSeconds(10)
    $client.MaxResponseContentBufferSize = 512KB
    $client.DefaultRequestHeaders.CacheControl = [Net.Http.Headers.CacheControlHeaderValue]::Parse('no-cache')
    try {
        foreach ($item in @($feedName, 'index.html', 'YoloHelper-update.json')) {
            $rel = if ($item -eq 'index.html') { '' } else { $item }
            $data = $client.GetByteArrayAsync("$mirrorRoot/$rel").GetAwaiter().GetResult()
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data)) -cne
                (Get-FileHash -LiteralPath (Join-Path $Site $item)).Hash) { return $false }
        }
        return Test-StatsBuild $client $Site
    } catch { return $false }
    finally { $client.Dispose() }
}

function Assert-UpdateSite([string]$Site) {
    $verified = [ordered]@{}
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromMinutes(2)
    $client.MaxResponseContentBufferSize = $partSize
    $client.DefaultRequestHeaders.UserAgent.ParseAdd("YoloHelper/$($tagName.Substring(1))")
    try {
        $files = Get-ChildItem -LiteralPath $Site -File -Recurse | Where-Object {
            [IO.Path]::GetRelativePath($Site, $_.FullName).Replace('\','/') -cmatch '^(index\.html|YoloHelper-(stable|update)\.json|usage\.js|(admin|media|releases)/.+)$'
        } |
            Sort-Object { if ($_.Name -eq $feedName) { 0 } else { 1 } }, FullName
        foreach ($f in $files) {
            $name = [IO.Path]::GetRelativePath($Site, $f.FullName).Replace('\','/')
            $rel = $name
            if ($rel -eq 'index.html') { $rel = '' }
            if ($rel -eq 'admin/index.html') { $rel = 'admin/' }
            $hash = (Get-FileHash -LiteralPath $f.FullName).Hash
            for ($try = 0; ; $try++) {
                try {
                    $data = $client.GetByteArrayAsync("$mirrorRoot/$rel").GetAwaiter().GetResult()
                    if ($data.Length -ne $f.Length -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data)) -cne $hash) {
                        throw "Unexpected content for $rel."
                    }
                    Write-Host "Verified update site $name · $($f.Length) bytes · $hash"
                    $key = if ($name.StartsWith('admin/')) { $name } else { $f.Name }
                    $verified[$key] = [ordered]@{ path = "/$rel"; size = $f.Length; sha256 = $hash.ToLowerInvariant() }
                    break
                } catch {
                    if ($try -ge 4) { throw }
                    Start-Sleep -Seconds (2 * ($try + 1))
                }
            }
        }
        for ($try = 0; ; $try++) {
            try {
                if (!(Test-StatsBuild $client $Site)) { throw 'The deployed stats revision or admin configuration is missing.' }
                Write-Host 'Verified statistics function and production configuration.'
                break
            } catch {
                if ($try -ge 3) { throw }
                Start-Sleep -Seconds 3
            }
        }
    } finally { $client.Dispose() }
    $verified
}

& (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task {
    param($scratch)
    $site = Join-Path $scratch 'site'
    if (!(Test-Path -LiteralPath (Join-Path $directory $feedName) -PathType Leaf)) { throw 'Missing signed GitHub feed.' }
    if (!$VerifyOnly -and !$receipt.fullOnly -and [version]$tagName.Substring(1) -gt $firstSiteVersion) {
        & (Join-Path $PSScriptRoot 'New-SiteDeltas.ps1') -ReleaseDirectory $directory -GitHubCli $GitHubCli | Out-Host
    }
    $feed = New-SignedUpdateFeed $directory $tagName $receipt.assets $site
    if (!$VerifyOnly) {
        Push-Location -LiteralPath $scratch
        try {
            $EdgeOneCli = Resolve-UpdateSiteCli $EdgeOneCli
            Assert-GitHubLatest $feed
            if (!$Redeploy -and (Test-CurrentUpdateSite $site)) {
                Write-Host "The current feed and page already match $tagName. Verifying without a duplicate deployment."
            } else {
                Write-Host "Deploying verified $tagName to $projectName"
                Add-StatsDependency $site $EdgeOneCli
                Push-Location -LiteralPath $site
                try {
                    $result = & $EdgeOneCli makers deploy . -n $projectName -e production -a overseas --skip-ai-gateway-sync --json 2>&1
                } finally { Pop-Location }
                if ($LASTEXITCODE -ne 0 -and !(Test-CurrentUpdateSite $site)) {
                    $result | Where-Object { $_ -notmatch '(?i)https?://|secret|token|key|authorization' } | Select-Object -Last 8 | Out-Host
                    throw "EdgeOne deployment failed. Resume with Publish-UpdateSite.ps1 -ReleaseDirectory '$directory'."
                }
            }
        } finally { Pop-Location }
    }
    $verified = Assert-UpdateSite $site
    if (!$VerifyOnly) {
        Write-UpdateReceipt (Join-Path $directory 'site-receipt.json') ([ordered]@{
            version = $tagName; commit = $receipt.commit; website = $mirrorRoot; project = $projectName
            verifiedUtc = [DateTimeOffset]::UtcNow.ToString('o'); files = $verified
        })
    }
    Write-Host "Verified $tagName at $mirrorRoot/"
}
