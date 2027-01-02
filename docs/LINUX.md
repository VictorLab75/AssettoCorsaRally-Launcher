# ACR Launcher on Linux

Assetto Corsa Rally runs on Linux through Steam's Proton; this is the launcher as a normal Linux program next to it (64-bit
x86). It is the same launcher as on Windows, released with it under the same version number.

## Start it

1. Start the game once from Steam and close it (Proton makes the game's Windows folders then).
2. Unpack the archive anywhere in your home folder: `tar -xzf AcrLauncher-Linux-<version>.tar.gz`
3. Run `AcrLauncher` in the `ACR Launcher` folder.
   If the game isn't found: Settings > Choose the game folder…, or `./AcrLauncher --game "<folder>/steamapps/common/Assetto Corsa Rally"`.
4. The launcher asks for what it needs to read cars and stages: the Oodle runtime (a click downloads it) and the mappings of
   your game build (**Make mappings**: the game starts for about a minute and closes again).

To update, press **Get the update** when the launcher says a new version is out. Or by hand: close the launcher, delete the old
`ACR Launcher` folder and unpack the new one. Your settings are elsewhere
(`~/.config/AcrLauncher` and `~/.local/share/AcrLauncher`) and stay.

`./acrl info` prints the folders it found, and whether the game is running.

## If the mappings can't be made

Many distributions only let a program read another one with permission. The launcher then shows the command to type, once
after an update of the launcher that changes this program:

`sudo setcap cap_sys_ptrace=ep "<folder>/ACR Launcher/tools/acr-mappings"`

A `.usmap` of the same game build made on a Windows PC works too: `./acrl config usmap <file>`.

## What is different from Windows

- The game's saves, settings, setups and liveries are read where Proton keeps them (`steamapps/compatdata/3917090/pfx`; the
  `ACR_PROTON_PREFIX` variable points the launcher at another prefix).
- UE4SS needs no launch options: before each start, the launcher sets Wine's DLL override for `acr.exe` in the prefix's
  `user.reg`. An override you made yourself is kept.
- Not there yet: wheels and pedals (Devices, the restart wheel button, wheel buttons in a UE4SS mod's Keys panel: it asks for
  keys only; a button written in the mod's `keys-user.txt` is kept and shown), recording voice pacenotes, Car Studio.
- Mods can't be dropped on the window (Avalonia 11 has no drag and drop on Linux): use **Install mods…**.

## For developers

### Keep it in step

Every change to the launcher is for both systems. In new code:

- the game's own folders come from `GameFolders` (the Proton prefix), never straight from `SpecialFolder`;
- file names use `FileNames.Invalid`, shared locks `Locks.Name`, the running game `GameProcess`;
- a Windows call (user32, the registry, a Windows program) sits behind `OperatingSystem.IsWindows()`, and Linux does something
  sensible, even if that is hiding the feature. Then list it above;
- paths are joined with `Path.Combine`, and compared as they are spelled: Linux tells `Mods` from `mods`. A mod's file that goes
  among the game's own takes the spelling already there (`ModInstaller.AsSpelled`): Proton sees one of the two.

`LinuxInStepTests` fails when a source file breaks the first three. It can't see everything, so read a change for the rest.

### Release

`python tools/build_linux.py`, right after `build-installer.ps1`, from the same sources: `dist/AcrLauncher-Linux-<version>.tar.gz` and
its `.sha256`, put on the same GitHub release as the Windows installer (the launcher downloads its update from there, by these exact names).

It needs two programs built for 64-bit Linux in `tools/linux`, and stops without them (`--without-tools` makes a test package):

- `retoc` 0.1.5, from `retoc_cli-x86_64-unknown-linux-gnu.tar.xz` of <https://github.com/trumank/retoc/releases/tag/v0.1.5>
  (SHA-256 of the archive: `3c309a4aea0c6d0a5c6ee31b1d1b32768eb86ac67e3a1890d677eabe6ce26b36`);
- `acr-mappings`, built from the acr repo on Linux: `cargo build --release --manifest-path tools/acr-mappings/Cargo.toml`.
  Build it again whenever the Windows one is.
  Or on Windows, as one static program for every distribution: `rustup target add x86_64-unknown-linux-musl`, Zig as the C compiler
  (`CC_x86_64_unknown_linux_musl` = a .bat with `zig cc -target x86_64-linux-musl %*`, `AR_…` the same with `zig ar %*`,
  `CRATE_CC_NO_DEFAULTS=1`, `CFLAGS_…=-O3 -fPIC`), `CARGO_TARGET_X86_64_UNKNOWN_LINUX_MUSL_LINKER=rust-lld`, then the same command with
  `--target x86_64-unknown-linux-musl`.
