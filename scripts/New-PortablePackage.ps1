#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$Dotnet = 'dotnet',
    [string]$UltralyticsArchive
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'YOLOStudio.csproj'
$projectVersion = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($Version -cne "v$projectVersion") { throw "Version $Version does not match YOLOStudio.csproj ($projectVersion)." }
$dotnetCommand = (Get-Command -Name $Dotnet -CommandType Application).Source
$release = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReleaseDirectory)).FullName
$zipName = "YoloHelper-$projectVersion-win-x64.zip"
$zipPath = Join-Path $release $zipName
if ([IO.File]::Exists($zipPath)) { throw "Release ZIP already exists at $zipPath." }

$environment = Get-Content -LiteralPath (Join-Path $repo 'Services/EnvironmentService.cs') -Raw
$upstreamVersion = [regex]::Match($environment, 'const string UltralyticsVersion = "([0-9]+\.[0-9]+\.[0-9]+)"').Groups[1].Value
$upstreamHash = [regex]::Match($environment, 'const string ArchiveHash = "([0-9a-f]{64})"').Groups[1].Value
if (!$upstreamVersion -or !$upstreamHash) { throw 'Could not read the pinned Ultralytics version and SHA-256.' }
$upstreamName = "ultralytics-$upstreamVersion.zip"
$cache = Join-Path (Split-Path -Parent $release) 'downloads' $upstreamName
function Test-UpstreamArchive([string]$Path) {
    (Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ieq $upstreamHash
}

if ($UltralyticsArchive) {
    $upstream = (Get-Item -LiteralPath $UltralyticsArchive).FullName
    if (!(Test-UpstreamArchive $upstream)) { throw "Ultralytics archive SHA-256 mismatch at $upstream." }
} else {
    $upstream = @($release, $repo, (Split-Path -Parent $repo)) |
        ForEach-Object { Join-Path $_ $upstreamName } |
        Where-Object { Test-UpstreamArchive $_ } | Select-Object -First 1
    if (!$upstream) {
        if (!(Test-UpstreamArchive $cache)) {
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $cache))
            $download = "$cache.$([Guid]::NewGuid().ToString('N')).partial"
            try {
                Write-Host "Downloading $upstreamName"
                Invoke-WebRequest -Uri "https://codeload.github.com/ultralytics/ultralytics/zip/refs/tags/v$upstreamVersion" `
                    -OutFile $download -TimeoutSec 90 -MaximumRetryCount 2 -RetryIntervalSec 2
                if (!(Test-UpstreamArchive $download)) { throw 'Downloaded Ultralytics archive SHA-256 mismatch.' }
                [IO.File]::Move($download, $cache, $true)
            } finally { [IO.File]::Delete($download) }
        }
        $upstream = $cache
    }
}

$partial = "$zipPath.$([Guid]::NewGuid().ToString('N')).partial"
function New-PortableArchive([string]$stage) {
    $app = Join-Path $stage 'YoloHelper'
    Write-Host "Building YoloHelper $Version for Windows x64"
    & $dotnetCommand publish $project -c Release -r win-x64 --self-contained true --disable-build-servers -o $app
    if ($LASTEXITCODE -ne 0) { throw '.NET publish failed. An installed .NET 10 SDK is required.' }

    foreach ($name in @('YoloHelper.exe', 'YoloHelper.dll')) {
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app $name))
        if ($info.FileVersion -cne "$projectVersion.0" -or $info.ProductName -cne 'YoloHelper') {
            throw "Unexpected product or version in $name."
        }
    }

    $config = Get-Content -LiteralPath (Join-Path $app 'YoloHelper.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = @{}
    foreach ($framework in $config.runtimeOptions.includedFrameworks) { $frameworks[$framework.name] = $framework.version }
    $assetsFile = & $dotnetCommand msbuild $project -nologo -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -getProperty:ProjectAssetsFile
    if ($LASTEXITCODE -ne 0 -or ![IO.File]::Exists($assetsFile)) { throw 'Could not find the NuGet assets file for the publish build.' }
    $assets = Get-Content -LiteralPath $assetsFile -Raw | ConvertFrom-Json -AsHashtable
    $core = "microsoft.netcore.app.runtime.win-x64/$($frameworks['Microsoft.NETCore.App'])"
    $desktop = "microsoft.windowsdesktop.app.runtime.win-x64/$($frameworks['Microsoft.WindowsDesktop.App'])"
    $licenses = @{
        'dotnet-runtime-LICENSE.txt' = "$core/LICENSE.TXT"
        'dotnet-runtime-THIRD-PARTY-NOTICES.txt' = "$core/THIRD-PARTY-NOTICES.TXT"
        'windowsdesktop-runtime-LICENSE.txt' = "$desktop/LICENSE"
    }
    $licenseDirectory = [IO.Directory]::CreateDirectory((Join-Path $app 'licenses')).FullName
    $sourceInfo = @"
YoloHelper $Version — AGPL-3.0-only

Corresponding source, build scripts and installer recipe:
https://github.com/laoda-zhui/YoloHelper/tree/$Version
https://github.com/laoda-zhui/YoloHelper/archive/refs/tags/$Version.zip

See YoloHelper-LICENSE.txt and YoloHelper-THIRD-PARTY-NOTICES.txt in this folder.
The accompanying Ultralytics $upstreamVersion archive contains its upstream source and license.
"@
    [IO.File]::WriteAllText((Join-Path $licenseDirectory 'YoloHelper-SOURCE.txt'), $sourceInfo)
    foreach ($name in $licenses.Keys) {
        $source = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $licenses[$name] } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (!$source) { throw "NuGet runtime license missing for $name." }
        [IO.File]::Copy($source, (Join-Path $licenseDirectory $name), $true)
    }

    foreach ($name in @('coreclr.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
        'licenses/CsWinRT-LICENSE.txt', 'licenses/CsWinRT-NOTICE.txt', 'licenses/Unicode-Pinyin.txt', 'YoloHelper.weights.json', 'Worker/runner.py', 'Worker/auto_annotation.py',
        'licenses/YoloHelper-LICENSE.txt', 'licenses/YoloHelper-THIRD-PARTY-NOTICES.txt', 'licenses/YoloHelper-SOURCE.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $app $name) -PathType Leaf)) {
            throw "Required portable file $name is missing."
        }
    }
    Write-Host "Packing $zipName"
    $archive = [IO.Compression.ZipFile]::Open($partial, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $app -Recurse -File | Sort-Object FullName)) {
            if ($file.Extension -in '.pdb', '.pyc') { continue }
            $relative = [IO.Path]::GetRelativePath($app, $file.FullName).Replace('\', '/')
            if ($relative.StartsWith('Worker/') -and $relative -notin 'Worker/runner.py','Worker/auto_annotation.py') {
                throw "Older update helpers reject this Worker file: $relative"
            }
            # The WebView2 SDK ships IntelliSense files that are not used at runtime.
            if ($relative -cmatch '^Microsoft\.Web\.WebView2\.(Core|WinForms|Wpf)\.xml$') { continue }
            if ($relative -cnotmatch '^[a-zA-Z0-9._/-]+$') { throw "Invalid portable file path $relative." }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "YoloHelper/$relative")
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $upstream, $upstreamName, [IO.Compression.CompressionLevel]::NoCompression)
    } finally { $archive.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($partial)
    try {
        $upstreamEntry = $archive.GetEntry($upstreamName).Open()
        try {
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($upstreamEntry))
            if ($hash -ine $upstreamHash) { throw 'Packed Ultralytics archive SHA-256 mismatch.' }
        } finally { $upstreamEntry.Dispose() }
    } finally { $archive.Dispose() }
    [IO.File]::Move($partial, $zipPath)
    $zipPath
}

try {
    & (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task { param($stage) New-PortableArchive $stage }
} finally {
    [IO.File]::Delete($partial)
}
