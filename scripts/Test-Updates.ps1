#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$Dotnet = 'dotnet',
    [string]$BaseDirectory,
    [string]$Screenshots,
    [switch]$Online,
    [switch]$Web,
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
    $from = if ($receipt.deltaBases) {
        ($receipt.deltaBases.Keys | ForEach-Object { [version]$_.Substring(1) } | Sort-Object -Descending | Select-Object -First 1).ToString()
    } else { '1.0.0' }
    & $Dotnet build $testProject -c Release --disable-build-servers "-p:Version=$from" "-p:DirectoryBuildTargetsPath=$targets" -o (Join-Path $scratch 'bin')
    if ($LASTEXITCODE) { throw 'Updater test build failed.' }
    $arguments = @($site, $directory, $BaseDirectory, $receipt.version, "$Screenshots", "$Online", "$IncludeGitHub")
    & $Dotnet (Join-Path $scratch 'bin/TestUpdates.dll') @arguments
    if ($LASTEXITCODE) { throw 'Updater regression failed.' }
    if ($Web) {
        & node (Join-Path $PSScriptRoot 'qa/update-site.cjs') $site $directory "$Screenshots" "$Online"
        if ($LASTEXITCODE) { throw 'Web download regression failed.' }
    }
}
