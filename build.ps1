<#
.SYNOPSIS
  Builds CaptureX Lite end-to-end: dotnet publish -> copy ffmpeg -> compile installer.

.DESCRIPTION
  Run this from a normal PowerShell prompt on Windows, or double-click Build_CaptureX.bat.
  The only thing you must install yourself is the .NET SDK, version 8 or later.
    - ffmpeg is downloaded into installer\ffmpeg\ the first time.
    - Inno Setup is found wherever it is installed (any drive). If it is missing, a private
      copy is downloaded into tools\inno-setup\, which does not change your PC.
  Both downloads are fixed versions checked against a known SHA-256.

.PARAMETER FfmpegDir
  Path to a folder containing your own ffmpeg.exe (and ideally its LICENSE file), to use
  instead of the downloaded one. It needs libx264, libx265, libsvtav1 and av1_nvenc.

.PARAMETER SkipInstaller
  Publish the app only; don't attempt to compile the Inno Setup installer.

.EXAMPLE
  .\build.ps1 -FfmpegDir "C:\Tools\ffmpeg-full\bin"
#>

[CmdletBinding()]
param(
    [string]$FfmpegDir,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $root "src\CaptureX\CaptureX.csproj"
$publishDir = Join-Path $root "src\CaptureX\bin\Release\net8.0-windows10.0.26100.0\win-x64\publish"
$installerFfmpegDir = Join-Path $root "installer\ffmpeg"
$distDir = Join-Path $root "dist"
$setupBaseName = "CaptureX_Lite_Setup"

# The "full" build is needed: the smaller "essentials" build has no libsvtav1, which
# FfmpegEncoder.cs uses for AV1 on PCs without an NVIDIA AV1 encoder.
# When changing versions, update the SHA-256 too.
$ffmpegName = "ffmpeg-9.1-full_build"
$ffmpegUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/$ffmpegName.zip"
$ffmpegSha256 = "f9a83be8f97b8989a223a15e4af234accd0842bacf7c126af5a3aae759785e48"

$innoUrl = "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe"
$innoSha256 = "8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0"
$innoLocalDir = Join-Path $root "tools\inno-setup"

function Assert-DotNetSdk {
    # "dotnet" can exist with only the runtime installed, so ask it which SDKs it has.
    $sdks = @()
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        $sdks = @(dotnet --list-sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 8 })
    }
    if ($sdks.Count -eq 0) {
        throw "The .NET 8 SDK is not installed. Get the x64 SDK (not just the Runtime) from https://dotnet.microsoft.com/download/dotnet/8.0, install it, then run this again."
    }
}

function Assert-LastExitCode($step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step failed (exit code $LASTEXITCODE) - see the messages above."
    }
}

function Get-VerifiedDownload($url, $sha256, $outFile) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    # Drawing the progress bar makes Windows PowerShell 5.1 downloads many times slower.
    $ProgressPreference = "SilentlyContinue"
    try {
        Invoke-WebRequest -Uri $url -OutFile $outFile -UseBasicParsing
    }
    catch {
        throw "Could not download $url - check your internet connection and run this again. ($($_.Exception.Message))"
    }
    $actual = (Get-FileHash $outFile -Algorithm SHA256).Hash
    if ($actual -ne $sha256) {
        throw "The file downloaded from $url is not the expected one (SHA-256 $actual). Run this again."
    }
}

