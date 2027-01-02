"""Builds the Linux version: dist/AcrLauncher-Linux-<version>.tar.gz + .sha256 (the launcher and acrl, .NET included).

python tools/build_linux.py [--out <folder>] [--without-tools]
Run it for every release, right after build-installer.ps1: same sources, same version (Directory.Build.props).
Runs on Windows or Linux. Its build files go to a temporary folder: the bin and obj of a running launcher aren't touched.

tools/linux holds the two helper programs built for Linux: retoc (table merge, mod check, pacenotes) and acr-mappings
(mappings after a game update). Without them it stops; --without-tools makes a test package that lacks those features.
"""
import argparse, glob, hashlib, json, os, re, shutil, subprocess, sys, tarfile, tempfile
import xml.etree.ElementTree as ET

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ACR = os.path.join(os.path.dirname(REPO), "repo", "acr")
TOOLS = {"retoc": "tools/retoc/retoc", "acr-mappings": "tools/acr-mappings"}   # in tools/linux -> in the package
RUN = {"AcrLauncher", "acrl", "createdump", *TOOLS.values()}                    # the executable bit, which Windows doesn't keep
WINDOWS_ONLY = {"tools/retoc/retoc.exe", "tools/retoc/SOURCE.txt"}
LICENCE = re.compile(r"^(LICENSE|LICENCE|NOTICE|THIRD-?PARTY-?NOTICES)", re.I)


