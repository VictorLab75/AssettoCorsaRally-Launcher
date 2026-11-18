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
- Needs the build's usmap and the Oodle runtime. Both are found on this PC by themselves (`acrl config auto`): each
  usmap is proven on the stock tables, and the winners are copied to `%LOCALAPPDATA%\AcrLauncher`. Set them by hand
  with `acrl config usmap|oodle <path>` or in Settings. Nothing is downloaded.
- Settings → Make mappings (`acrl mappings make`) runs acr-mappings: it starts ACR through Steam, reads its data
  layout from outside the game (read-only), writes the usmap and closes ACR again. The result is proven the same way.
- acr-mappings.exe is built into the launcher (from `..\repo\acr\tools\acr-mappings\target\release`, or
  `-p:AcrMappingsExe=<exe>` / `-p:AcrMappingsRepo=<acr repo>`; the build warns and goes on without it). On first start
  it is written to `tools\` next to the launcher with its licence notices, or to `%LOCALAPPDATA%\AcrLauncher\tools`
  if that folder is read-only. A newer bundle replaces the launcher's own copy, never one the user put there.
  A path in Settings (`acrl config tool <exe>`) wins over both.
- The window closes the containers it reads before moving mod files (Windows can't move an open file).

## Events, medals and game display

- Events page (`acrl events [--all]`): the game's fixed challenges from `Challenges/DT_FixedChallenges*`
  (groups, categories, car, stage, weather, start time, medal times or positions), with the player's results from
  `%LOCALAPPDATA%\acr\Saved\SaveGames\PlayerDataSaveSlot.sav`. The save is only read (shared with the game): each
  result is `[id][medal u8: 1 gold, 2 silver, 3 bronze]["/Script/acr"][RaceEventChallengeResultDataTime|Position
  {Value}][date ticks]`. It is read again when the page opens and when ACR closes. **Drive** puts the event's car
  and stage on Home.
- Crew (`acrl profile`): driver and co-driver names and nationality from the same save.
- Settings → Game display (`acrl video [res=WxH mode=0|1|2 vsync=on|off fps=N hdr=on|off]`): resolution, window
  mode, frame limit, v-sync and HDR in `GameUserSettings.ini`, written only while ACR is closed; the first save keeps
  the original as `.launcher.bak`. Quality levels are left to the game (it keeps them in its save).

## Car setups

- Stored by the game in `%LOCALAPPDATA%\acr\Saved\SaveGames\CarSetupsDataSaveSlot.sav` (all cars in one file). After
  the GVAS header and the `CarSetupsSaveGameData` name: `[size][version 1][car count]`, then per car
  `[car][setup count]` and per setup `[i32 ?][u8 ?][i32 ?][name][author][date ticks][game version][car][track]
  [surfaces[]][weathers[]][tags[]][count]{[key "Wheels.FrontLeft.Camber"][value "-3.300000" | "(Discs:Row)"]}`.
  The three leading fields aren't understood and are kept as read.
- Setups page (wrench icon) / `acrl setups [list|show|export|import|delete]`: setups by car with the game's own
  setting names, units and help text (`Data/CarSetups/DA_CarSetupDefinition`, units from `Common/DT_Units`), rename,
  duplicate, delete, export to / import from a shareable `.acrsetup` (JSON) file.
- **Setup for** (Tarmac / Gravel / Snow, the car's preset surfaces) picks which ranges and game defaults apply; it starts
  on the stage's surface, else the setup's first. It's a view choice, not written to the setup (the save keeps a list
  of surfaces per setup). On a game default, picking another surface opens that surface's default.
- Each changeable value has a slider (when the game gives both bounds), a box to type a value (refused outside the
  range, snapped to the step), and the game's default for the picked surface next to it. **Hide fixed values** hides
  parts and gear sets (discs, calipers, pads…), which can't be changed here; it is kept in the launcher settings.
  The slider only edits on a move by the user (pointer or keyboard): its bounds also include the current value, so a
  saved value outside the range is shown as is, in red, and never pulled in by the slider.
- Values can be edited within the car's ranges from `DA_<car>Presets` (`Ranges`: Min/Max/Step per setting; a surface
  preset's `RangesOverrides` replace the fields they give, e.g. Gravel springs). A bound the asset leaves out comes from
  engine defaults we can't read, so it isn't enforced ("no min"). Edits snap to the step and the known bounds; left/right
  pairs follow `SymmetricalSettings` when linked. Part and gear picks (Discs, Gears…) are shown, not edited. The car
  row ↔ presets link is the vehicle folder (`DT_Cars.Asset` and the presets' `CarData` both live in
  `/Game/Data/Vehicles/<folder>/`). `acrl setups show <car> <name> --ranges [--surface Gravel]` lists them.
- Value edits stay in memory until **Save** (or **Discard**); rename, duplicate, delete and import write at once.
- Game defaults: every stock car lists its preset surfaces (Tarmac, Gravel, Snow where shipped). Built like the game's
  presets: the setting keys are the car's `Ranges` keys (the game saves exactly these), each key's value comes from
  `PhysicsCarSetup` at the path in the definition (`CarSettingDefinitionValue.Reference.Path`, e.g.
  `DampersSetupData[0].Slow.Bump`), then the surface's `ValuesOverrides` replace theirs. Values the asset doesn't hold
  (calipers/discs the game derives from car parts, ABS/TC/lights/FFB engine defaults, overrides stored without a value)
  are taken from the player's newest setup of that car when there is one (the row says so), else left empty.
  `acrl setups defaults [<car>]` lists them and what's missing.
- Changing a value on a default makes a new setup "<Surface> from default" (in memory; Discard drops it). It can be
  saved only when no value is empty. Fields the launcher can't work out (game version, the three unknown leading
  fields) are copied from the newest setup the game saved. Not yet confirmed that the game loads such a setup.
- Writes only while ACR is closed, only if the file reads back byte for byte and hasn't changed since it was read.
  The first write keeps the original as `.launcher.bak`, every write keeps the file it replaced as `.launcher.prev`.

## Quick launch (experimental)

Home → **Quick launch** (`acrl quick <car row> <stage row>`, `acrl quick log`) starts the game and goes from the main
menu straight into a Single Stage with the Home car and stage. It needs UE4SS in the game: the launcher installs its
own small Lua mod `ue4ss\AcrQuickLaunch` (shipped next to the exe, source in `ue4ss/AcrQuickLaunch`) and switches it on
in mods.txt.

- The launcher writes `%LOCALAPPDATA%\AcrLauncher\quicklaunch.txt` (`car=`, `stage=`, `created=` unix time). The mod
  reads and deletes it at game start (ignored after 15 min); with no request it does nothing.
- Logos and "press any key": `FSM_UserSelection` goes LogoLegals → SplashScreen (waits for the user component's
  `OnUserSelectedDelegate`) → Initialization. The mod fires `Proceed` in the logo state and `UserSelected` in the
  splash state (`skip_splash=0` in the request keeps them).
- It waits until `FSM_MainPCClient` accepts the `QuickGoToTrack` transition (only the MainMenu state has it), then calls
  `UFsm::Trigger({State, "QuickGoToTrack"})`: SetQuickStart(true) → SelectSingleStage → SetupSingleEvent →
  `FSM_SetupRaceEventClient` InitNewRaceEvent (your last Single Stage settings) → CheckQuickStart → StartEvent.
- The FSMs' blueprint `OnEnter_<State>` functions can't be hooked (not called through ProcessEvent; first test showed
  none firing). So the mod hooks the native `GarageComponent:SelectTrackVariant`, which the track picker's init calls
  right after InitNewRaceEvent, swaps its argument for the requested stage, and then sets the stage and car the way
  the game's pickers do: `PlayerRaceConfigurationComponent`
  `ServerSetTrack` / `ServerSetCar`, `GarageComponent` `SelectTrackVariant` / `SelectCar`, `PlayerProfile`
  `SetRaceEventDefaultCar` (owners from `AcrGameUtilsFunctionLibrary`). Weather, time and options stay as last time.
- Each step goes to `UE4SS.log` and `%LOCALAPPDATA%\AcrLauncher\quicklaunch.log`; the launcher shows the last line
  when the game closes and drops a request the game never read.
- If a race is in progress the game shows its resume dialog first; the mod logs it and leaves the answer to you.
- Close on exit (Quick launch ▾ → "Close the game when I leave the stage", on by default; `quit_on_exit=1`,
  `acrl quick … --stay` to keep the menu): the game has no quit in its pause menu, so in a quick launched session
  pause → Main menu closes the game. The mod waits until the menu FSM it left from is gone (stage world), then at the
  next MainMenu fires the game's own `ExitGame` → dialog `Quit` → `QuitGame`. A normal Launch has no request, so the
  mod does nothing and the main menu stays.
- Tested in game 2026-11-18: splash skipped, car and stage swapped (Hafren North + Polo), close on exit. The first version crashed
  ~10 s after setting the car: its own `GarageComponent.SelectCar` call loaded a garage car while the game was
  leaving for the stage. The mod now only swaps the arguments of the game's own garage calls.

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
