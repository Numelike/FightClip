$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $root 'FFmpeg'
$temp = Join-Path $env:TEMP 'FightClip-FFmpeg-LGPL-9.1'
$archive = Join-Path $temp 'ffmpeg-lgpl-win64.zip'
$url = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-27-12-42/ffmpeg-n9.1-63-g97bfcd7fe3-win64-lgpl-9.1.zip'

New-Item -ItemType Directory -Force -Path $target, $temp | Out-Null
Write-Host 'Downloading FFmpeg 9.1 Windows x64 LGPL build...' -ForegroundColor Cyan
Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $archive

Write-Host 'Extracting archive...' -ForegroundColor Cyan
$extract = Join-Path $temp 'extract'
if (Test-Path $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
New-Item -ItemType Directory -Force -Path $extract | Out-Null
Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force

$exe = Get-ChildItem -Path $extract -Filter 'ffmpeg.exe' -Recurse -File | Select-Object -First 1
if ($null -eq $exe) { throw 'ffmpeg.exe was not found in the downloaded archive.' }
Copy-Item -LiteralPath $exe.FullName -Destination (Join-Path $target 'ffmpeg.exe') -Force

# Preserve upstream license and notice files, if supplied by the build.
$noticeFiles = Get-ChildItem -Path $extract -Recurse -File | Where-Object {
    $_.Name -match '^(LICENSE|COPYING|README|NOTICE)(\.|$)'
}
foreach ($file in $noticeFiles) {
    $destination = Join-Path $target $file.Name
    if (-not (Test-Path -LiteralPath $destination)) {
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
    }
}

$notice = @'
FightClip bundled FFmpeg notice

Binary: FFmpeg 9.1, Windows x86_64, LGPL static build
Build provider: FFmpeg-Builds / BtbN
Release tag: autobuild-2026-12-27-12-42
Asset: ffmpeg-n9.1-63-g97bfcd7fe3-win64-lgpl-9.1.zip

FFmpeg source: https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz
Build scripts: https://github.com/FFmpeg-Builds/FFmpeg-Builds
Binary release: https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-27-12-42
FFmpeg licensing: https://ffmpeg.org/legal.html

This is the LGPL static variant. Do not replace it with a GPL or nonfree build.
Retain this notice and all upstream license files in redistributed packages.
Review the exact build configuration and applicable license obligations before
public redistribution.
'@
Set-Content -LiteralPath (Join-Path $target 'FFmpeg-NOTICE.txt') -Value $notice -Encoding UTF8

$version = (& (Join-Path $target 'ffmpeg.exe') -version 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0 -or $version -notmatch 'ffmpeg version (n)?9\.1') {
    throw 'FFmpeg version validation failed.'
}
if ($version -match 'enable-gpl|enable-nonfree') {
    throw 'The downloaded FFmpeg build reports GPL or nonfree options; refusing to package it.'
}

Write-Host 'FFmpeg download and validation completed.' -ForegroundColor Green
Write-Host 'Keep all license and notice files in the FFmpeg folder.'
