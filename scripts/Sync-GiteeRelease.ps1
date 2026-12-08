<#
.SYNOPSIS
Synchronize a published YoloHelper release to the official Gitee mirror.
.EXAMPLE
./scripts/Sync-GiteeRelease.ps1 -Version v1.12.0 -ReleaseDirectory C:\YoloHelperRelease
.EXAMPLE
./scripts/Sync-GiteeRelease.ps1 -Version v1.12.0 -ReleaseDirectory C:\YoloHelperRelease -VerifyOnly
.EXAMPLE
./scripts/Sync-GiteeRelease.ps1 -StoreCredential
.NOTES
The release directory must contain the exact ZIP, YoloHelper-update.json, and USER_GUIDE.md published on GitHub.
Use a Gitee token for laodazhui with repository write access. Sync checks GITEE_TOKEN, then this Windows user's stored credential, then prompts.
VerifyOnly checks local artifacts and public GitHub without authenticating or changing the mirror.
#>
#Requires -Version 7.4
[CmdletBinding(DefaultParameterSetName = 'Sync')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Sync')][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory, ParameterSetName = 'Sync')][string]$ReleaseDirectory,
    [Parameter(ParameterSetName = 'Sync')][switch]$VerifyOnly,
    [Parameter(Mandatory, ParameterSetName = 'Setup')][switch]$StoreCredential
)

$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ParameterSetName -eq 'Setup') {
    . (Join-Path $PSScriptRoot 'GiteeCredential.ps1')
    Save-YoloHelperGiteeCredential
    return
}

$ProgressPreference = 'SilentlyContinue'
$github = 'https://github.com/laoda-zhui/YoloHelper'
$gitee = 'https://gitee.com/laodazhui/yolo-helper'
$giteeApi = 'https://gitee.com/api/v5/repos/laodazhui/yolo-helper'
$tagRef = "refs/tags/$Version"
$feedRef = 'refs/heads/update-feed'
$manifestName = 'YoloHelper-update.json'
$zipName = "YoloHelper-$($Version.Substring(1))-win-x64.zip"
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$http = [Net.Http.HttpClient]::new($handler)
$http.Timeout = [TimeSpan]::FromMinutes(15)
$http.DefaultRequestHeaders.UserAgent.ParseAdd('YoloHelper-ReleaseSync/1.0')
$script:token = $null
$script:feedRepo = $null

function Invoke-Git {
    param([string[]]$Arguments, [switch]$Authenticate)
    $processInfo = [Diagnostics.ProcessStartInfo]::new('git')
    $processInfo.UseShellExecute = $false
    $processInfo.RedirectStandardOutput = $true
    $processInfo.RedirectStandardError = $true
    [void]$processInfo.Environment.Remove('GITEE_TOKEN')
    foreach ($argument in $Arguments) { $processInfo.ArgumentList.Add($argument) }
    if ($Authenticate) {
        $count = [int]$processInfo.Environment['GIT_CONFIG_COUNT']
        $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("laodazhui:$script:token"))
        $processInfo.Environment['GIT_CONFIG_COUNT'] = [string]($count + 1)
        $processInfo.Environment["GIT_CONFIG_KEY_$count"] = 'http.https://gitee.com/laodazhui/yolo-helper.git.extraHeader'
        $processInfo.Environment["GIT_CONFIG_VALUE_$count"] = "Authorization: Basic $basic"
        $processInfo.Environment['GIT_TERMINAL_PROMPT'] = '0'
        foreach ($key in @('GIT_TRACE', 'GIT_TRACE_CURL', 'GIT_CURL_VERBOSE', 'GIT_TRACE_PACKET', 'GIT_TRACE2', 'GIT_TRACE2_EVENT', 'GIT_TRACE2_PERF')) {
            [void]$processInfo.Environment.Remove($key)
        }
    }
    $process = [Diagnostics.Process]::Start($processInfo)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) {
            $errorText = $stderr.GetAwaiter().GetResult().Trim()
            if ($Authenticate) { $errorText = $errorText.Replace($script:token, '[redacted]').Replace($basic, '[redacted]') }
            throw "Git $($Arguments -join ' ') failed. $errorText"
        }
        $stdout.GetAwaiter().GetResult().Trim()
    } finally { $process.Dispose() }
}

function Get-RemoteRef([string]$Repository, [string]$Ref) {
    $line = Invoke-Git @('ls-remote', "$Repository.git", $Ref)
    if (-not $line) { return $null }
    if ($line -notmatch "^([0-9a-f]{40})\s+$([regex]::Escape($Ref))$") {
        throw "Unexpected Git ref returned for $Ref."
    }
    $Matches[1]
}

