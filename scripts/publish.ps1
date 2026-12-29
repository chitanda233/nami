# Release build: self-contained, Native AOT. Needs the .NET 10 SDK and
# Visual Studio Build Tools with the "Desktop development with C++" workload
# (winget install Microsoft.VisualStudio.BuildTools --override "--quiet --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended").
# Local builds carry version 0.0.0 ("dev"); CI passes the tag version.
param(
    [string]$Version = "0.0.0",
    [switch]$RequireAot
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$vcvars = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\VC\Auxiliary\Build\vcvars64.bat", "${env:ProgramFiles}\Microsoft Visual Studio\*\*\VC\Auxiliary\Build\vcvars64.bat" -ErrorAction SilentlyContinue | Select-Object -First 1
$hasVcvarsAll = [bool]($vcvars -and (Test-Path (Join-Path $vcvars.DirectoryName "vcvarsall.bat")))
$hasWinSdkLib = [bool](Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\Lib\10.*\um\x64\kernel32.lib" -ErrorAction SilentlyContinue | Select-Object -First 1)
$proj = Join-Path $root "src\Nami"
$sha = (git -C $root rev-parse --short HEAD 2>$null)
$info = if ($Version -eq "0.0.0") { "dev+$sha" } else { "$Version+$sha" }
$numericVer = ($Version -split '-')[0]
$verParts = ($numericVer -split '\.').Count
$fileVer = if ($verParts -lt 4) { "$numericVer.0" } else { $numericVer }

if ($hasVcvarsAll -and $hasWinSdkLib) {
    $env:_NAMI_VCVARS = $vcvars.FullName
    $env:_NAMI_PROJ = $proj
    $env:_NAMI_VER = $Version
    $env:_NAMI_FVER = $fileVer
    $env:_NAMI_INFO = $info
    try {
        cmd.exe /c 'call "%_NAMI_VCVARS%" >nul 2>&1 && dotnet publish "%_NAMI_PROJ%" -c Release -p:Platform=x64 -p:PublishProfile=win-x64.pubxml -p:IlcUseEnvironmentalTools=true -p:Version=%_NAMI_VER% -p:FileVersion=%_NAMI_FVER% -p:InformationalVersion=%_NAMI_INFO%'
    } finally {
        Remove-Item Env:_NAMI_VCVARS, Env:_NAMI_PROJ, Env:_NAMI_VER, Env:_NAMI_FVER, Env:_NAMI_INFO -ErrorAction SilentlyContinue
    }
} elseif ($RequireAot -or $env:CI -eq "true") {
    throw "Native AOT toolchain missing (vcvarsall.bat=$hasVcvarsAll, Windows SDK x64 kernel32.lib=$hasWinSdkLib). Install Visual Studio Build Tools with 'Desktop development with C++'."
} else {
    Write-Host "C++ Windows SDK not installed; falling back to self-contained ReadyToRun Release publish (PublishAot=false)..."
    dotnet publish "$proj" -c Release -p:Platform=x64 -p:PublishProfile=win-x64.pubxml -p:PublishAot=false -p:PublishReadyToRun=true "-p:Version=$Version" "-p:FileVersion=$fileVer" "-p:InformationalVersion=$info"
}
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Write-Host "Output: $proj\bin\Release\net10.0-windows10.0.26100.0\win-x64\publish"
