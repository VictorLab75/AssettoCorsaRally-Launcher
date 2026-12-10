<#
  Builds the shareable installer: dist\AcrLauncher-Setup-<version>.exe
  (-Product TableMerger: ACR Table Merger's, dist\AcrTableMerger-Setup-<version>.exe, version from its csproj;
   -Product Prototype: ACR Launcher Prototype's, dist\AcrLauncher-Prototype-Setup-<version>.exe: the launcher built with
   -p:Flavor=Prototype (Car Tuner page, bundled UE4SS probes), installed beside the launcher)
    1. publishes the launcher self-contained for win-x64 (no .NET needed on the other PC), trimmed (TrimMode=partial:
       only the framework is trimmed; the launcher's own and NuGet assemblies stay whole for their reflection)
    2. adds THIRD_PARTY_NOTICES.txt (licences read from each NuGet package's own .nuspec)
    3. packs it into one solid tar + Brotli payload (tools\pack) and builds src\AcrLauncher.Setup around it
       (one exe, per-user install)
  The version comes from Directory.Build.props.
  Usage:  powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
#>
param([ValidateSet("Launcher", "TableMerger", "Prototype")][string]$Product = "Launcher", [string]$Work = (Join-Path $env:TEMP "AcrLauncher-installer-build-$Product"))
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if ($Product -eq "TableMerger") {
  $appName = "ACR Table Merger"; $appProj = "src\AcrTableMerger.App\AcrTableMerger.App.csproj"; $setupName = "AcrTableMerger-Setup"
  [xml]$props = Get-Content (Join-Path $root $appProj)
} elseif ($Product -eq "Prototype") {
  $appName = "ACR Launcher Prototype"; $appProj = "src\AcrLauncher.App\AcrLauncher.App.csproj"; $setupName = "AcrLauncher-Prototype-Setup"
  [xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
} else {
  $appName = "ACR Launcher"; $appProj = "src\AcrLauncher.App\AcrLauncher.App.csproj"; $setupName = "AcrLauncher-Setup"
  [xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
}
$groups = $props.Project.PropertyGroup | Where-Object { $_.Version }
# the prototype has its own <Version> in the Flavor=Prototype group
if ($Product -eq "Prototype") { $own = $groups | Where-Object { $_.Condition -match "Prototype" }; if ($own) { $groups = $own } }
$version = ($groups | Select-Object -First 1).Version
if (-not $version) { throw "No <Version> for $appName" }
Write-Host "$appName $version"

if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
$app = Join-Path $Work "app"
New-Item -ItemType Directory -Force $app | Out-Null

# 1. the launcher, self-contained (the prototype: its flavor, with its own bin/obj)
$flavor = if ($Product -eq "Prototype") { "-p:Flavor=Prototype" } else { "-p:Flavor=" }
dotnet publish (Join-Path $root $appProj) -c Release -r win-x64 --self-contained true $flavor `
  -p:PublishTrimmed=true -p:TrimMode=partial -p:PublishReadyToRun=true `
  -p:DebugType=none -o $app --nologo -v quiet
# (System.Text.Json runs on generated code: Core/JsonContexts.cs, Content/ContentJson.cs; no reflection serializer needed)
# (ReadyToRun: the window opens in about half the time, for ~10 MB more installer; AcrLauncher.App.csproj leaves
#  the libraries the start doesn't need as IL, or it would be ~19 MB more)
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (launcher) failed" }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force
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
if ($Product -eq "Prototype") {
  $lines.Add("  UE4SS probes (ue4ss\probes) and the Car Tuner page (tuner-web) - this project's own")
  $lines.Add("  Microsoft Edge WebView2 runtime - not bundled: the one Windows ships is used")
  $lines.Add("  Microsoft.Web.WebView2 (NuGet, the Car Tuner page's browser control) - see its package licence, https://aka.ms/webview") }
if ($Product -ne "TableMerger") { $lines.Add("  Brand logos (Simple Icons 13.21.0, https://simpleicons.org) - CC0-1.0; the logos are trademarks of their owners") }
$lines.Add("  .NET runtime - MIT, https://github.com/dotnet/runtime")
$lines.Add("")
$lines.Add("NuGet packages (licence as declared by each package)")
foreach ($k in ($pkgs.Keys | Sort-Object)) {
  $id, $ver = $k -split '\|'
  $nuspec = Get-ChildItem (Join-Path $pkgRoot "$($id.ToLower())\$ver") -Filter *.nuspec -ErrorAction SilentlyContinue | Select-Object -First 1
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
dotnet publish (Join-Path $root "src\AcrLauncher.Setup\AcrLauncher.Setup.csproj") -c Release "-p:Payload=$payload" "-p:Version=$version" "-p:SetupProduct=$Product" -o $setupOut --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (setup) failed" }

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "$setupName-$version.exe"
Copy-Item (Join-Path $setupOut "$setupName.exe") $out -Force
$hash = (Get-FileHash $out -Algorithm SHA256).Hash
"$hash  $setupName-$version.exe" | Set-Content (Join-Path $dist "$setupName-$version.exe.sha256") -Encoding ascii
Write-Host ("{0}  ({1:N1} MB)  sha256 {2}" -f $out, ((Get-Item $out).Length / 1MB), $hash)
Remove-Item $Work -Recurse -Force
