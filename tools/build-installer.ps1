<#
  Builds the shareable installer: dist\AcrLauncher-Setup-<version>.exe
    1. publishes the launcher self-contained for win-x64 (no .NET needed on the other PC), trimmed (TrimMode=partial:
       only the framework is trimmed; the launcher's own and NuGet assemblies stay whole for their reflection)
    2. adds THIRD_PARTY_NOTICES.txt (licences read from each NuGet package's own .nuspec) and licenses\ (the licence
       files the packages carry)
    3. packs it into one solid tar + Brotli payload (tools\pack) and builds src\AcrLauncher.Setup around it
       (one exe, per-user install)
  The version comes from Directory.Build.props.
  Usage:  powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
#>
param([string]$Work = (Join-Path $env:TEMP "AcrLauncher-installer-build"))
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$appName = "ACR Launcher"; $appProj = "src\AcrLauncher.App\AcrLauncher.App.csproj"; $setupName = "AcrLauncher-Setup"
[xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
$groups = $props.Project.PropertyGroup | Where-Object { $_.Version }
$version = ($groups | Select-Object -First 1).Version
if (-not $version) { throw "No <Version> for $appName" }
Write-Host "$appName $version"

if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
$app = Join-Path $Work "app"
New-Item -ItemType Directory -Force $app | Out-Null

# 1. the launcher, self-contained
dotnet publish (Join-Path $root $appProj) -c Release -r win-x64 --self-contained true `
  -p:PublishTrimmed=true -p:TrimMode=partial -p:PublishReadyToRun=true `
  -p:DebugType=none -o $app --nologo -v quiet
# (System.Text.Json runs on generated code: Core/JsonContexts.cs, Content/ContentJson.cs; no reflection serializer needed)
# (ReadyToRun: the window opens in about half the time, for ~10 MB more installer; AcrLauncher.App.csproj leaves
#  the libraries the start doesn't need as IL, or it would be ~19 MB more)
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (launcher) failed" }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force
# Whisper.net's packages copy the speech library of every system; on 64-bit Windows it is loaded from runtimes\win-x64
# (whisper.dll and its three ggml DLLs), and the Metal shader is for macOS
$runtimes = Join-Path $app "runtimes"
if (Test-Path $runtimes) {
  Get-ChildItem $runtimes -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force
  foreach ($f in "whisper.dll", "ggml-whisper.dll", "ggml-base-whisper.dll", "ggml-cpu-whisper.dll") {
    if (-not (Test-Path (Join-Path $runtimes "win-x64\$f"))) { throw "runtimes\win-x64\$f is missing: spoken pacenotes would not work" } }
}
$metal = Join-Path $app "ggml-metal.metal"
if (Test-Path $metal) { Remove-Item $metal -Force }
# Oodle is not ours to share: the launcher hands retoc the player's own copy (TableMerge.PrepareRetoc)
$oodle = @(Get-ChildItem $app -Recurse -File | Where-Object { $_.Name -like "oo2core*" -or $_.Name -like "oodle-data*" })
# (Oodle.NET.dll and OodleSharp.dll are managed wrappers with no Oodle code in them: they ship)
if ($oodle.Count -gt 0) { throw ("Oodle runtime in the published launcher, not shareable: " + ($oodle.FullName -join ", ")) }
# acr-mappings is embedded in AcrLauncher.Content.dll; without it new game builds can't get mappings
$contentDll = [IO.File]::ReadAllBytes((Join-Path $app "AcrLauncher.Content.dll"))
if ([Text.Encoding]::ASCII.GetString($contentDll).IndexOf("bundled/acr-mappings.exe") -lt 0) {
  throw "acr-mappings.exe is not bundled (build it in the acr repo, or pass -p:AcrMappingsExe=...)" }

# 2. third-party notices: every NuGet package in the launcher, with the licence its package declares
$pkgRoot = Join-Path $env:USERPROFILE ".nuget\packages"
$json = dotnet list (Join-Path $root $appProj) package --include-transitive --format json | Out-String | ConvertFrom-Json
$pkgs = @{}
foreach ($p in $json.projects) { foreach ($fw in $p.frameworks) {
  foreach ($d in @($fw.topLevelPackages) + @($fw.transitivePackages)) { if ($d) { $pkgs["$($d.id)|$($d.resolvedVersion)"] = $d } } } }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("$appName $version - third-party components")
$lines.Add("")
$lines.Add("Bundled tools")
$lines.Add("  retoc 0.1.5 (tools\retoc) - MIT, https://github.com/trumank/retoc (licence: tools\retoc\LICENSE)")
$lines.Add("  acr-mappings (written to tools\ on first start) - MIT or Apache-2.0 (licence files bundled with it)")
$lines.Add("  Fonts of the rally plates (presentation\fonts): Oswald, Lato - SIL OFL 1.1; Roboto - Apache-2.0; DejaVu Serif - Bitstream Vera licence (licence texts beside them)")
$lines.Add("  Brand logos (Simple Icons 13.21.0, https://simpleicons.org) - CC0-1.0; the logos are trademarks of their owners")
$lines.Add("  whisper.cpp and ggml (runtimes\win-x64, through Whisper.net) - MIT, https://github.com/ggml-org/whisper.cpp")
$lines.Add("  Inter font (in Avalonia.Fonts.Inter.dll) - SIL OFL 1.1, https://github.com/rsms/inter")
$lines.Add("  Rajdhani font (in AcrLauncher.dll) - SIL OFL 1.1, Copyright (c) 2014 Indian Type Foundry; licenses\Rajdhani")
$lines.Add("  .NET runtime - MIT, https://github.com/dotnet/runtime")
$lines.Add("")
$lines.Add("NuGet packages (licence as declared by each package; the licence files they carry are in licenses\)")
foreach ($k in ($pkgs.Keys | Sort-Object)) {
  $id, $ver = $k -split '\|'
  $pkgDir = Join-Path $pkgRoot "$($id.ToLower())\$ver"
  $nuspec = Get-ChildItem $pkgDir -Filter *.nuspec -ErrorAction SilentlyContinue | Select-Object -First 1
  # the licence and notice texts at the package's root: one folder per package
  $texts = @(Get-ChildItem $pkgDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(LICENSE|LICENCE|NOTICE|THIRD-?PARTY-?NOTICES)' })
  if ($texts.Count -gt 0) {
    $to = Join-Path $app "licenses\$id"
    New-Item -ItemType Directory -Force $to | Out-Null
    $texts | Copy-Item -Destination $to
  }
  $lic = "see package"
  if ($nuspec) {
    [xml]$n = Get-Content $nuspec.FullName
    $m = $n.package.metadata
    if ($m.license -and $m.license.type -eq "expression") { $lic = $m.license.'#text' }
    elseif ($m.license) { $lic = "file in package: " + $m.license.'#text' }
    elseif ($m.licenseUrl) { $lic = $m.licenseUrl }
    if ($m.projectUrl) { $lic += " - " + $m.projectUrl }
  }
  $lines.Add("  $id $ver - $lic")
}
[IO.File]::WriteAllLines((Join-Path $app "THIRD_PARTY_NOTICES.txt"), $lines)

# 3. solid payload (a few minutes: Brotli at its highest quality) + setup exe
$payload = Join-Path $Work "payload.tar.br"
dotnet run --project (Join-Path $root "tools\pack\AcrLauncher.Pack.csproj") -c Release -- $app $payload
if ($LASTEXITCODE -ne 0) { throw "packing the payload failed" }
$setupOut = Join-Path $Work "setup"
dotnet publish (Join-Path $root "src\AcrLauncher.Setup\AcrLauncher.Setup.csproj") -c Release "-p:Payload=$payload" "-p:Version=$version" -o $setupOut --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (setup) failed" }

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "$setupName-$version.exe"
Copy-Item (Join-Path $setupOut "$setupName.exe") $out -Force
$hash = (Get-FileHash $out -Algorithm SHA256).Hash
"$hash  $setupName-$version.exe" | Set-Content (Join-Path $dist "$setupName-$version.exe.sha256") -Encoding ascii
Write-Host ("{0}  ({1:N1} MB)  sha256 {2}" -f $out, ((Get-Item $out).Length / 1MB), $hash)
Remove-Item $Work -Recurse -Force
