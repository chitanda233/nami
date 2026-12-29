# Downloads the latest libmpv x86_64 dev build from shinchiro/mpv-winbuild-cmake
# and drops libmpv-2.dll + headers into third_party/libmpv.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "third_party\libmpv"
$sevenZip = @(
    "C:\Program Files\7-Zip\7z.exe",
    "${env:ProgramFiles(x86)}\7-Zip\7z.exe",
    (Get-Command 7z.exe -ErrorAction SilentlyContinue)?.Source
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
$tarExe = "$env:SystemRoot\System32\tar.exe"
if (-not $sevenZip -and -not (Test-Path $tarExe)) { throw "Neither 7-Zip nor tar.exe found (winget install 7zip.7zip)" }

$release = Invoke-RestMethod "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest"
$asset = $release.assets | Where-Object { $_.name -like "mpv-dev-x86_64-2*" } | Select-Object -First 1
if (-not $asset) { throw "no mpv-dev-x86_64 asset in release $($release.tag_name)" }

$tmp = Join-Path $env:TEMP "nami-libmpv"
New-Item -ItemType Directory -Force $tmp | Out-Null
$archive = Join-Path $tmp $asset.name
Write-Host "Downloading $($asset.name) ..."
Invoke-WebRequest $asset.browser_download_url -OutFile $archive
New-Item -ItemType Directory -Force "$tmp\x" | Out-Null
if ($sevenZip) {
    & $sevenZip x -y "-o$tmp\x" $archive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "7-Zip failed to extract $archive (exit $LASTEXITCODE)" }
} else {
    & $tarExe -xf $archive -C "$tmp\x"
    if ($LASTEXITCODE -ne 0) { throw "tar.exe failed to extract $archive (Windows 10 built-in tar lacks .7z support; install 7-Zip via 'winget install 7zip.7zip')" }
}

New-Item -ItemType Directory -Force (Join-Path $dest "include") | Out-Null
Copy-Item (Join-Path $tmp "x\libmpv-2.dll") $dest -Force
Copy-Item (Join-Path $tmp "x\include\mpv") (Join-Path $dest "include") -Recurse -Force
"$($asset.name)" | Set-Content (Join-Path $dest "VERSION.txt")
Write-Host "libmpv installed to $dest ($($asset.name))"
