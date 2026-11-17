# ACR Launcher

Content Manager–style launcher for Assetto Corsa Rally. Plan and findings: [docs/ROADMAP.md](docs/ROADMAP.md).

## Layout

| Project | What |
|---|---|
| `src/AcrLauncher.Core` | game detection, pak mods (scan / enable / disable), UE4SS mods |
| `src/AcrLauncher.Cli` | `acrl` — the same operations from a terminal, for checks and scripts |
| `src/AcrLauncher.App` | Avalonia desktop window (`AcrLauncher.exe`) |
| `tests/AcrLauncher.Core.Tests` | xUnit tests on throwaway folders (never the real install) |

## Build and test

```powershell
dotnet build
dotnet test
src\AcrLauncher.Cli\bin\Debug\net10.0\acrl.exe info
src\AcrLauncher.App\bin\Debug\net10.0\AcrLauncher.exe
```

Both take `--game <install folder>`; otherwise `ACR_GAME_DIR`, then the Steam libraries.

## Pak mods

- Enabled: anything in `acr\Content\Paks\~mods`, plus non-stock containers in `acr\Content\Paks\` itself
  (stock = `pakchunkN[optional]-Windows.*` and `global.*`, never listed or moved).
- Disabled: `<game>\ACR-Disabled-Mods`, same relative layout; Paks-root mods go under `ACR-Disabled-Mods\[Paks]\`.
  A mod has the same id in both places (`Cars`, `Repacked/Turini Copy (extracted)`, `[Paks]/zz_Foo_P`).
- Only the pak-set files (`.pak` `.utoc` `.ucas` `.sig`) move; other files in a mod folder stay put.
- Refused while the game runs; all targets are checked first; a failed move is rolled back.
- Each pak set is a mod. A folder holding 2+ mods is a group (one checkbox for all, foldable, members indented);
  a folder with one set shows as that mod under the folder name.

## Content (cars, stages, menu images)

`src/AcrLauncher.Content` (CUE4Parse + BCnEncoder.Net, same versions as the repo's acr-ref):

- Stock: `DT_Cars` / `DT_CarsTextures` and `DT_TracksVariants` / `DT_Tracks` / `DT_TracksTextures` from the stock
  containers only. Images go row → texture-table row → texture: `CarTexture`, `CarPerspectiveTextureMap`
  (Top/Back/Left); `VariantImage`, `LobbyVariantImage`, `MapSmall`, `ElevationMap`.
- Mods ship a full copy of those tables (stock rows + theirs). Each mod that ships one is opened on its own
  (its `.utoc` + the engine's `global.utoc`), enabled or disabled, and its entries are the rows stock lacks.
  A row added by two mods is reported (only one copy of a table reaches the game).
- Images are decoded on demand (BC1/3/4/5/7, BGRA8) and cached as PNG in `%LOCALAPPDATA%\AcrLauncher\cache\images`.
- Needs the build's usmap and the Oodle runtime: `acrl config usmap <file or folder of <buildid>.usmap>`,
  `acrl config oodle <oodle-data-shared.dll>` (or the setup box in the Content tab). Nothing is downloaded.
- The window closes the containers it reads before moving mod files (Windows can't move an open file).

## Categories

Detected from the file list in each mod's `.utoc` (no `.ucas` read), first match wins:

| Category | Signal |
|---|---|
| Stage | a level (`.umap`) or the track-selection tables (`Data/Database/Main/TrackSelection/`) |
| Car | vehicle data (`Data/Vehicles/<car>/`) |
| Codriver | pacenote data (`Data/Pacenote/`) |
| Misc | anything else |

A group takes the category most of its mods share (Misc only if nothing else). The category picker in the window
(or `acrl category <path> <Car|Stage|Codriver|Misc|auto>`) overrides it. Overrides and fold state are saved in
`%APPDATA%\AcrLauncher\settings.json`.