function New-TempDir {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ("CaptureX-build-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $dir | Out-Null
    return $dir
}

function Install-Ffmpeg($destDir) {
    $temp = New-TempDir
    try {
        $zip = Join-Path $temp "ffmpeg.zip"
        Get-VerifiedDownload $ffmpegUrl $ffmpegSha256 $zip
        Expand-Archive -Path $zip -DestinationPath $temp
        $source = Join-Path $temp $ffmpegName
        Copy-Item (Join-Path $source "LICENSE") $destDir -Force
        Copy-Item (Join-Path $source "README.txt") $destDir -Force
        Set-Content (Join-Path $destDir "VERSION.txt") -Encoding ASCII -Value $ffmpegName, $ffmpegUrl
        # Last, because its presence is what marks ffmpeg as staged.
        Copy-Item (Join-Path $source "bin\ffmpeg.exe") $destDir -Force
    }
    finally {
        Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Returns the path of an installed ISCC.exe (Inno Setup 6 or later, newest first), or nothing.
# ISCC.exe itself reports version 0.0.0.0, so the version comes from Windows' uninstall
# entry or from the folder name.
function Find-InnoSetup {
    $dirs = @()

    # Windows records where Inno Setup was installed, whichever drive or folder was chosen.
    # The three keys are 64-bit, 32-bit and "just for me" installs.
    $dirs += @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall") |
        ForEach-Object { Get-ItemProperty "$_\Inno Setup *_is1" -ErrorAction SilentlyContinue } |
        Where-Object { $_.InstallLocation -and $_.DisplayVersion -match '^\d+\.\d+' } |
        ForEach-Object { [pscustomobject]@{ Dir = $_.InstallLocation; Version = [version]([regex]::Match($_.DisplayVersion, '^\d+\.\d+').Value) } } |
        Where-Object { $_.Version.Major -ge 6 } |
        Sort-Object Version -Descending |
        ForEach-Object { $_.Dir }

    # Copies with no uninstall entry (portable, or moved by hand), in the usual places.
    $parents = @("$env:LOCALAPPDATA\Programs")
    foreach ($drive in [IO.DriveInfo]::GetDrives() | Where-Object { $_.IsReady -and $_.DriveType -eq "Fixed" }) {
        $parents += $drive.Name, ($drive.Name + "Program Files"), ($drive.Name + "Program Files (x86)")
    }
    $dirs += $parents |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter "Inno Setup*" -Directory -ErrorAction SilentlyContinue } |
        Where-Object { $_.Name -match '^Inno Setup (\d+)' -and [int]$Matches[1] -ge 6 } |
        Sort-Object { [int][regex]::Match($_.Name, '\d+').Value } -Descending |
        ForEach-Object { $_.FullName }

    # The private copy that Install-InnoSetup downloads.
    $dirs += $innoLocalDir

    foreach ($dir in $dirs) {
        # Not Join-Path or Test-Path: they fail if the entry is for a drive that is unplugged.
        $iscc = [IO.Path]::Combine($dir, "ISCC.exe")
        if ([IO.File]::Exists($iscc)) { return $iscc }
    }

    # Last, because PATH can hold a Chocolatey shortcut to a copy that was uninstalled.
    Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
}

function Install-InnoSetup {
    $temp = New-TempDir
    try {
        $setup = Join-Path $temp "innosetup.exe"
        Get-VerifiedDownload $innoUrl $innoSha256 $setup
        # Portable mode: only unpacks files into our folder. No admin rights, no Start menu
        # entries, no uninstall entry.
        $process = Start-Process $setup -Wait -PassThru -ArgumentList @(
            "/PORTABLE=1", "/CURRENTUSER", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$innoLocalDir`"")
        if ($process.ExitCode -ne 0) {
            throw "Inno Setup could not be unpacked (exit code $($process.ExitCode)). Install it from https://jrsoftware.org/isdl.php, then run this again."
        }
    }
    finally {
        Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "==> Checking prerequisites" -ForegroundColor Cyan
Assert-DotNetSdk

Write-Host "==> Cleaning previous build artifacts before building CaptureX Lite" -ForegroundColor Cyan
dotnet clean $proj -c Release
Assert-LastExitCode "Cleaning"
# "dotnet clean" leaves the publish folder, and the installer packs everything in it.
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

Write-Host "==> Building CaptureX Lite (Release)" -ForegroundColor Cyan
dotnet restore $proj
Assert-LastExitCode "Restoring packages"
dotnet build $proj -c Release
Assert-LastExitCode "Building"

Write-Host "==> Publishing win-x64 build" -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true
Assert-LastExitCode "Publishing"

if (-not (Test-Path $publishDir)) {
    throw "Publish output not found at $publishDir - check the build output above for errors."
}

Write-Host "==> Staging ffmpeg" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $installerFfmpegDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishDir "ffmpeg") | Out-Null

if ($FfmpegDir) {
    if (-not (Test-Path (Join-Path $FfmpegDir "ffmpeg.exe"))) {
        throw "ffmpeg.exe not found in $FfmpegDir"
    }
    Copy-Item (Join-Path $FfmpegDir "*") $installerFfmpegDir -Recurse -Force
    Copy-Item (Join-Path $FfmpegDir "*") (Join-Path $publishDir "ffmpeg") -Recurse -Force
    Write-Host "    Copied ffmpeg from $FfmpegDir" -ForegroundColor DarkGray
}
else {
    # Earlier versions of this script downloaded the essentials build, which lacks libsvtav1.
    $versionFile = Join-Path $installerFfmpegDir "VERSION.txt"
    if ((Test-Path $versionFile) -and (Get-Content $versionFile -Raw) -match "essentials_build") {
        Write-Host "    Replacing the older ffmpeg download, which can't record AV1 on every PC" -ForegroundColor DarkGray
        Remove-Item (Join-Path $installerFfmpegDir "*") -Recurse -Force
    }
    if (Test-Path (Join-Path $installerFfmpegDir "ffmpeg.exe")) {
        Write-Host "    Using existing installer\ffmpeg\ffmpeg.exe" -ForegroundColor DarkGray
    }
    else {
        Write-Host "    No ffmpeg found - downloading it (one time, about 265 MB, can take a few minutes)" -ForegroundColor DarkGray
        Install-Ffmpeg $installerFfmpegDir
        Write-Host "    Downloaded and staged $ffmpegName" -ForegroundColor DarkGray
    }
    Copy-Item (Join-Path $installerFfmpegDir "*") (Join-Path $publishDir "ffmpeg") -Recurse -Force
}

$encoders = & (Join-Path $publishDir "ffmpeg\ffmpeg.exe") -hide_banner -encoders
if (-not ($encoders -match "libsvtav1")) {
    Write-Warning "This ffmpeg.exe has no libsvtav1, so AV1 recording will fail on PCs without an NVIDIA AV1 encoder. Delete installer\ffmpeg\ and run this again to download one that has it."
}

if ($SkipInstaller) {
    Write-Host "==> Done (installer skipped). Published app is at:" -ForegroundColor Green
    Write-Host "    $publishDir"
    return
}

Write-Host "==> Locating Inno Setup (ISCC.exe)" -ForegroundColor Cyan
$isccPath = Find-InnoSetup
if (-not $isccPath) {
    Write-Host "    Not installed - downloading a private copy into tools\inno-setup (one time, about 14 MB)" -ForegroundColor DarkGray
    Install-InnoSetup
    $isccPath = Find-InnoSetup
    if (-not $isccPath) {
        throw "Inno Setup was downloaded, but ISCC.exe is not in $innoLocalDir. Install Inno Setup from https://jrsoftware.org/isdl.php, then run this again."
    }
}
Write-Host "    Using $isccPath" -ForegroundColor DarkGray

New-Item -ItemType Directory -Force -Path $distDir | Out-Null

Write-Host "==> Compiling installer" -ForegroundColor Cyan
& "$isccPath" (Join-Path $root "installer\CaptureX.iss")
Assert-LastExitCode "Compiling the installer"

$setupExe = Join-Path $distDir "$setupBaseName.exe"
if (Test-Path $setupExe) {
    Write-Host "==> Installer built successfully:" -ForegroundColor Green
    Write-Host "    $setupExe"
}
else {
    throw "ISCC ran but the expected output file was not found at $setupExe - check the ISCC log above."
}