function Assert-Asset([string]$Url, $Asset, [string[]]$AllowedHosts) {
    $urlToGet = [uri]$Url
    $response = $null
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(15))
    try {
        for ($redirect = 0; $redirect -lt 6; $redirect++) {
            if (-not $urlToGet.IsAbsoluteUri -or $urlToGet.Scheme -ne 'https' -or
                -not $urlToGet.IsDefaultPort -or $urlToGet.UserInfo -or $urlToGet.Host -notin $AllowedHosts) {
                throw "Unexpected download URL or redirect for $($Asset.Name)."
            }
            $response = $http.GetAsync($urlToGet, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token).GetAwaiter().GetResult()
            if ([int]$response.StatusCode -notin @(301, 302, 303, 307, 308)) { break }
            if (-not $response.Headers.Location) { throw "Missing download redirect for $($Asset.Name)." }
            $urlToGet = [uri]::new($urlToGet, $response.Headers.Location)
            $response.Dispose()
            $response = $null
        }
        if (-not $response -or [int]$response.StatusCode -ne 200) {
            throw "Public download failed for $($Asset.Name) at $($urlToGet.Host) (HTTP $([int]$response.StatusCode))."
        }
        if ($null -ne $response.Content.Headers.ContentLength -and $response.Content.Headers.ContentLength -ne $Asset.Size) {
            throw "Unexpected public download size for $($Asset.Name)."
        }
        $body = $response.Content.ReadAsStreamAsync($timeout.Token).GetAwaiter().GetResult()
        $hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
        try {
            $buffer = [byte[]]::new(131072)
            $size = 0L
            while (($count = $body.ReadAsync($buffer, 0, $buffer.Length, $timeout.Token).GetAwaiter().GetResult()) -gt 0) {
                $size += $count
                if ($size -gt $Asset.Size) { throw "Public download exceeds expected size for $($Asset.Name)." }
                $hash.AppendData($buffer, 0, $count)
            }
            if ($size -ne $Asset.Size -or [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant() -cne $Asset.Digest) {
                throw "Public download does not match the SHA-256 for $($Asset.Name)."
            }
        } finally {
            $hash.Dispose()
            $body.Dispose()
        }
    } finally {
        if ($response) { $response.Dispose() }
        $timeout.Dispose()
    }
}

function Invoke-GiteeApi {
    param([string]$Path, [Net.Http.HttpContent]$Body, [switch]$AllowNotFound)
    $uri = "$giteeApi/$Path"
    try {
        # Gitee accepted uploads with query authentication after rejecting the form-only request as rate-limited.
        if ($null -eq $Body -or $Body -is [Net.Http.MultipartFormDataContent]) {
            $delimiter = if ($Path.Contains('?')) { '&' } else { '?' }
            $uri += "${delimiter}access_token=$([uri]::EscapeDataString($script:token))"
        }
        if ($null -eq $Body) {
            $response = $http.GetAsync($uri).GetAwaiter().GetResult()
        } else {
            $response = $http.PostAsync($uri, $Body).GetAwaiter().GetResult()
        }
    } catch { throw "Gitee API connection failed for $Path." }
    try {
        if ($AllowNotFound -and [int]$response.StatusCode -eq 404) { return $null }
        if (-not $response.IsSuccessStatusCode) { throw "Gitee API rejected $Path (HTTP $([int]$response.StatusCode))." }
        $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json -AsHashtable
    } finally { $response.Dispose() }
}

function Get-GiteeAttachments([long]$ReleaseId) {
    for ($page = 1; ; $page++) {
        $results = @(Invoke-GiteeApi "releases/$ReleaseId/attach_files?per_page=100&page=$page")
        $results
        if ($results.Count -lt 100) { break }
    }
}

function New-GiteeAttachment([long]$ReleaseId, $Asset) {
    $multipart = [Net.Http.MultipartFormDataContent]::new()
    try {
        $multipart.Add([Net.Http.StringContent]::new($script:token), 'access_token')
        $bytes = [Net.Http.StreamContent]::new([IO.File]::OpenRead($Asset.Path))
        $bytes.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
        $multipart.Add($bytes, 'file', $Asset.Name)
        Invoke-GiteeApi "releases/$ReleaseId/attach_files" -Body $multipart
    } finally { $multipart.Dispose() }
}

