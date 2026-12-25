#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$Dotnet = 'dotnet',
    [string]$BaseDirectory,
    [string]$Screenshots,
    [switch]$Online,
    [switch]$Web,
    [switch]$PreviousClients,
    [switch]$IncludeGitHub
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$directory = (Get-Item -LiteralPath $ReleaseDirectory).FullName
if (!$BaseDirectory) { $BaseDirectory = Split-Path $directory }
$receipt = Get-Content -LiteralPath (Join-Path $directory 'release-receipt.json') -Raw | ConvertFrom-Json -AsHashtable
. (Join-Path $PSScriptRoot 'UpdateDeltas.ps1')
. (Join-Path $PSScriptRoot 'UpdateMirror.ps1')
if (!(Test-Path -LiteralPath (Join-Path $directory $feedName))) { throw "Signed feed missing: $feedName" }
if ($Screenshots) { $Screenshots = [IO.Directory]::CreateDirectory($Screenshots).FullName }
& (Join-Path $PSScriptRoot 'Invoke-DevTask.ps1') -Task {
    param($scratch)
    $site = Join-Path $scratch 'site'
    New-SignedUpdateFeed $directory $receipt.version $receipt.assets $site | Out-Null
    if ($PreviousClients) {
        # These assemblies execute in the test process. Use only the exact archives recorded at build time.
        if (!$receipt.deltaBases -and !(Test-Path (Join-Path $directory 'site-deltas/bases.json'))) { throw 'No previous client recorded for this build.' }
        $legacy = Get-Content -LiteralPath (Join-Path $directory 'YoloHelper-update.json') -Raw | ConvertFrom-Json -AsHashtable
        $patches = @(Get-UpdateDeltaAssets $legacy $receipt.version)
        if ($patches.Count -ne ($receipt.deltaBases ?? @{}).Count) { throw 'The update bases differ from the receipt.' }
        $basesToVerify = ($receipt.deltaBases ?? @{}).Clone()
        $extra = Join-Path $directory 'site-deltas/bases.json'
        if (Test-Path -LiteralPath $extra) {
            $supplement = Get-Content -LiteralPath $extra -Raw | ConvertFrom-Json -AsHashtable
            foreach ($tag in $supplement.Keys) { $basesToVerify.Add($tag,$supplement[$tag]) }
        }
        foreach ($tag in $basesToVerify.Keys) {
            $zip = Join-Path $BaseDirectory "$tag/YoloHelper-$($tag.Substring(1))-win-x64.zip"
            $record = $basesToVerify[$tag]
            if ((Get-Item -LiteralPath $zip).Length -ne $record.size -or
                (Get-FileHash -LiteralPath $zip).Hash -ine $record.sha256) {
                throw "Archived client does not match release receipt: $tag."
            }
        }
    }
    $app = [Security.SecurityElement]::Escape((Join-Path $root 'YOLOStudio.csproj'))
    $testProject = Join-Path $scratch 'TestUpdates.csproj'
    $targets = Join-Path $scratch 'QA.targets'
    [IO.File]::WriteAllText($targets, @'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'YOLOStudio'">
    <InternalsVisibleTo Include="TestUpdates" />
  </ItemGroup>
</Project>
'@)
    [IO.File]::WriteAllText($testProject, @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <PlatformTarget>x64</PlatformTarget>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
    <ProjectReference Include="$app" />
  </ItemGroup>
</Project>
"@)
    [IO.File]::Copy((Join-Path $PSScriptRoot 'qa/Updates.cs.txt'), (Join-Path $scratch 'Program.cs'))
    $from = if ($PreviousClients -or $receipt.deltaBases) {
        ($(if ($PreviousClients) { $basesToVerify.Keys } else { $receipt.deltaBases.Keys }) | ForEach-Object { [version]$_.Substring(1) } | Sort-Object -Descending | Select-Object -First 1).ToString()
    } else { '1.0.0' }
    & $Dotnet build $testProject -c Release --disable-build-servers "-p:Version=$from" "-p:DirectoryBuildTargetsPath=$targets" -o (Join-Path $scratch 'bin')
    if ($LASTEXITCODE) { throw 'Updater test build failed.' }
    $arguments = @($site, $directory, $BaseDirectory, $receipt.version, "$Screenshots", "$Online", "$IncludeGitHub", "$PreviousClients")
    & $Dotnet (Join-Path $scratch 'bin/TestUpdates.dll') @arguments
    if ($LASTEXITCODE) { throw 'Updater regression failed.' }
    if ($Web) {
        & node (Join-Path $PSScriptRoot 'qa/update-site.cjs') $site $directory "$Screenshots" "$Online"
        if ($LASTEXITCODE) { throw 'Web download regression failed.' }
    }
}
