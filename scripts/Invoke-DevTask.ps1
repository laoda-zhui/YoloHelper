#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][scriptblock]$Task,
    [ValidateSet('QA', 'Build')][string]$Kind = 'QA'
)

$ErrorActionPreference = 'Stop'
$devRoot = $env:YOLOSTUDIO_DEV_ROOT
if (!$devRoot -and [IO.Directory]::Exists('E:\YoloStudioDev')) { $devRoot = 'E:\YoloStudioDev' }
if ($devRoot -and ![IO.Path]::IsPathFullyQualified($devRoot)) { throw 'YOLOSTUDIO_DEV_ROOT must be an absolute path.' }
$temporaryRoot = if ($devRoot) { Join-Path $devRoot 'Temp' } else { [IO.Path]::GetTempPath() }
$temporaryRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Directory]::CreateDirectory($temporaryRoot).FullName)
$scratch = [IO.Directory]::CreateDirectory((Join-Path $temporaryRoot "YoloStudio-$Kind-$([Guid]::NewGuid().ToString('N'))")).FullName
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$previousTmpDir = $env:TMPDIR
$previousDevRoot = $env:YOLOSTUDIO_DEV_ROOT
try {
    $env:TEMP = $env:TMP = $env:TMPDIR = $scratch
    if ($Kind -eq 'QA') { $env:YOLOSTUDIO_DEV_ROOT = $scratch }
    & $Task $scratch
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    $env:TMPDIR = $previousTmpDir
    $env:YOLOSTUDIO_DEV_ROOT = $previousDevRoot
    $resolved = Get-Item -LiteralPath $scratch -Force -ErrorAction SilentlyContinue
    if ($resolved -is [IO.DirectoryInfo] -and $resolved.FullName -ieq $scratch -and
        $resolved.Parent.FullName -ieq $temporaryRoot -and
        ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        try { Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Could not remove development scratch directory $scratch." }
    }
}
