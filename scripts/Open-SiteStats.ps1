#Requires -Version 5.1
[CmdletBinding()]
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
Add-Type -AssemblyName System.Windows.Forms
$path = Join-Path $env:LOCALAPPDATA 'YoloHelperRelease\Stats\admin.bin'
if (![IO.File]::Exists($path)) { throw '请使用最初配置后台的 Windows 账户。' }
$raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
try {
    if ($raw.Length -ne 46) { throw '本机保存的后台密钥无效。' }
    if ($CheckOnly) { Write-Host 'The protected key is available to the current Windows user.'; return }
    $key = [Text.Encoding]::UTF8.GetString($raw)
} finally { [Array]::Clear($raw,0,$raw.Length) }
$url = 'https://update.huchengrui.me/admin/'
Start-Process -FilePath $url
$confirm = [Windows.Forms.MessageBox]::Show(
    "已打开 $url"+[Environment]::NewLine+[Environment]::NewLine+
    '要复制管理员密钥吗？请只在这个网址的登录框中粘贴。已登录时可选择“否”。'+[Environment]::NewLine+
    '密钥将在 60 秒后从剪贴板中清除。','YoloHelper · 数据后台','YesNo','Question')
if ($confirm -ne 'Yes') { return }
$item = New-Object Windows.Forms.DataObject
$item.SetText($key)
$item.SetData('ExcludeClipboardContentFromMonitorProcessing', [IO.MemoryStream]::new([byte[]](0,0,0,0)))
[Windows.Forms.Clipboard]::SetDataObject($item,$true,10,100)
Write-Host '已复制，请在下载中心的后台登录框中按 Ctrl+V。'
try {
    for ($n = 0; $n -lt 60; $n++) {
        Start-Sleep -Seconds 1
        if ([Windows.Forms.Clipboard]::GetText() -cne $key) { break }
    }
} finally {
    if ([Windows.Forms.Clipboard]::GetText() -ceq $key) { [Windows.Forms.Clipboard]::Clear() }
}
