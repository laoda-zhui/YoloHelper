#Requires -Version 7.4
# Sourced by Publish-Release.ps1. The Windows user key never enters the release directory.
$feedName = 'YoloHelper-stable.json'
$mirrorRoot = 'https://update.huchengrui.me'
$partSize = 8MB
$signingKeyName = 'YoloHelper.Release.v1'
$publicKeyText = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Assets/UpdateSigningKey.txt') -Raw).Trim()

function Resolve-UpdateSiteCli([string]$Path) {
    if (!$Path) {
        $tool = 'E:\YoloStudioDev\tools\edgeone-cli\node_modules\.bin\edgeone.cmd'
        $Path = if ([IO.File]::Exists($tool)) { $tool } else { 'edgeone.cmd' }
    }
    $cli = (Get-Command $Path -CommandType Application).Source
    $workspace = (& $cli whoami 2>&1) -join [Environment]::NewLine
    if ($LASTEXITCODE -ne 0 -or $workspace -notmatch 'Workspace Name:\s+makers-workspace\s' -or
        $workspace -notmatch 'Plan:\s+Free\s' -or $workspace -notmatch 'Status:\s+Active\b') {
        throw 'Select the active free makers-workspace with edgeone login --site china before publishing.'
    }
    return $cli
}

function Write-UpdateReceipt([string]$Path, $Value) {
    $temporary = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 8))
        [IO.File]::Move($temporary, $Path, $true)
    } finally { [IO.File]::Delete($temporary) }
}

function Get-UpdatePartName([string]$Name, [int]$Count, [int]$Index) {
    if ($Count -eq 1) { return $Name }
    return "$Name.part$($Index.ToString('D3', [cultureinfo]::InvariantCulture))"
}

function Get-UpdateFileInfo([string]$Path, [string]$OutputDirectory) {
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -le 0 -or $file.Length -gt 256MB -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Invalid release file $($file.Name)"
    }
    $count = [int][Math]::Ceiling($file.Length / $partSize)
    $buffer = [byte[]]::new($partSize)
    $partHasher = [Security.Cryptography.SHA256]::Create()
    $hasher = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    $stream = $file.OpenRead()
    try {
        $parts = @(for ($i = 0; $i -lt $count; $i++) {
            $length = [int][Math]::Min([long]$partSize, $file.Length - $stream.Position)
            $stream.ReadExactly($buffer, 0, $length)
            $hasher.AppendData($buffer, 0, $length)
            if ($OutputDirectory) {
                $name = Get-UpdatePartName $file.Name $count $i
                $out = [IO.File]::Open((Join-Path $OutputDirectory $name), [IO.FileMode]::CreateNew)
                try { $out.Write($buffer, 0, $length) } finally { $out.Dispose() }
            }
            [Convert]::ToHexString($partHasher.ComputeHash($buffer, 0, $length)).ToLowerInvariant()
        })
        [ordered]@{ size = $file.Length; sha256 = [Convert]::ToHexString($hasher.GetHashAndReset()).ToLowerInvariant(); parts = $parts }
    } finally {
        $stream.Dispose()
        $partHasher.Dispose()
        $hasher.Dispose()
    }
}