function Assert-GiteeAttachment($Attachment, $Asset) {
    if ([long]$Attachment.id -lt 1 -or $Attachment.name -cne $Asset.Name -or $Attachment.size -ne $Asset.Size) {
        throw "Gitee already has conflicting metadata for $($Asset.Name)."
    }
    Assert-Asset "$gitee/releases/download/$Version/$($Asset.Name)" $Asset @('gitee.com', 'foruda.gitee.com')
}

function Prepare-Feed($ManifestAsset) {
    $script:feedRepo = [IO.Directory]::CreateTempSubdirectory('YoloHelper-GiteeFeed-').FullName
    Invoke-Git @('-C', $script:feedRepo, 'init', '-q') | Out-Null
    Invoke-Git @('-C', $script:feedRepo, 'config', '--local', 'core.autocrlf', 'false') | Out-Null
    $existingRef = Get-RemoteRef $gitee $feedRef
    $previousFile = Join-Path $script:feedRepo $manifestName
    if ($existingRef) {
        Invoke-Git @('-C', $script:feedRepo, 'fetch', '-q', '--no-tags', "$gitee.git", $feedRef) -Authenticate | Out-Null
        $tree = Invoke-Git @('-C', $script:feedRepo, 'ls-tree', 'FETCH_HEAD')
        if ($tree -cnotmatch "^100644 blob [0-9a-f]{40}`t$([regex]::Escape($manifestName))$") {
            throw 'The existing Gitee update-feed branch must contain only a regular YoloHelper-update.json file.'
        }
        Invoke-Git @('-C', $script:feedRepo, 'checkout', '-q', '--detach', 'FETCH_HEAD') | Out-Null
        $previous = Get-Content -LiteralPath $previousFile -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        if ($previous.version -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw 'The current Gitee feed has an invalid version.' }
        $oldVersion = [version]$previous.version.Substring(1)
        $newVersion = [version]$Version.Substring(1)
        if ($oldVersion -gt $newVersion) { throw "Gitee update-feed already points to $($previous.version)." }
        if ($oldVersion -eq $newVersion) {
            if ((Get-FileHash -LiteralPath $previousFile -Algorithm SHA256).Hash -ine $ManifestAsset.Digest) {
                throw "Gitee update-feed already has a different manifest for $Version."
            }
            return $false
        }
    }

    [IO.File]::Copy($ManifestAsset.Path, $previousFile, $true)
    Invoke-Git @('-C', $script:feedRepo, 'add', '--', $manifestName) | Out-Null
    $sourceBlob = Invoke-Git @('-C', $script:feedRepo, 'hash-object', '--no-filters', $previousFile)
    $stagedBlob = Invoke-Git @('-C', $script:feedRepo, 'rev-parse', ":$manifestName")
    if ($sourceBlob -cne $stagedBlob) { throw 'Git changed the manifest bytes while staging the update feed.' }
    Invoke-Git @('-C', $script:feedRepo, '-c', 'user.name=YoloHelper Release Sync', '-c', 'user.email=laodazhui@users.noreply.gitee.com',
        '-c', 'commit.gpgsign=false', 'commit', '-q', '-m', "Publish update feed $Version") | Out-Null
    return $true
}

