#!/usr/bin/env pwsh
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$Version = if ($env:EASYTIER_FFI_VERSION) { $env:EASYTIER_FFI_VERSION } else { '2.7.1' }
$BaseUrl = if ($env:EASYTIER_FFI_BASE_URL) { $env:EASYTIER_FFI_BASE_URL } else { 'https://github.com/710850609/easytier-ffi/releases/download' }
$BaseUrl = $BaseUrl.TrimEnd('/')

if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
    $Platform = 'windows'
    $LibName = 'easytier_ffi.dll'
} elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::OSX)) {
    $Platform = 'macos'
    $LibName = 'libeasytier_ffi.dylib'
} elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux)) {
    $Platform = 'linux'
    $LibName = 'libeasytier_ffi.so'
} else {
    throw "error: unsupported operating system: $([System.Runtime.InteropServices.RuntimeInformation]::OSDescription)"
}

$Arch = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
    ([System.Runtime.InteropServices.Architecture]::X64) { 'x86_64' }
    ([System.Runtime.InteropServices.Architecture]::Arm64) { 'aarch64' }
    default { throw "error: unsupported architecture: $([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" }
}

$RepoRoot = Split-Path -Parent $PSScriptRoot
$NativeDir = Join-Path $RepoRoot 'native'
$Url = "$BaseUrl/v$Version/easytier-ffi-$Platform-$Arch-v$Version.tar.gz"

$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("easytier-ffi-" + [System.Guid]::NewGuid().ToString('N'))
$Archive = Join-Path $TempDir 'easytier-ffi.tar.gz'
$ExtractDir = Join-Path $TempDir 'extract'

try {
    New-Item -ItemType Directory -Path $ExtractDir -Force | Out-Null

    Write-Host "Downloading $Url"
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $Url -OutFile $Archive -UseBasicParsing

    $tar = if (Get-Command tar.exe -ErrorAction SilentlyContinue) { 'tar.exe' } else { 'tar' }
    & $tar -xzf $Archive -C $ExtractDir
    if ($LASTEXITCODE -ne 0) {
        throw "error: failed to extract $Archive"
    }

    $lib = Get-ChildItem -Path $ExtractDir -Recurse -File -Filter $LibName | Select-Object -First 1
    if (-not $lib) {
        throw "error: $LibName not found in archive from $Url"
    }

    $sidecar = "$($lib.FullName).sha256"
    if (-not (Test-Path -LiteralPath $sidecar -PathType Leaf)) {
        throw "error: checksum sidecar not found: $sidecar"
    }

    $sidecarText = (Get-Content -LiteralPath $sidecar -Raw).Trim()
    $expected = ($sidecarText -split '\s+')[0]
    if ($expected -notmatch '^[0-9a-fA-F]{64}$') {
        throw "error: invalid SHA-256 in $sidecar"
    }

    $actual = (Get-FileHash -LiteralPath $lib.FullName -Algorithm SHA256).Hash
    if ($expected.ToLowerInvariant() -ne $actual.ToLowerInvariant()) {
        throw "error: SHA-256 mismatch for $LibName`n  expected: $($expected.ToLowerInvariant())`n  actual:   $($actual.ToLowerInvariant())"
    }

    New-Item -ItemType Directory -Path $NativeDir -Force | Out-Null
    $destination = Join-Path $NativeDir $LibName
    Copy-Item -LiteralPath $lib.FullName -Destination $destination -Force
    Write-Host "Installed $LibName (v$Version, $Platform/$Arch) to $destination"
} finally {
    if (Test-Path -LiteralPath $TempDir) {
        Remove-Item -LiteralPath $TempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
