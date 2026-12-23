<#
.SYNOPSIS
  Builds the Microsoft Store package (TorrentLite.msix) from this repository.

.DESCRIPTION
  Steps:
    1. compiles src\*.cs into TorrentLite.exe with the .NET Framework 4.x csc.exe
    2. assembles the MSIX layout (exe, config, tile images, en-us/tr-tr strings)
    3. generates resources.pri with makepri (needs the Windows SDK)
    4. fills store\AppxManifest.template.xml with the identity from store\identity.json
    5. packs the layout into dist\TorrentLite.msix with makeappx

.PARAMETER AllowPlaceholder
  Build even when store\identity.json still contains the REPLACE_... placeholders.
  The package will then not install, but the build is useful for CI.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File store\build-msix.ps1

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File store\build-msix.ps1 -AllowPlaceholder -OutDir dist
#>
[CmdletBinding()]
param(
    [switch]$AllowPlaceholder,
    [string]$OutDir = "dist",
    [string]$SdkBin = ""
)

$ErrorActionPreference = "Stop"

$Repo = Split-Path -Parent $PSScriptRoot
if (-not $Repo) { $Repo = (Get-Location).Path }
Set-Location $Repo

function Find-SdkTool([string]$name) {
    if ($SdkBin) {
        $p = Join-Path $SdkBin $name
        if (Test-Path $p) { return $p }
    }
    $roots = @(
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
        "$env:ProgramFiles\Windows Kits\10\bin"
    )
    foreach ($r in $roots) {
        if (-not (Test-Path $r)) { continue }
        $f = Get-ChildItem $r -Directory | Sort-Object Name -Descending |
             ForEach-Object { Join-Path $_.FullName "x64\$name" } |
             Where-Object { Test-Path $_ } | Select-Object -First 1
        if ($f) { return $f }
    }
    throw "$name not found. Install the Windows 10/11 SDK (Windows SDK for Desktop C++ apps) or pass -SdkBin."
}

$makeappx = Find-SdkTool "makeappx.exe"
$makepri  = Find-SdkTool "makepri.exe"
Write-Host "makeappx: $makeappx"
Write-Host "makepri : $makepri"

# ----------------------------------------------------------------- identity
$identPath = Join-Path $PSScriptRoot "identity.json"
if (-not (Test-Path $identPath)) { throw "store\identity.json is missing." }
$ident = Get-Content $identPath -Raw -Encoding UTF8 | ConvertFrom-Json

$placeholder = $ident.IdentityName -eq "0Placeholder.TorrentLite" -or $ident.Publisher -eq "CN=00000000-0000-0000-0000-000000000000"
if ($placeholder -and -not $AllowPlaceholder) {
    throw ("store\identity.json still has placeholder values ('{0}', '{1}')." -f $ident.IdentityName, $ident.Publisher) +
          " Fill in the values from Partner Center (Product identity), then run again. Use -AllowPlaceholder for a CI/test build."
}

# ----------------------------------------------------------------- compile
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "csc.exe (.NET Framework 4.x) not found." }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$dist = (Resolve-Path $OutDir).Path
$layout = Join-Path $dist "msix-layout"
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $layout "Assets") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $layout "Strings\en-us") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $layout "Strings\tr-tr") | Out-Null

$exeOut = Join-Path $layout "TorrentLite.exe"
$refs = @("/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Numerics.dll")
$src  = (Get-ChildItem "src\*.cs" | ForEach-Object { $_.FullName })

Write-Host "Compiling TorrentLite.exe ..."
& $csc /nologo /target:winexe /optimize+ /debug- /warn:1 /platform:anycpu `
    /main:TorrentLite.Program /out:$exeOut /win32icon:app.ico /win32manifest:app.manifest @refs @src
if ($LASTEXITCODE -ne 0) { throw "csc.exe failed with exit code $LASTEXITCODE" }

Copy-Item "TorrentLite.exe.config" (Join-Path $layout "TorrentLite.exe.config")
Copy-Item "store\assets\*.png" (Join-Path $layout "Assets")
Copy-Item "store\strings\en-us\Resources.resw" (Join-Path $layout "Strings\en-us\Resources.resw")
Copy-Item "store\strings\tr-tr\Resources.resw" (Join-Path $layout "Strings\tr-tr\Resources.resw")

# ----------------------------------------------------------------- manifest
$manifest = Get-Content (Join-Path $PSScriptRoot "AppxManifest.template.xml") -Raw -Encoding UTF8
$manifest = $manifest.Replace("{{IDENTITY_NAME}}", [string]$ident.IdentityName)
$manifest = $manifest.Replace("{{PUBLISHER}}", [string]$ident.Publisher)
$manifest = $manifest.Replace("{{PUBLISHER_DISPLAY_NAME}}", [string]$ident.PublisherDisplayName)
$manifest = $manifest.Replace("{{VERSION}}", [string]$ident.Version)
$manifest = $manifest -replace "ms-resource:(?!//)", "ms-resource://TorrentLite/Resources/"
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest, $utf8)

# ----------------------------------------------------------------- resources.pri
Write-Host "Generating resources.pri ..."
$prifile = Join-Path $layout "resources.pri"
& $makepri new /pr $layout /cf (Join-Path $PSScriptRoot "priconfig.xml") /of $prifile /in TorrentLite /o | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $prifile)) { throw "makepri failed." }
# language resource packs would break the single-package layout; make sure none were split out
Get-ChildItem $layout -Filter "*.language-*.pri" | ForEach-Object { Remove-Item $_.FullName -Force }

# ----------------------------------------------------------------- package
$msix = Join-Path $dist "TorrentLite.msix"
if (Test-Path $msix) { Remove-Item $msix -Force }
Write-Host "Packing the MSIX ..."
& $makeappx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed with exit code $LASTEXITCODE" }

$size = [math]::Round((Get-Item $msix).Length / 1KB, 1)
Write-Host ""
Write-Host "Done: $msix ($size KB)"
if ($placeholder) {
    Write-Warning "Identity placeholders were used - this package is for CI only, upload nothing from it."
}
