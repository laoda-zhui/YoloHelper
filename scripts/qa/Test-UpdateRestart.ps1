#Requires -Version 7.4
[CmdletBinding()]
param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
& (Join-Path $repo 'scripts/Invoke-DevTask.ps1') -Task {
    param($scratch)
    $src = [IO.Directory]::CreateDirectory((Join-Path $scratch 'source')).FullName
    $project = Join-Path $src 'Restart.csproj'
    Get-ChildItem -LiteralPath (Join-Path $repo 'Services') -File -Filter 'Update*.cs' |
        Copy-Item -Destination $src
    [IO.File]::WriteAllText($project,@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>YoloHelper</AssemblyName>
    <Product>YoloHelper</Product>
    <DebugType>None</DebugType>
  </PropertyGroup>
  <ItemGroup>
    <Using Include="YoloStudio.Services.TestUI" Static="true" />
  </ItemGroup>
</Project>
'@)
    [IO.File]::WriteAllText((Join-Path $src 'Program.cs'),@'
using YoloStudio.Services;
var temp = Path.GetTempPath();
var trace = Path.Combine(temp, "trace.txt");
File.AppendAllText(trace, $"{Environment.ProcessId}|{UpdateService.CurrentVersion}|{args.FirstOrDefault()}\n");
if (args is [UpdateInstaller.ApplyArgument, _]) return await UpdateInstaller.RunHelperAsync(args);
if (args is [UpdateInstaller.RestartArgument, var job, var result])
{
    await UpdateInstaller.CleanCompletedJobAsync(job);
    File.WriteAllText(Path.Combine(temp,"complete.txt"), result);
    return 0;
}
if (args is ["test-start", var stage])
{
    await UpdateInstaller.StartAsync(stage,CancellationToken.None);
    return 0;
}
return 2;
namespace YoloStudio.Services
{
    static class TestUI
    {
        public const bool IsChinese = false;
        public static string T(string zh, string en) => en;
    }
    static class MessageDialog
    {
        public static void ShowNotice(object? owner,string title,string message,bool warning) =>
            File.WriteAllText(Path.Combine(Path.GetTempPath(),"failure.txt"), message);
    }
}
'@)
    $install = Join-Path $scratch '程序 旧版'
    $stage = Join-Path $scratch 'stage'
    foreach ($id in '1.0.0','1.0.1') {
        $out = if ($id -eq '1.0.0') { $install } else { $stage }
        & $Dotnet publish $project -c Release --disable-build-servers -r win-x64 --self-contained true "-p:Version=$id" -o $out
        if ($LASTEXITCODE) {throw 'Restart test build failed.'}
    }
    $keep = Join-Path $install 'uninstall\keep.txt'
    [void][IO.Directory]::CreateDirectory((Split-Path $keep))
    [IO.File]::WriteAllText($keep, 'must remain')
    $process = Start-Process -FilePath (Join-Path $install 'YoloHelper.exe') -ArgumentList @('test-start', ('"'+$stage+'"')) -WindowStyle Hidden -WorkingDirectory $install -PassThru
    if (!$process.WaitForExit(60000) -or $process.ExitCode) {throw 'Launcher failed.'}
    $complete = Join-Path $scratch 'complete.txt'
    $failure = Join-Path $scratch 'failure.txt'
    $until = [DateTime]::UtcNow.AddMinutes(2)
    while (!(Test-Path -LiteralPath $complete) -and !(Test-Path -LiteralPath $failure) -and [DateTime]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 200
    }
    if (Test-Path -LiteralPath $failure) { throw (Get-Content -LiteralPath $failure -Raw) }
    $trace = @(Get-Content -LiteralPath (Join-Path $scratch 'trace.txt'))
    $trace
    if ($trace.Count -ne 3 -or ($trace | ForEach-Object { $_.Split('|')[0] } | Sort-Object -Unique).Count -ne 3 -or
        $trace[0] -notmatch '\|1\.0\.0\|test-start$' -or $trace[1] -notmatch '\|1\.0\.0\|--apply-update$' -or
        $trace[2] -notmatch '\|1\.0\.1\|--finish-update$' -or [IO.File]::ReadAllText($complete) -cne 'updated' -or
        [IO.File]::ReadAllText($keep) -cne 'must remain' -or
        (Get-ChildItem -LiteralPath $scratch -Directory -Filter 'YoloHelper-install-*')) {
        throw 'Restart, cleanup or preservation check failed.'
    }
    Write-Host 'PASS: old app, isolated helper, new app, job cleanup and unrelated file preservation.'
}