def notices(app, version):
    """THIRD_PARTY_NOTICES.txt and licenses/, as build-installer.ps1 makes them for Windows."""
    lines = [f"ACR Launcher {version} for Linux - third-party components", "", "Bundled tools",
             "  retoc 0.1.5 (tools/retoc) - MIT, https://github.com/trumank/retoc (licence: tools/retoc/LICENSE)",
             "  acr-mappings (tools) - MIT or Apache-2.0 (licence files beside it)",
             "  UE4SS 3.0.1 (ue4ss/UE4SS-runtime) - MIT, https://github.com/UE4SS-RE/RE-UE4SS",
             "  Fonts of the rally plates (presentation/fonts): Oswald, Lato - SIL OFL 1.1; Roboto - Apache-2.0; DejaVu Serif - Bitstream Vera licence (licence texts beside them)",
             "  Brand logos (Simple Icons 13.21.0, https://simpleicons.org) - CC0-1.0; the logos are trademarks of their owners",
             "  whisper.cpp and ggml (runtimes/linux-x64, through Whisper.net) - MIT, https://github.com/ggml-org/whisper.cpp",
             "  Inter font (in Avalonia.Fonts.Inter.dll) - SIL OFL 1.1, https://github.com/rsms/inter",
             "  Rajdhani font (in AcrLauncher.dll) - SIL OFL 1.1, Copyright (c) 2014 Indian Type Foundry; licenses/Rajdhani",
             "  .NET runtime - MIT, https://github.com/dotnet/runtime", "",
             "NuGet packages (licence as declared by each package; the licence files they carry are in licenses/)"]
    found = json.loads(subprocess.run(["dotnet", "list", os.path.join(REPO, "src", "AcrLauncher.App", "AcrLauncher.App.csproj"), "package",
                                       "--include-transitive", "--format", "json"], check=True, capture_output=True, encoding="utf-8").stdout)
    packages = sorted({(p["id"], p["resolvedVersion"]) for project in found["projects"] for fw in project.get("frameworks", [])
                       for p in fw.get("topLevelPackages", []) + fw.get("transitivePackages", [])})
    if not packages:
        sys.exit("no NuGet packages listed: the notices would be empty")
    root = os.environ.get("NUGET_PACKAGES") or os.path.join(os.path.expanduser("~"), ".nuget", "packages")
    for name, ver in packages:
        folder, licence = os.path.join(root, name.lower(), ver), "see package"
        for f in os.listdir(folder) if os.path.isdir(folder) else []:
            if LICENCE.match(f) and os.path.isfile(os.path.join(folder, f)):
                os.makedirs(os.path.join(app, "licenses", name), exist_ok=True)
                shutil.copy(os.path.join(folder, f), os.path.join(app, "licenses", name))
        for nuspec in glob.glob(os.path.join(glob.escape(folder), "*.nuspec"))[:1]:
            meta = {e.tag.split("}")[-1]: e for e in ET.parse(nuspec).getroot()[0]}
            if "license" in meta:
                licence = ("" if meta["license"].get("type") == "expression" else "file in package: ") + (meta["license"].text or "")
            elif "licenseUrl" in meta:
                licence = meta["licenseUrl"].text or licence
            if "projectUrl" in meta and meta["projectUrl"].text:
                licence += " - " + meta["projectUrl"].text
        lines.append(f"  {name} {ver} - {licence}")
    with open(os.path.join(app, "THIRD_PARTY_NOTICES.txt"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def add_tools(app, without):
    missing = []
    for name, rel in TOOLS.items():
        src, to = os.path.join(REPO, "tools", "linux", name), os.path.join(app, *rel.split("/"))
        if not os.path.isfile(src):
            missing.append(name)
            continue
        with open(src, "rb") as f:
            if f.read(4) != b"\x7fELF":
                sys.exit(f"{src} isn't a Linux program")
        os.makedirs(os.path.dirname(to), exist_ok=True)
        shutil.copy(src, to)
    if missing and not without:
        sys.exit("missing in tools/linux: " + ", ".join(missing) + " (--without-tools makes a test package without them)")
    if "acr-mappings" not in missing:
        for f in ("LICENSE-MIT", "LICENSE-APACHE", "THIRD_PARTY_NOTICES.md"):
            shutil.copy(os.path.join(ACR, f), os.path.join(app, "tools", "acr-mappings." + f))
    return missing


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=os.path.join(REPO, "dist"))
    ap.add_argument("--without-tools", action="store_true")
    args = ap.parse_args()
    props = open(os.path.join(REPO, "Directory.Build.props"), encoding="utf-8-sig").read()
    version = re.search(r"<Version>([^<]+)</Version>", props).group(1)
    tmp = tempfile.mkdtemp(prefix="acrl-linux-")
    try:
        app = os.path.join(tmp, "app")
        os.makedirs(app)
        missing = add_tools(app, args.without_tools)   # first: nothing is built for a package that can't be made
        for project in ("AcrLauncher.Cli", "AcrLauncher.App"):  # the app last: its files win
            subprocess.run(["dotnet", "publish", os.path.join(REPO, "src", project), "-c", "Release", "-r", "linux-x64", "--self-contained",
                            "--artifacts-path", os.path.join(tmp, "build"), "-o", app, "-v", "q", "-clp:ErrorsOnly", "-p:DebugType=none",
                            "-p:AcrMappingsExe=none"], check=True)   # the Windows acr-mappings isn't carried inside
        notices(app, version)
        shutil.copy(os.path.join(REPO, "docs", "LINUX.md"), os.path.join(app, "README-Linux.md"))
        os.makedirs(args.out, exist_ok=True)
        target = os.path.join(args.out, f"AcrLauncher-Linux-{version}.tar.gz")
        packed = set()
        with tarfile.open(target + ".tmp", "w:gz", compresslevel=6) as tar:
            for folder, dirs, files in os.walk(app):
                dirs.sort()
                for name in sorted(files):
                    path = os.path.join(folder, name)
                    rel = os.path.relpath(path, app).replace(os.sep, "/")
                    if rel in WINDOWS_ONLY or rel.endswith(".pdb") or (rel.startswith("runtimes/") and not rel.startswith("runtimes/linux-x64/")):
                        continue
                    if re.match(r"(lib)?(oo2core|oodle-data)", name, re.I):
                        sys.exit(f"Oodle runtime in the package, not ours to share: {rel}")
                    info = tar.gettarinfo(path, "ACR Launcher/" + rel)
                    info.mode = 0o755 if rel in RUN else 0o644
                    info.uid = info.gid = 0
                    info.uname = info.gname = "root"
                    with open(path, "rb") as f:
                        tar.addfile(info, f)
                    packed.add(rel)
        lost = {"AcrLauncher", "acrl", "THIRD_PARTY_NOTICES.txt", "ue4ss/UE4SS-runtime/dwmapi.dll"} - packed
        if lost:
            sys.exit("missing from the package: " + ", ".join(sorted(lost)))
        os.replace(target + ".tmp", target)
        with open(target, "rb") as f:
            digest = hashlib.file_digest(f, "sha256").hexdigest().upper()
        with open(target + ".sha256", "w", newline="\n") as f:
            f.write(f"{digest}  {os.path.basename(target)}\n")
        print(f"{target}  {os.path.getsize(target) / 1e6:.0f} MB, {len(packed)} files  sha256 {digest}")
        if missing:
            print("TEST PACKAGE, not for a release: without " + ", ".join(missing))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