$assets = [Collections.Generic.List[object]]::new()
try {
    $folder = Get-Item -LiteralPath $ReleaseDirectory
    if ($folder -isnot [IO.DirectoryInfo]) { throw 'ReleaseDirectory must be a directory.' }
    foreach ($name in @($zipName, 'USER_GUIDE.md', $manifestName)) {
        $file = Get-Item -LiteralPath (Join-Path $folder.FullName $name)
        if ($file -isnot [IO.FileInfo] -or $file.Name -cne $name -or $file.Length -lt 1 -or $file.Length -gt 256MB -or
            ($name -ne $zipName -and $file.Length -gt 512KB)) {
            throw "Unexpected local artifact $name."
        }
        $stream = [IO.File]::Open($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
            $assets.Add(@{ Name = $name; Path = $file.FullName; Size = $stream.Length; Digest = $digest; Stream = $stream })
        } catch { $stream.Dispose(); throw }
    }
    $manifestAsset = $assets[2]
    $manifest = Get-Content -LiteralPath $manifestAsset.Path -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    if ($manifest.version -cne $Version -or $manifest.size -ne $assets[0].Size -or $manifest.sha256 -ine $assets[0].Digest) {
        throw 'The local manifest does not describe the supplied ZIP.'
    }
    $tagObject = Get-RemoteRef $github $tagRef
    if (-not $tagObject) { throw "Tag $Version does not exist on GitHub." }
    $commit = Get-RemoteRef $github "$tagRef^{}"
    if (-not $commit) { $commit = $tagObject }
    foreach ($asset in $assets) {
        Assert-Asset "$github/releases/download/$Version/$($asset.Name)" $asset @('github.com', 'release-assets.githubusercontent.com', 'objects.githubusercontent.com')
        Write-Host "Verified GitHub $($asset.Name) · $($asset.Digest)"
    }
    if ((Get-RemoteRef $github $tagRef) -cne $tagObject) { throw "GitHub tag $Version changed during verification." }
    if ($VerifyOnly) { return }

    $script:token = $env:GITEE_TOKEN
    if ([string]::IsNullOrWhiteSpace($script:token) -and $IsWindows) {
        . (Join-Path $PSScriptRoot 'GiteeCredential.ps1')
        $script:token = Read-YoloHelperGiteeCredential
    }
    if ([string]::IsNullOrWhiteSpace($script:token)) {
        $secret = Read-Host -Prompt 'Gitee personal access token' -AsSecureString
        try { $script:token = [Net.NetworkCredential]::new('', $secret).Password }
        finally { $secret.Dispose() }
    }
    if ([string]::IsNullOrWhiteSpace($script:token)) { throw 'A Gitee personal access token is required.' }

    $pushFeed = Prepare-Feed $manifestAsset
    $mirrorTag = Get-RemoteRef $gitee $tagRef
    if ($mirrorTag -and $mirrorTag -cne $tagObject) { throw "Gitee already has a different $Version tag." }
    if (-not $mirrorTag) {
        Invoke-Git @('-C', $script:feedRepo, 'fetch', '-q', '--no-tags', "$github.git", $tagRef) | Out-Null
        $fetchedTag = Invoke-Git @('-C', $script:feedRepo, 'rev-parse', '--verify', 'FETCH_HEAD')
        if ($fetchedTag -cne $tagObject) { throw "The fetched $Version tag differs from the verified GitHub tag." }
        Invoke-Git @('-C', $script:feedRepo, 'push', '--no-follow-tags', "$gitee.git", "${tagObject}:${tagRef}") -Authenticate | Out-Null
        if ((Get-RemoteRef $gitee $tagRef) -cne $tagObject) { throw "Failed to verify Gitee tag $Version." }
    }

    $release = Invoke-GiteeApi "releases/tags/$Version" -AllowNotFound
    if ($null -eq $release) {
        $notes = @($manifest.notes, $manifest.notes_en, "[GitHub release]($github/releases/tag/$Version)") |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        $metadata = @{
            access_token = $script:token; tag_name = $Version; name = "YoloHelper $Version"
            body = $notes -join "`n`n"; target_commitish = $commit; prerelease = $false
        }
        $content = [Net.Http.StringContent]::new(($metadata | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
        try { $release = Invoke-GiteeApi 'releases' -Body $content }
        finally { $content.Dispose() }
    }
    if ($release.tag_name -cne $Version -or $release.prerelease -ne $false -or [long]$release.id -lt 1) {
        throw "Unexpected Gitee release metadata for $Version."
    }
    $releaseId = [long]$release.id
    $attached = @(Get-GiteeAttachments $releaseId)
    $missing = [Collections.Generic.List[object]]::new()
    foreach ($asset in $assets) {
        $sameName = @($attached | Where-Object { $_.name -ieq $asset.Name })
        if ($sameName.Count -gt 1) { throw "Gitee has more than one attachment named $($asset.Name)." }
        if ($sameName.Count -eq 1) {
            Assert-GiteeAttachment $sameName[0] $asset
            Write-Host "Verified existing Gitee $($asset.Name) · $($asset.Digest)"
        } else { $missing.Add($asset) }
    }
    foreach ($asset in $missing) {
        $attachment = New-GiteeAttachment $releaseId $asset
        Assert-GiteeAttachment $attachment $asset
        Write-Host "Uploaded and verified Gitee $($asset.Name) · $($asset.Digest)"
    }

    if ($pushFeed) {
        Invoke-Git @('-C', $script:feedRepo, 'push', '--no-follow-tags', "$gitee.git", "HEAD:${feedRef}") -Authenticate | Out-Null
    }
    Assert-Asset "$gitee/raw/update-feed/$manifestName" $manifestAsset @('gitee.com', 'raw.giteeusercontent.com')
    Write-Host "Verified Gitee update feed for $Version."
} finally {
    foreach ($asset in $assets) { $asset.Stream.Dispose() }
    if ($script:feedRepo) {
        try { Remove-Item -LiteralPath $script:feedRepo -Recurse -Force }
        catch { Write-Warning "Could not remove temporary update-feed folder: $script:feedRepo" }
    }
    $script:token = $null
    $http.Dispose()
}
