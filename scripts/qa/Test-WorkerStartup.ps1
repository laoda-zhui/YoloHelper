#Requires -Version 7.4
# Uses only Python's standard library. The fake worker replaces the build copy.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Python, [string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$Python = (Get-Item -LiteralPath $Python).FullName
$repo = Split-Path (Split-Path $PSScriptRoot)
$tests = Join-Path $PSScriptRoot 'WorkerStartup.cs.txt'
& (Join-Path $repo 'scripts/Invoke-DevTask.ps1') -Task {
    param($scratch)
    $src = [IO.Directory]::CreateDirectory("$scratch\src").FullName
    $out = "$scratch\app"
    foreach ($pattern in '*.cs','*.xaml','*.csproj','Directory.Build.props','app.manifest','LICENSE',
            'THIRD-PARTY-NOTICES.txt','Annotation','Assets','Data','licenses','RemoteWorker','Services','Worker') {
        Copy-Item -Path (Join-Path $repo $pattern) -Destination $src -Recurse
    }
    Copy-Item -LiteralPath $tests -Destination "$src\WorkerStartup.cs"
    $options = '-p:StartupObject=YoloStudio.Services.YoloRunner','-p:OutputType=Exe'
    & $Dotnet build "$src\YOLOStudio.csproj" --disable-build-servers -c Release -o $out -v:q @options
    if ($LASTEXITCODE) { throw 'QA build failed' }
    @'
import json, os, sys
from pathlib import Path
command, case = sys.argv[1:3]
count = Path(case)
with count.open('a') as f:
    f.write('1')
def event(kind, **fields):
    print('YOLO_STUDIO_EVENT ' + json.dumps(dict(kind=kind, **fields)))
if command in ('train','classes'):
    assert os.environ['YOLOHELPER_REPORT_STAGE'] == '1'
    assert os.environ['YOLO_OFFLINE'] == 'true'
if case in ('silent', 'silent-classes'):
    sys.exit(5)
event('stage', stage='torch')
if case == 'recover' and count.stat().st_size == 2:
    event('complete', names=['example'])
    sys.exit(0)
if case == 'stderr':
    print('specific error', file=sys.stderr)
if case == 'started':
    event('state', message='started')
if case == 'weights':
    event('stage', stage='weights')
if case == 'output':
    print('ordinary output')
if case == 'other-code':
    sys.exit(7)
if case == 'missing-result':
    sys.exit(0)
sys.exit(5)
'@ | Set-Content -LiteralPath "$out\Worker\runner.py" -Encoding utf8
    & $Dotnet "$out\YoloHelper.dll" $scratch $Python
    if ($LASTEXITCODE) { throw 'Worker startup regression failed' }
}
