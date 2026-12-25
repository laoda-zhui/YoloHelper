#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$ReleaseDirectory,
    [string]$ReleaseNotesPath,
    [string]$EnglishReleaseNotesPath,
    [string]$Dotnet,
    [string]$GitHubCli,
    [string]$EdgeOneCli,
    [string]$InnoSetupCompiler,
    [switch]$RestoreBases,
    [switch]$FullOnly,
    [switch]$SignFeed,
    [switch]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path -Parent $PSScriptRoot
$github = 'laoda-zhui/YoloHelper'
$base = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'YoloHelperRelease'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')

function Invoke-Git([Parameter(ValueFromRemainingArguments)][string[]]$Arguments) {
    $output = & git -C $repo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $($Arguments[0])." }
    $output
}

function Invoke-Gh([string[]]$Arguments, [switch]$AllowMissing) {
    $output = (& $gh @Arguments 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        if ($AllowMissing -and $output.Trim() -eq 'release not found') { return $null }
        throw "GitHub CLI failed: $output"
    }
    $output
}

function Get-GitHubRelease {
    $json = Invoke-Gh @('release', 'view', $version, '--repo', $github, '--json', 'tagName,isDraft,isPrerelease,assets') -AllowMissing
    if ($json) { $json | ConvertFrom-Json -AsHashtable }
}

function Get-LatestTag {
    $json = Invoke-Gh @('release', 'view', '--repo', $github, '--json', 'tagName') -AllowMissing
    if ($json) { ($json | ConvertFrom-Json).tagName }
}

