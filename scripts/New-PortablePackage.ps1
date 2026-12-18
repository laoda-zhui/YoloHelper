#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$Dotnet = 'dotnet'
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

$partial = "$zipPath.$([Guid]::NewGuid().ToString('N')).partial"
function New-PortableArchive([string]$stage) {
    $app = Join-Path $stage 'YoloHelper'
    Write-Host "Building YoloHelper $Version for Windows x64"
    $archivePath = Join-Path $repo 'Assets/ultralytics-8.4.230.zip'
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne 'f3e3f9edb3d69ab580fd2b0aef3bc128e0cb5a26acfba6af3d26cae864abe969') {
        throw 'The bundled Ultralytics source archive failed verification.'
    }
    & $dotnetCommand publish $project -c Release -r win-x64 --self-contained true --disable-build-servers -o $app
    if ($LASTEXITCODE -ne 0) { throw '.NET publish failed. An installed .NET 10 SDK is required.' }

    foreach ($name in @('YoloHelper.exe', 'YoloHelper.dll')) {
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app $name))
        if ($info.FileVersion -cne "$projectVersion.0" -or $info.ProductName -cne 'YoloHelper') {
            throw "Unexpected product or version in $name."
        }
    }

    # Read the SDK-generated apphost metadata without assuming a fixed PE offset.
    $exe = [IO.File]::OpenRead((Join-Path $app 'YoloHelper.exe'))
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($exe)
        try {
            foreach ($entry in $pe.ReadDebugDirectory()) {
                if ([int]$entry.Type -ne 20) { continue }
                $exe.Position = $entry.DataPointer
                if ($entry.DataSize -lt 1 -or ($exe.ReadByte() -band 1)) {
                    throw 'Unexpected CET compatibility flag on the YoloHelper apphost.'
                }
            }
        } finally { $pe.Dispose() }
    } finally { $exe.Dispose() }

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
Ultralytics v8.4.230 source and license are embedded in YoloHelper.dll.
https://github.com/ultralytics/ultralytics/tree/v8.4.230
Pretrained models are downloaded on demand.
"@
    [IO.File]::WriteAllText((Join-Path $licenseDirectory 'YoloHelper-SOURCE.txt'), $sourceInfo)
    foreach ($name in $licenses.Keys) {
        $source = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $licenses[$name] } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (!$source) { throw "NuGet runtime license missing for $name." }
        [IO.File]::Copy($source, (Join-Path $licenseDirectory $name), $true)
    }

    foreach ($name in @('coreclr.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
        'Renci.SshNet.dll', 'BouncyCastle.Cryptography.dll', 'Microsoft.Extensions.Logging.Abstractions.dll',
        'Microsoft.Extensions.DependencyInjection.Abstractions.dll', 'licenses/SSH.NET-LICENSE.txt',
        'licenses/BouncyCastle-LICENSE.txt', 'licenses/Microsoft.Extensions-LICENSE.txt', 'licenses/Microsoft.Extensions-NOTICES.txt',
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
            if ($file.Extension -eq '.pt' -or $file.Name -like 'ultralytics-*.zip') { throw "Unexpected offline asset: $file" }
            $relative = [IO.Path]::GetRelativePath($app, $file.FullName).Replace('\', '/')
            if ($relative.StartsWith('Worker/') -and $relative -notin 'Worker/runner.py','Worker/auto_annotation.py') {
                throw "Older update helpers reject this Worker file: $relative"
            }
            # The WebView2 SDK ships IntelliSense files that are not used at runtime.
            if ($relative -cmatch '^Microsoft\.Web\.WebView2\.(Core|WinForms|Wpf)\.xml$') { continue }
            if ($relative -cnotmatch '^[a-zA-Z0-9._/-]+$') { throw "Invalid portable file path $relative." }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "YoloHelper/$relative")
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($partial, $zipPath)
    $zipPath
}

try {
    & (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Kind Build -Task { param($stage) New-PortableArchive $stage }
} finally {
    [IO.File]::Delete($partial)
}
