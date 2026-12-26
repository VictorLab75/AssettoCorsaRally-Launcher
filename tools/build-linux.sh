#!/usr/bin/env bash
# Builds the Linux x64 launcher: dist/AcrLauncher-linux-x64/ and a .tar.gz of it.
# Needs the .NET 10 SDK on PATH (or DOTNET=/path/to/dotnet). retoc v0.1.5 (MIT) is fetched for this
# machine unless tools/retoc/retoc is already there. Optional: ACR_MAPPINGS_EXE=/path/to/linux/acr-mappings
# embeds the mappings tool (Windows builds get it from the sibling acr repo).
# The Windows installer stays tools/build-installer.ps1 (PowerShell, WinExe setup).
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
case "$(uname -m)" in
  x86_64|amd64) arch=x64; retoc_triple=x86_64-unknown-linux-gnu ;;
  *) echo "Unsupported architecture: $(uname -m) (Linux x64 only)" >&2; exit 1 ;;
esac
rid="linux-$arch"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props" | head -n1)
dotnet=${DOTNET:-dotnet}
command -v "$dotnet" >/dev/null || { echo "dotnet SDK 10 not found on PATH (set DOTNET=/path/to/dotnet)" >&2; exit 1; }

retoc="$root/tools/retoc/retoc"
if [ ! -x "$retoc" ]; then
  echo "Fetching retoc v0.1.5 ($retoc_triple)..."
  tmp=$(mktemp -d)
  trap 'rm -rf "$tmp"' EXIT
  url="https://github.com/trumank/retoc/releases/download/v0.1.5/retoc_cli-$retoc_triple.tar.xz"
  curl -fsSL "$url" -o "$tmp/retoc.tar.xz"
  curl -fsSL "$url.sha256" -o "$tmp/retoc.tar.xz.sha256"
  (cd "$tmp" && sed "s/retoc_cli-$retoc_triple.tar.xz/retoc.tar.xz/" "retoc.tar.xz.sha256" | sha256sum -c -)
  tar -xJf "$tmp/retoc.tar.xz" -C "$tmp"
  mkdir -p "$root/tools/retoc"
  cp "$tmp/retoc_cli-$retoc_triple/retoc" "$retoc"
  chmod +x "$retoc"
  rm -rf "$tmp"; trap - EXIT
fi

out="$root/dist/AcrLauncher-linux-$arch"
rm -rf "$out"
mkdir -p "$out"
mappings=()
if [ -n "${ACR_MAPPINGS_EXE:-}" ]; then mappings=(-p:AcrMappingsExe="$ACR_MAPPINGS_EXE"); fi

# Self-contained. Not trimmed: App and CLI share one folder, and each trimmed publish would cut framework
# members the other needs (publishing the app trimmed then overwriting it with the CLI's trimmed runtime breaks it).
for proj in src/AcrLauncher.App/AcrLauncher.App.csproj src/AcrLauncher.Cli/AcrLauncher.Cli.csproj; do
  "$dotnet" publish "$root/$proj" -c Release -r "$rid" --self-contained true \
    -p:PublishTrimmed=false -p:DebugType=none -o "$out" --nologo -v quiet "${mappings[@]}"
done
chmod +x "$out/AcrLauncher" "$out/acrl" "$out/tools/retoc/retoc"

# Desktop entry + icon: the Windows .ico isn't read by Linux desktops. The install script is run
# from the extracted folder so the entry carries that location's absolute paths, not the build folder's.
cp "$root/docs/images/icon.png" "$out/acr-launcher.png"
cat > "$out/install-desktop.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
mkdir -p "$data/applications"
esc=$(printf '%s' "$dir" | sed 's/[\\"`$]/\\&/g')
cat > "$data/applications/acr-launcher.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=ACR Launcher
Comment=Launcher and mod manager for Assetto Corsa Rally
Exec="$esc/AcrLauncher"
Icon=$dir/acr-launcher.png
Categories=Game;
Terminal=false
DESKTOP
EOF
chmod +x "$out/install-desktop.sh"

tar -C "$root/dist" -czf "$root/dist/AcrLauncher-linux-$arch.tar.gz" "AcrLauncher-linux-$arch"
ls -lh "$out/AcrLauncher" "$out/acrl" "$root/dist/AcrLauncher-linux-$arch.tar.gz"
echo "Built ACR Launcher $version for $rid: $out"