function New-SignedUpdateFeed([string]$Directory, [string]$Tag, $Expected, [string]$OutputDirectory) {
    if ($Tag -cnotmatch "^v$deltaVersionPattern$") { throw 'Invalid version.' }
    $manifestFile = Join-Path $Directory 'YoloHelper-update.json'
    $legacy = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json -AsHashtable
    if ($legacy.version -cne $Tag -or (Get-FileHash -LiteralPath $manifestFile).Hash -ine $Expected['YoloHelper-update.json'].sha256) {
        throw 'Unexpected legacy update manifest.'
    }
    $v = $Tag.Substring(1)
    $target = if ($OutputDirectory) { [IO.Directory]::CreateDirectory((Join-Path $OutputDirectory "releases/$Tag")).FullName }
    function Get-VerifiedUpdateFile([string]$Name, $Entry) {
        $item = Get-UpdateFileInfo (Join-Path $Directory $Name) $target
        if ($Expected[$Name].size -ne $item.size -or $Expected[$Name].sha256 -cne $item.sha256 -or
            ($Entry -and ($Entry.size -ne $item.size -or $Entry.sha256 -cne $item.sha256))) {
            throw "The update file does not match the release: $Name"
        }
        $item
    }

    $full = Get-VerifiedUpdateFile "YoloHelper-$v-win-x64.zip" $legacy
    $payload = [ordered]@{
        schema = 1; product = 'YoloHelper-win-x64'; version = $Tag
        notes = $legacy.latest_notes ?? $legacy.notes
        notes_en = $legacy.latest_notes_en ?? $legacy.notes_en
        history = $legacy.history
        size = $full.size; sha256 = $full.sha256; parts = $full.parts
        setup = Get-VerifiedUpdateFile "YoloHelper-$v-win-x64-setup.exe" $null
        delta = [ordered]@{}
    }
    foreach ($patch in (Get-UpdateDeltaAssets $legacy $Tag)) {
        $payload.delta[$patch.BaseVersion] = Get-VerifiedUpdateFile $patch.Name $patch
    }

    $data = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Depth 8 -Compress))
    $encoded = [Convert]::ToBase64String($data)
    $path = Join-Path $Directory $feedName
    $existing = Test-Path -LiteralPath $path -PathType Leaf
    $sha = [Security.Cryptography.HashAlgorithmName]::SHA256
    if ($existing) {
        $record = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        if ($record.payload -cne $encoded) { throw 'The existing signed feed describes a different build.' }
        $signature = [Convert]::FromBase64String($record.signature)
    } else {
        $key = [Security.Cryptography.CngKey]::Open($signingKeyName)
        try {
            $signer = [Security.Cryptography.ECDsaCng]::new($key)
            try {
                if ([Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()) -cne $publicKeyText) {
                    throw 'The signing key does not match the embedded release public key.'
                }
                $signature = $signer.SignData($data, $sha)
            } finally { $signer.Dispose() }
        } finally { $key.Dispose() }
    }
    $verifier = [Security.Cryptography.ECDsa]::Create()
    try {
        $read = 0
        $verifier.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($publicKeyText), [ref]$read)
        if (!$verifier.VerifyData($data, $signature, $sha)) { throw 'Release signature verification failed.' }
    } finally { $verifier.Dispose() }
    $json = [ordered]@{ payload = $encoded; signature = [Convert]::ToBase64String($signature) } | ConvertTo-Json -Compress
    if ($json.Length -gt 512KB) { throw 'Signed update feed exceeds 512 KiB.' }
    if ($existing) {
        if ([IO.File]::ReadAllText($path) -cne $json) { throw 'Unexpected signed feed format.' }
    } else {
        $temp = "$path.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            [IO.File]::WriteAllText($temp, $json)
            [IO.File]::Move($temp, $path)
        } finally { [IO.File]::Delete($temp) }
    }
    if ($OutputDirectory) {
        [IO.File]::Copy($path, (Join-Path $OutputDirectory $feedName))
        [IO.File]::Copy($manifestFile, (Join-Path $OutputDirectory 'YoloHelper-update.json'))
        $html = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update-site/index.html'))
        # Only ship the local illustrations referenced by the page. Hash the media set
        # so a photo-only change updates the page and breaks stale browser caches.
        $mediaSource = Join-Path $PSScriptRoot 'update-site/media'
        $mediaTarget = [IO.Directory]::CreateDirectory((Join-Path $OutputDirectory 'media')).FullName
        $files = @(Get-ChildItem -LiteralPath $mediaSource -File -Filter '*.webp' | Sort-Object Name)
        $mediaHashes = foreach ($item in $files) {
            if ($item.Name -cnotmatch '^(eagle|car|surf)(-thumb)?\.webp$|^(deploy|label|train|predict)-(zh|en)\.webp$' -or
                $item.Length -le 0 -or $item.Length -gt 512KB -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Invalid update site image: $($item.Name)"
            }
            [IO.File]::Copy($item.FullName, (Join-Path $mediaTarget $item.Name))
            "$($item.Name):$((Get-FileHash -LiteralPath $item.FullName).Hash)"
        }
        if ($files.Count -ne 14) { throw 'The download center requires three scenes, their thumbnails and eight screenshots.' }
        foreach ($name in 'manrope-latin.woff2', 'manrope-OFL.txt') {
            $item = Get-Item -LiteralPath (Join-Path $mediaSource $name)
            if ($item.Length -le 0 -or $item.Length -gt 128KB -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Unexpected font asset: $name"
            }
            [IO.File]::Copy($item.FullName, (Join-Path $mediaTarget $item.Name))
            $mediaHashes += "$($item.Name):$((Get-FileHash -LiteralPath $item.FullName).Hash)"
        }
        $mediaVersion = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes(($mediaHashes -join '|')))).Substring(0,12)
        $html = $html.Replace('__MEDIA_VERSION__', $mediaVersion)
        [IO.File]::WriteAllText((Join-Path $OutputDirectory 'index.html'), $html.Replace('__PUBLIC_KEY__', $publicKeyText))
        [IO.File]::Copy((Join-Path $PSScriptRoot 'update-site/edgeone.json'), (Join-Path $OutputDirectory 'edgeone.json'))
    }
    @{ size = (Get-Item -LiteralPath $path).Length; sha256 = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() }
}
