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

# Use the same SDK for preview, QA and production. Never copy a development
# node_modules tree, local .env or CLI project metadata into the upload.
function Add-StatsDependency([string]$Site, [string]$EdgeOneCli) {
    $expected = (Get-Content -LiteralPath (Join-Path $Site 'package.json') -Raw | ConvertFrom-Json).dependencies.'@edgeone/pages-blob'
    $candidates = @(
        (Join-Path $PSScriptRoot 'update-site/node_modules/@edgeone/pages-blob')
        (Join-Path (Split-Path (Split-Path $EdgeOneCli)) '@edgeone/pages-blob')
        (Join-Path (Split-Path $EdgeOneCli) 'node_modules/edgeone/node_modules/@edgeone/pages-blob')
    )
    foreach ($candidate in $candidates) {
        $package = Join-Path $candidate 'package.json'
        if (![IO.File]::Exists($package)) { continue }
        $meta = Get-Content -LiteralPath $package -Raw | ConvertFrom-Json
        if ($meta.name -ne '@edgeone/pages-blob' -or $meta.version -ne $expected) { continue }
        $js = Join-Path $candidate 'dist/index.js'
        if ((Get-FileHash -LiteralPath $js).Hash -ne '12110137B24DDEE43EBC2701A376E1E6E7986E3EC66274FE63B1CB02579AD0D9') {
            throw 'Unexpected EdgeOne Blob SDK digest.'
        }
        $target = Join-Path $Site 'node_modules/@edgeone/pages-blob'
        [void][IO.Directory]::CreateDirectory((Join-Path $target 'dist'))
        [IO.File]::Copy($js, (Join-Path $target 'dist/index.js'))
        [IO.File]::Copy($package, (Join-Path $target 'package.json'))
        return
    }
    throw "Install @edgeone/pages-blob@$expected in scripts/update-site before publishing."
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

function New-SignedUpdateFeed([string]$Directory, [string]$Tag, $Expected, [string]$OutputDirectory, [string]$SignSupplement) {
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

    # A published GitHub feed stays immutable. An optional separately signed site feed
    # may only extend its delta map, never change the release or the full downloads.
    $path = Join-Path $Directory $feedName
    $original = $null
    $extra = if ($SignSupplement) { $SignSupplement } else { Join-Path $Directory 'site-deltas' }
    if ($SignSupplement -or ($OutputDirectory -and [IO.Directory]::Exists($extra))) {
        if (![IO.File]::Exists($path)) { throw 'Missing original signed feed.' }
        $original = New-SignedUpdateFeed $Directory $Tag $Expected
        if ($original.sha256 -cne $Expected[$feedName].sha256) { throw 'Original feed changed.' }
        $supplement = Get-Content -LiteralPath (Join-Path $extra 'bases.json') -Raw | ConvertFrom-Json -AsHashtable
        foreach ($baseTag in $supplement.Keys) {
            if ($baseTag -cnotmatch "^v$deltaVersionPattern$" -or [version]$baseTag.Substring(1) -lt $firstSiteVersion -or $payload.delta.Contains($baseTag)) { throw 'Invalid supplemental base.' }
            $name = Get-DeltaPackageName $Tag $baseTag
            $payload.delta[$baseTag] = Get-UpdateFileInfo (Join-Path $extra $name) $target
        }
        Get-UpdateDeltaAssets $payload $Tag -Site | Out-Null
        $path = Join-Path $extra $feedName
        if (!$SignSupplement -and ![IO.File]::Exists($path)) { throw 'Missing signed site feed.' }
    }

    $data = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Depth 8 -Compress))
    $encoded = [Convert]::ToBase64String($data)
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
        # Allowlist every file that can enter the site. Include the function and host config
        # in the revision, so changing just the dashboard also triggers a deployment.
        $source = Join-Path $PSScriptRoot 'update-site'
        $siteFiles = 'edgeone.json','package.json','usage.js','admin/index.html','admin/admin.css','admin/admin.js','cloud-functions/api/stats.js'
        $hashes = @($Tag, $mediaVersion, $full.sha256, $payload.setup.sha256)
        foreach ($name in $siteFiles) {
            $item = Get-Item -LiteralPath (Join-Path $source $name)
            if ($item.Length -le 0 -or $item.Length -gt 128KB -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Unexpected site resource: $name"
            }
            $hashes += "$name/$((Get-FileHash -LiteralPath $item.FullName).Hash)"
        }
        $revision = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes(($hashes -join '|')))).Substring(0,16)
        foreach ($name in $siteFiles + 'index.html') {
            $targetFile = Join-Path $OutputDirectory $name
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $targetFile))
            $content = if ($name -eq 'index.html') { $html } else { [IO.File]::ReadAllText((Join-Path $source $name)) }
            $content = $content.Replace('__MEDIA_VERSION__',$mediaVersion).Replace('__STATS_REVISION__',$revision).
                Replace('__PUBLIC_KEY__',$publicKeyText).Replace('__RELEASE_TAG__',$Tag).
                Replace('__SETUP_SIZE__',[string]$payload.setup.size).Replace('__ZIP_SIZE__',[string]$full.size)
            [IO.File]::WriteAllText($targetFile, $content)
        }
    }
    if ($original) { return $original } # GitHub verification always compares the original.
    @{ size = (Get-Item -LiteralPath $path).Length; sha256 = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() }
}
