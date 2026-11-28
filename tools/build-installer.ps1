<#
  Builds the shareable installer: dist\AcrLauncher-Setup-<version>.exe
    1. publishes the launcher self-contained for win-x64 (no .NET needed on the other PC), trimmed (TrimMode=partial:
       only the framework is trimmed; the launcher's own and NuGet assemblies stay whole for their reflection)
    2. adds THIRD_PARTY_NOTICES.txt (licences read from each NuGet package's own .nuspec)
    3. packs it into one solid tar + Brotli payload (tools\pack) and builds src\AcrLauncher.Setup around it
       (one exe, per-user install)
  The version comes from Directory.Build.props.
  Usage:  powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
#>
param([string]$Work = (Join-Path $env:TEMP "AcrLauncher-installer-build"))
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
[xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "No <Version> in Directory.Build.props" }
Write-Host "ACR Launcher $version"

if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
$app = Join-Path $Work "app"
New-Item -ItemType Directory -Force $app | Out-Null

# 1. the launcher, self-contained
dotnet publish (Join-Path $root "src\AcrLauncher.App\AcrLauncher.App.csproj") -c Release -r win-x64 --self-contained true `
  -p:PublishTrimmed=true -p:TrimMode=partial -p:JsonSerializerIsReflectionEnabledByDefault=true `
  -p:DebugType=none -o $app --nologo -v quiet
# (trimming turns System.Text.Json's reflection serializer off by default; settings, state and setups files use it)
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
$json = dotnet list (Join-Path $root "src\AcrLauncher.App\AcrLauncher.App.csproj") package --include-transitive --format json | Out-String | ConvertFrom-Json
$pkgs = @{}
foreach ($p in $json.projects) { foreach ($fw in $p.frameworks) {
  foreach ($d in @($fw.topLevelPackages) + @($fw.transitivePackages)) { if ($d) { $pkgs["$($d.id)|$($d.resolvedVersion)"] = $d } } } }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("ACR Launcher $version - third-party components")
$lines.Add("")
$lines.Add("Bundled tools")
$lines.Add("  retoc 0.1.5 (tools\retoc) - MIT, https://github.com/trumank/retoc (licence: tools\retoc\LICENSE)")
$lines.Add("  acr-mappings (written to tools\ on first start) - MIT or Apache-2.0 (licence files bundled with it)")
$lines.Add("  Brand logos (Simple Icons 13.21.0, https://simpleicons.org) - CC0-1.0; the logos are trademarks of their owners")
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
dotnet publish (Join-Path $root "src\AcrLauncher.Setup\AcrLauncher.Setup.csproj") -c Release "-p:Payload=$payload" -o $setupOut --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (setup) failed" }

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "AcrLauncher-Setup-$version.exe"
Copy-Item (Join-Path $setupOut "AcrLauncher-Setup.exe") $out -Force
$hash = (Get-FileHash $out -Algorithm SHA256).Hash
"$hash  AcrLauncher-Setup-$version.exe" | Set-Content (Join-Path $dist "AcrLauncher-Setup-$version.exe.sha256") -Encoding ascii
Write-Host ("{0}  ({1:N1} MB)  sha256 {2}" -f $out, ((Get-Item $out).Length / 1MB), $hash)
Remove-Item $Work -Recurse -Force
