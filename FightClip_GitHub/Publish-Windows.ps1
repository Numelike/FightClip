$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'FightClip.csproj'
$ffmpeg = Join-Path $root 'FFmpeg\ffmpeg.exe'
$publish = Join-Path $root 'publish\win-x64'
$zip = Join-Path $root 'FightClip_0.2.0_beta_win-x64.zip'

try {
    if (-not (Test-Path -LiteralPath $project)) {
        throw 'FightClip.csproj was not found.'
    }
    if (-not (Test-Path -LiteralPath $ffmpeg)) {
        throw 'FFmpeg is missing. Run Prepare-FFmpeg.cmd first.'
    }

    if (-not (Test-Path -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md'))) {
        throw 'THIRD-PARTY-NOTICES.md is missing. It must be included in the distribution package.'
    }

    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $dotnetCommand) {
        throw '.NET SDK was not found. Install the .NET 10 SDK, then run this script again.'
    }

    $ffmpegVersion = (& $ffmpeg -version 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0 -or
        $ffmpegVersion -notmatch 'ffmpeg version (n)?9\.1' -or
        $ffmpegVersion -match 'enable-gpl|enable-nonfree') {
        throw 'The FFmpeg build did not pass validation. Check the FFmpeg folder.'
    }

    if (Test-Path -LiteralPath $publish) {
        Remove-Item -LiteralPath $publish -Recurse -Force
    }
    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force
    }

    Write-Host 'Publishing FightClip for Windows x64...' -ForegroundColor Cyan
    & dotnet publish $project -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -o $publish
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $exe = Join-Path $publish 'FightClip.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw 'FightClip.exe was not created by dotnet publish.'
    }

    $destFfmpeg = Join-Path $publish 'FFmpeg'
    New-Item -ItemType Directory -Force -Path $destFfmpeg | Out-Null
    Copy-Item -Path (Join-Path $root 'FFmpeg\*') -Destination $destFfmpeg -Recurse -Force

    foreach ($name in @('README-USER.txt', 'THIRD-PARTY-NOTICES.md')) {
        $source = Join-Path $root $name
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination $publish -Force
        }
    }

    # Single-file publish should leave the application executable at the package root.
    # FFmpeg remains grouped in its own folder; user documentation stays beside the EXE.
    $rootFiles = @(Get-ChildItem -LiteralPath $publish -File | Select-Object -ExpandProperty Name)
    $unexpectedRootFiles = @($rootFiles | Where-Object { $_ -notin @('FightClip.exe', 'README-USER.txt', 'THIRD-PARTY-NOTICES.md') })
    if ($unexpectedRootFiles.Count -gt 0) {
        throw ('Unexpected loose files were generated beside FightClip.exe: ' + ($unexpectedRootFiles -join ', '))
    }

    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force
    }
    Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip -CompressionLevel Optimal

    if (-not (Test-Path -LiteralPath $zip)) {
        throw 'The distribution ZIP was not created.'
    }

    Write-Host ''
    Write-Host 'SUCCESS: Windows x64 distribution package created.' -ForegroundColor Green
    Write-Host $zip -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ''
    Write-Host 'PUBLISH FAILED:' -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
}