function Get-AssetMetadata([string]$Directory) {
    $assets = [ordered]@{}
    foreach ($name in $receiptNames) {
        $file = Get-Item -LiteralPath (Join-Path $Directory $name)
        if ($file -isnot [IO.FileInfo] -or $file.Length -le 0) { throw "Missing or empty release file: $name." }
        $assets[$name] = @{
            size = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    $assets
}

function Assert-PublicGitHubAsset([Net.Http.HttpClient]$Http, [string]$Name, $Asset) {
    $urlToGet = [uri]"https://github.com/$github/releases/download/$version/$Name"
    $response = $null
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(15))
    try {
        for ($redirect = 0; $redirect -lt 6; $redirect++) {
            if (-not $urlToGet.IsAbsoluteUri -or $urlToGet.Scheme -ne 'https' -or
                -not $urlToGet.IsDefaultPort -or $urlToGet.UserInfo -or $urlToGet.Host -notin @('github.com', 'release-assets.githubusercontent.com', 'objects.githubusercontent.com')) {
                throw "Unexpected download URL or redirect for $Name."
            }
            $response = $http.GetAsync($urlToGet, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token).GetAwaiter().GetResult()
            if ([int]$response.StatusCode -notin @(301, 302, 303, 307, 308)) { break }
            if (-not $response.Headers.Location) { throw "Missing download redirect for $Name." }
            $urlToGet = [uri]::new($urlToGet, $response.Headers.Location)
            $response.Dispose()
            $response = $null
        }
        if (-not $response -or [int]$response.StatusCode -ne 200) {
            throw "Public download failed for $Name at $($urlToGet.Host) (HTTP $([int]$response.StatusCode))."
        }
        if ($null -ne $response.Content.Headers.ContentLength -and $response.Content.Headers.ContentLength -ne $Asset.size) {
            throw "Unexpected public download size for $Name."
        }
        $body = $response.Content.ReadAsStreamAsync($timeout.Token).GetAwaiter().GetResult()
        $hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
        try {
            $buffer = [byte[]]::new(131072)
            $size = 0L
            while (($count = $body.ReadAsync($buffer, 0, $buffer.Length, $timeout.Token).GetAwaiter().GetResult()) -gt 0) {
                $size += $count
                if ($size -gt $Asset.size) { throw "Public download exceeds expected size for $Name." }
                $hash.AppendData($buffer, 0, $count)
            }
            if ($size -ne $Asset.size -or [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant() -cne $Asset.sha256) {
                throw "Public download does not match the SHA-256 for $Name."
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

function Get-ReleaseDeltaAssets([string]$Directory) {
    $manifestFile = Get-Item -LiteralPath (Join-Path $Directory 'YoloHelper-update.json')
    if ($manifestFile -isnot [IO.FileInfo] -or $manifestFile.Length -gt 512KB) { throw 'Invalid update manifest file.' }
    $manifest = Get-Content -LiteralPath $manifestFile.FullName -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    if ($manifest.version -cne $version) { throw 'The update manifest version does not match the release.' }
    Get-UpdateDeltaAssets $manifest $version
}

function Assert-PublicDeltaBase([string]$BaseTag, $Asset) {
    if ($Asset -isnot [System.Collections.IDictionary] -or $Asset.sha256 -isnot [string] -or
        $Asset.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $Asset.size -le 0) { throw 'Invalid base ZIP metadata.' }
    $baseName = "YoloHelper-$($BaseTag.Substring(1))-win-x64.zip"
    $public = Invoke-Gh @('release', 'view', $BaseTag, '--repo', $github, '--json', 'tagName,isDraft,isPrerelease,assets') |
        ConvertFrom-Json -AsHashtable
    $matching = @($public.assets | Where-Object { $_.name -ceq $baseName })
    if ($public.tagName -cne $BaseTag -or $public.isDraft -ne $false -or $public.isPrerelease -ne $false -or
        $matching.Count -ne 1 -or $matching[0].state -cne 'uploaded' -or
        $matching[0].size -ne $Asset.size -or $matching[0].digest -cne "sha256:$($Asset.sha256)") {
        throw "Base ZIP for $BaseTag does not match the public GitHub release."
    }
}

function New-ReleaseDeltas([string]$TargetZip, [System.Collections.IDictionary]$BaseReceipts) {
    if ([version]$projectVersion -le [version]'1.20.0' -or ($BuildOnly -and !$RestoreBases -and !(Test-Path -LiteralPath $base -PathType Container))) { return }
    $remaining = $deltaBudget
    if ($BuildOnly -and !$RestoreBases) {
        $tags = Get-ChildItem -LiteralPath $base -Directory | Where-Object {
            $_.Name -cmatch "^v$deltaVersionPattern$" -and [version]$_.Name.Substring(1) -ge [version]'1.20.0' -and
            [version]$_.Name.Substring(1) -lt [version]$projectVersion -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'release-receipt.json'))
        } | Sort-Object { [version]$_.Name.Substring(1) } -Descending | Select-Object -First $maxDeltaBases -ExpandProperty Name
    } else {
        $tags = Get-RecentDeltaTags $gh $version
    }
    foreach ($baseTag in $tags) {
        $baseName = "YoloHelper-$($baseTag.Substring(1))-win-x64.zip"
        $baseZip = Join-Path $base "$baseTag/$baseName"
        if ($BuildOnly -and !$RestoreBases) {
            $record = Get-Content -LiteralPath (Join-Path $base "$baseTag/release-receipt.json") -Raw | ConvertFrom-Json -AsHashtable
            $asset = $record.assets[$baseName]
            if ($record.version -cne $baseTag -or $asset.sha256 -cnotmatch '^[0-9a-f]{64}$' -or
                !(Test-Path -LiteralPath $baseZip -PathType Leaf) -or $asset.size -ne (Get-Item -LiteralPath $baseZip).Length -or
                (Get-FileHash -LiteralPath $baseZip).Hash -ine $asset.sha256) {
                Write-Warning "Skipping missing or invalid local base $baseTag."
                continue
            }
        } else {
            $asset = Restore-DeltaBase $gh $base $baseTag
        }
        try {
            $deltaPath = & (Join-Path $PSScriptRoot 'New-DeltaPackage.ps1') -BaseZipPath $baseZip -ZipPath $TargetZip
            $length = (Get-Item -LiteralPath $deltaPath).Length
            if ($length -gt $remaining -or $length -ge (Get-Item -LiteralPath $TargetZip).Length) {
                [IO.File]::Delete($deltaPath)
                Write-Host "Skipping incremental update from $baseTag because its download is too large."
                continue
            }
            $remaining -= $length
            $BaseReceipts[$baseTag] = $asset
            Write-Host "Built incremental update from $baseTag ($length bytes)"
            $deltaPath
        } catch {
            if (!$BuildOnly -or $RestoreBases) { throw }
            Write-Warning "Skipping incremental update from $baseTag. $($_.Exception.Message)"
        }
    }
}

function Find-MissingGitHubAssets($Release) {
    if ($Release.tagName -cne $version -or $Release.isPrerelease -ne $false) { throw "Invalid GitHub release for $version." }
    foreach ($name in $assetNames) {
        $matches = @($Release.assets | Where-Object { $_.name -ieq $name })
        if ($matches.Count -eq 0) { $name; continue }
        if ($matches.Count -eq 1 -and $Release.isDraft -and $matches[0].name -ceq $name -and
            $matches[0].state -ceq 'starter') {
            # A failed GitHub upload can leave an empty starter asset in a draft.
            Invoke-Gh @('release', 'delete-asset', $version, $name, '--repo', $github, '--yes') | Out-Null
            $name
            continue
        }
        $asset = $matches[0]
        if ($matches.Count -ne 1 -or $asset.name -cne $name -or $asset.state -cne 'uploaded' -or
            $asset.size -ne $assets[$name].size -or $asset.digest -cne "sha256:$($assets[$name].sha256)") {
            throw "GitHub has a conflicting release asset: $name. The published file was preserved."
        }
    }
}

if (Invoke-Git status --porcelain) { throw 'Commit the release changes before publishing.' }
$commit = Invoke-Git rev-parse HEAD
$projectVersion = ([xml](Get-Content -LiteralPath (Join-Path $repo 'YOLOStudio.csproj') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$version = "v$projectVersion"
if ($version -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'Expected an app version in X.Y.Z format.' }
$tag = "refs/tags/$version"
$zipName = "YoloHelper-$projectVersion-win-x64.zip"
$setupName = "YoloHelper-$projectVersion-win-x64-setup.exe"
$assetNames = @($zipName, $setupName, 'YoloHelper-update.json', 'USER_GUIDE.md')
if (!$ReleaseDirectory) { $ReleaseDirectory = Join-Path $base $version }
$directory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReleaseDirectory)
$receiptPath = Join-Path $directory 'release-receipt.json'

if ($BuildOnly -and $RestoreBases) {
    $gh = $GitHubCli
    if (!$gh) { $gh = if (Test-Path "$base/tools/gh/gh.exe") { "$base/tools/gh/gh.exe" } else { 'gh' } }
}
if (!$BuildOnly) {
    if ((Invoke-Git branch --show-current) -cne 'main') { throw 'Run publication from the main branch.' }
    $origin = Invoke-Git config --get remote.origin.url
    $pushUrl = & git -C $repo config --get-all remote.origin.pushurl
    foreach ($url in @($origin) + @($pushUrl)) {
        if ($url -cnotin @("https://github.com/$github.git", "https://github.com/$github")) {
            throw 'The configured origin must be the official GitHub repository over HTTPS.'
        }
    }
    if (!$GitHubCli) {
        $localGh = Join-Path $base 'tools/gh/gh.exe'
        $GitHubCli = if (Test-Path -LiteralPath $localGh -PathType Leaf) { $localGh } else { 'gh' }
    }
    $gh = (Get-Command -Name $GitHubCli -CommandType Application).Source
    Invoke-Gh @('auth', 'status', '--active', '--hostname', 'github.com') | Out-Null
    $EdgeOneCli = Resolve-UpdateSiteCli $EdgeOneCli
    $latest = Get-LatestTag
    if ($latest) {
        if ($latest -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw "Unexpected GitHub Latest tag: $latest." }
        if ([version]$latest.Substring(1) -gt [version]$projectVersion) {
            throw "GitHub Latest ($latest) is newer than $version."
        }
    }
    $githubRelease = Get-GitHubRelease
    $refs = @{}
    foreach ($line in (Invoke-Git ls-remote origin refs/heads/main $tag "$tag^{}")) {
        $object, $ref = $line -split '\s+', 2
        $refs[$ref] = $object
    }
    $remoteTag = $refs[$tag]
    if ($remoteTag -and ($refs["$tag^{}"] ?? $remoteTag) -cne $commit) { throw "GitHub tag $version points to another commit." }
    $localTag = & git -C $repo rev-parse --verify --quiet "$tag^{commit}"
    if ($localTag -and $localTag -cne $commit) { throw "Local tag $version points to another commit." }
    if ($githubRelease -and !$remoteTag) { throw "GitHub release $version has no verified tag." }
}

if (Test-Path -LiteralPath $directory) {
    if (!(Test-Path -LiteralPath $receiptPath -PathType Leaf)) {
        throw "Release directory has no build receipt: $directory. Use a new folder for a fresh build."
    }
    $receipt = Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json -AsHashtable
    if ($receipt.version -cne $version -or $receipt.commit -cne $commit) { throw 'Local artifacts were built for another version or commit.' }
    $deltaAssets = @(Get-ReleaseDeltaAssets $directory)
    if ($FullOnly -and $deltaAssets.Count) { throw 'Existing receipt contains incremental packages.' }
    $assetNames += $deltaAssets | ForEach-Object Name
    $receiptNames = $assetNames + 'release-notes.md'
    if ($receipt.assets.Contains($feedName)) { $receiptNames += $feedName }
    if ($receipt.assets.Count -ne $receiptNames.Count) { throw 'The receipt does not list the expected release files.' }
    $assets = Get-AssetMetadata $directory
    foreach ($name in $receiptNames) {
        if ($receipt.assets[$name].sha256 -cne $assets[$name].sha256 -or $receipt.assets[$name].size -ne $assets[$name].size) {
            throw "Local release file changed after packaging: $name."
        }
    }
    foreach ($patch in $deltaAssets) {
        if ($assets[$patch.Name].sha256 -cne $patch.Sha256 -or $assets[$patch.Name].size -ne $patch.Size) {
            throw "The update manifest does not describe $($patch.Name)."
        }
        $baseReceipts = $receipt.deltaBases
        if ($baseReceipts -isnot [System.Collections.IDictionary] -or $baseReceipts.Count -ne $deltaAssets.Count -or
            !$baseReceipts.Contains($patch.BaseVersion)) {
            throw "The receipt does not describe the incremental base $($patch.BaseVersion)."
        }
        if (!$BuildOnly) { Assert-PublicDeltaBase $patch.BaseVersion $baseReceipts[$patch.BaseVersion] }
    }
    Write-Host "Reusing verified local files for $version"
} else {
    if ($githubRelease -and !$githubRelease.isDraft) { throw "GitHub $version is already public. Resume with its original local release directory." }
    $historyPath = Join-Path $PSScriptRoot 'release-history.json'
    $historyEntry = if (Test-Path -LiteralPath $historyPath -PathType Leaf) {
        @(Get-Content -LiteralPath $historyPath -Raw | ConvertFrom-Json -AsHashtable) | Where-Object version -CEQ $version
    }
    if ($ReleaseNotesPath -or $EnglishReleaseNotesPath) {
        if (!$ReleaseNotesPath -or !$EnglishReleaseNotesPath) { throw 'Provide both release notes files.' }
        $zh = $utf8.GetString([IO.File]::ReadAllBytes((Get-Item -LiteralPath $ReleaseNotesPath).FullName)).Trim([char]0xFEFF).Trim()
        $en = $utf8.GetString([IO.File]::ReadAllBytes((Get-Item -LiteralPath $EnglishReleaseNotesPath).FullName)).Trim([char]0xFEFF).Trim()
    } else {
        $zh = $historyEntry.notes
        $en = $historyEntry.notes_en
    }
    if ([string]::IsNullOrWhiteSpace($zh) -or [string]::IsNullOrWhiteSpace($en)) {
        throw "Add Chinese and English notes for $version to scripts/release-history.json."
    }

    if (!$Dotnet) {
        $localDotnet = Join-Path $base 'tools/dotnet/dotnet.exe'
        $Dotnet = if (Test-Path -LiteralPath $localDotnet -PathType Leaf) { $localDotnet } else { 'dotnet' }
    }
    if (!$InnoSetupCompiler) {
        $localCompiler = Join-Path $base 'tools/innosetup-6.7.4/ISCC.exe'
        $InnoSetupCompiler = if (Test-Path -LiteralPath $localCompiler -PathType Leaf) { $localCompiler } else { 'ISCC.exe' }
    }
    $compiler = (Get-Command -Name $InnoSetupCompiler -CommandType Application -ErrorAction SilentlyContinue).Source
    if (!$compiler) { throw 'Inno Setup compiler not found. Supply -InnoSetupCompiler with the path to ISCC.exe.' }
    $translation = Join-Path (Split-Path -Parent $compiler) 'Languages/ChineseSimplified.isl'
    if (!(Test-Path -LiteralPath $translation -PathType Leaf)) {
        throw "Install the matching Inno Setup ChineseSimplified.isl translation at $translation."
    }

    $parent = [IO.Directory]::CreateDirectory((Split-Path -Parent $directory)).FullName
    $stage = [IO.Directory]::CreateDirectory((Join-Path $parent ".$version-$([Guid]::NewGuid().ToString('N')).tmp")).FullName
    try {
        $package = @{ Version = $version; ReleaseDirectory = $stage; Dotnet = $Dotnet }
        & (Join-Path $PSScriptRoot 'New-PortablePackage.ps1') @package | Out-Host
        $zipPath = Join-Path $stage $zipName
        & (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task {
            param($scratch)

            $payload = Join-Path $scratch 'installer-payload'
            [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $payload)
            Write-Host "Building $setupName"
            $recipe = Join-Path $repo 'installer/YoloHelper.iss'
            & $compiler /Qp "/DAppVersion=$projectVersion" "/DPayloadDir=$payload" "/DOutputDir=$stage" $recipe
            if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
        }
        $zhPath = Join-Path $stage 'release-notes.zh-CN.md'
        $enPath = Join-Path $stage 'release-notes.en.md'
        [IO.File]::WriteAllText($zhPath, $zh, $utf8)
        [IO.File]::WriteAllText($enPath, $en, $utf8)
        $source = "https://github.com/$github/tree/$version"
        $sourceZip = "https://github.com/$github/archive/refs/tags/$version.zip"
        [IO.File]::WriteAllText((Join-Path $stage 'release-notes.md'),
            "[下载中心 / Download center]($mirrorRoot/) · [GitHub 安装包 / GitHub installer](https://github.com/$github/releases/download/$version/$setupName)`n`n## 简体中文`n`n$zh`n`n## English`n`n$en`n`n[对应源码 / Corresponding source]($source) · [Source ZIP]($sourceZip) · [AGPL-3.0-only]($source/LICENSE)`n", $utf8)
        Copy-Item -LiteralPath (Join-Path $repo 'USER_GUIDE.md') -Destination $stage
        $baseReceipts = [ordered]@{}
        $manifest = @{
            Version = $version; ZipPath = $zipPath
            ReleaseNotesPath = $zhPath; EnglishReleaseNotesPath = $enPath
            DeltaPaths = @(if (!$FullOnly) { New-ReleaseDeltas $zipPath $baseReceipts })
        }
        if (Test-Path -LiteralPath $historyPath -PathType Leaf) { $manifest['HistoryPath'] = $historyPath }
        & (Join-Path $PSScriptRoot 'New-UpdateManifest.ps1') @manifest | Out-Null
        $assetNames += $manifest.DeltaPaths | ForEach-Object { [IO.Path]::GetFileName($_) }
        $receiptNames = $assetNames + 'release-notes.md'
        $assets = Get-AssetMetadata $stage
        $receipt = [ordered]@{ version = $version; commit = $commit; assets = $assets }
        if ($baseReceipts.Count) { $receipt['deltaBases'] = $baseReceipts }
        if ($FullOnly) { $receipt['fullOnly'] = $true }
        [IO.File]::WriteAllText((Join-Path $stage 'release-receipt.json'), ($receipt | ConvertTo-Json -Depth 5), $utf8)
        if ((Invoke-Git rev-parse HEAD) -cne $commit -or (Invoke-Git status --porcelain)) {
            throw 'The checkout changed during packaging. Run the build again from the intended commit.'
        }
        [IO.Directory]::Move($stage, $directory)
    } finally {
        if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $true) }
    }
}

Write-Host "Release files: $directory"
if ($BuildOnly -and !$SignFeed) { return }

# Keep the original JSON for existing clients. New clients require the signed feed on both channels.
$assets[$feedName] = New-SignedUpdateFeed $directory $version $assets
$assetNames += $feedName
if (!$receipt.assets.Contains($feedName)) {
    $receipt.assets[$feedName] = $assets[$feedName]
}
Write-UpdateReceipt $receiptPath $receipt
if ($BuildOnly) { return }

$push = @()
if ($refs['refs/heads/main'] -cne $commit) { $push += "${commit}:refs/heads/main" }
if (!$remoteTag) {
    if (!$localTag) { Invoke-Git tag $version $commit }
    $push += $tag
}
if ($push.Count) {
    $credential = 'credential.https://github.com.helper=!"' + ($gh -replace '\\','/') + '" auth git-credential'
    $previousPrompt = $env:GIT_TERMINAL_PROMPT
    try {
        $env:GIT_TERMINAL_PROMPT = '0'
        Invoke-Git -c 'credential.https://github.com.helper=' -c $credential push --atomic origin @push
    } finally { $env:GIT_TERMINAL_PROMPT = $previousPrompt }
}

if (!$githubRelease) {
    $notes = Join-Path $directory 'release-notes.md'
    Invoke-Gh @('release', 'create', $version, '--repo', $github, '--verify-tag', '--draft', '--title',
        "YoloHelper $version", '--notes-file', $notes) | Out-Host
    $githubRelease = Get-GitHubRelease
}
$missing = @(Find-MissingGitHubAssets $githubRelease)
for ($uploadAttempt = 1; $missing.Count; $uploadAttempt++) {
    if (!$githubRelease.isDraft) { throw "GitHub $version is public and missing release files." }
    if ($uploadAttempt -gt 3) { throw 'GitHub draft is missing verified attachments after three upload attempts.' }
    Write-Host "Uploading GitHub: $($missing -join ', ')"
    $paths = @($missing | ForEach-Object { Join-Path $directory $_ })
    try { Invoke-Gh (@('release', 'upload', $version, '--repo', $github) + $paths) | Out-Host }
    catch {
        if ($uploadAttempt -ge 3) { throw }
        Write-Warning 'GitHub upload interrupted. Checking which assets are still missing.'
        Start-Sleep -Seconds (2 * $uploadAttempt)
    }
    $githubRelease = Get-GitHubRelease
    $missing = @(Find-MissingGitHubAssets $githubRelease)
}
if ($githubRelease.isDraft -or $latest -cne $version) {
    $currentLatest = Get-LatestTag
    if ($currentLatest -and [version]$currentLatest.Substring(1) -gt [version]$projectVersion) {
        throw "GitHub Latest advanced to $currentLatest during publication."
    }
    Invoke-Gh @('release', 'edit', $version, '--repo', $github, '--draft=false', '--latest') | Out-Host
}
if ((Get-LatestTag) -cne $version) { throw "GitHub Latest did not advance to $version." }
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$http = [Net.Http.HttpClient]::new($handler)
$http.Timeout = [Threading.Timeout]::InfiniteTimeSpan
$http.DefaultRequestHeaders.UserAgent.ParseAdd('YoloHelper-Release/1.0')
try {
    foreach ($name in $assetNames) {
        for ($attempt = 1; ; $attempt++) {
            try { Assert-PublicGitHubAsset $http $name $assets[$name]; break }
            catch {
                if ($attempt -ge 3) { throw }
                Write-Warning "Retrying public GitHub verification for $name."
                Start-Sleep -Seconds (2 * $attempt)
            }
        }
        Write-Host "Verified GitHub $name · $($assets[$name].sha256)"
    }
} finally { $http.Dispose() }

$publishedRefs = @{}
foreach ($line in (Invoke-Git ls-remote origin $tag "$tag^{}")) {
    $object, $ref = $line -split '\s+', 2
    $publishedRefs[$ref] = $object
}
if (!$publishedRefs[$tag] -or ($publishedRefs["$tag^{}"] ?? $publishedRefs[$tag]) -cne $commit) {
    throw "GitHub tag $version does not point to the verified release commit."
}
Write-Host "GitHub published and verified: https://github.com/$github/releases/tag/$version"
& (Join-Path $PSScriptRoot 'Publish-UpdateSite.ps1') -ReleaseDirectory $directory -GitHubCli $gh -EdgeOneCli $EdgeOneCli
