# ACR Launcher: developer notes

How the launcher is built and how each part works. For players: [the user guide](README.md). Plan and findings: [ROADMAP.md](ROADMAP.md).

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

## Installer (shareable)

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

Writes `dist\AcrLauncher-Setup-<version>.exe` (+ `.sha256`); the version is `<Version>` in `Directory.Build.props`.
The launcher is published self-contained for win-x64 (the other PC needs no .NET), trimmed (`TrimMode=partial`: only
the framework is cut down; the launcher's and NuGet assemblies stay whole for their reflection; System.Text.Json runs on
generated code, `Core/JsonContexts.cs` and `Content/ContentJson.cs`, so its reflection serializer stays off and
the publish has no JSON trim warnings) and ReadyToRun (the window opens in ~0.85 s instead of ~1.55 s warm; the
libraries the start doesn't need are left as IL by `PublishReadyToRunExclude` in the App project, ~10 MB more
installer instead of ~19), with `THIRD_PARTY_NOTICES.txt`
(licences as each NuGet package declares them, plus retoc, acr-mappings, Simple Icons, .NET), packed by `tools\pack` into one solid
tar compressed with Brotli (quality 11, 16 MB window; built into .NET, so the setup needs no other decompressor) and
embedded in `src\AcrLauncher.Setup` (one exe, trimmed single-file). The setup installs per user, no admin rights:
`%LOCALAPPDATA%\Programs\ACR Launcher`, Start menu shortcut, desktop shortcut if wanted, an entry in Windows'
installed apps (Uninstall runs `uninstall.cmd`: shortcuts, entry and folder; settings, game and mods are kept). An
update replaces the files the previous install listed (`installed-files.txt`) and leaves files added since. Switches
for tests: `/dir <folder> /quiet /noshortcuts /noregistry /nolaunch`. Not code-signed: Windows SmartScreen warns on
first run ("More info" → "Run anyway"). Oodle is not bundled (it isn't ours to ship): the launcher looks for one in the
player's other Steam games (e.g. DiRT Rally 2.0 ships `oo2core_9_win64.dll`) and FModel; if none is found, Settings and
the library show a Download Oodle button (see below).

## Pak mods

- Enabled: anything in `acr\Content\Paks\~mods`, plus non-stock containers in `acr\Content\Paks\` itself
  (stock = `pakchunkN[optional]-Windows.*` and `global.*`, never listed or moved).
- Disabled: `<game>\ACR-Disabled-Mods`, same relative layout; Paks-root mods go under `ACR-Disabled-Mods\[Paks]\`.
  A mod has the same id in both places (`Cars`, `Repacked/Turini Copy (extracted)`, `[Paks]/zz_Foo_P`).
- Only the pak-set files (`.pak` `.utoc` `.ucas` `.sig`) move; other files in a mod folder stay put.
- Refused while the game runs; all targets are checked first; a failed move is rolled back.
- Each pak set is a mod. A folder holding 2+ mods is a group (one checkbox for all, foldable, members indented);
  a folder with one set shows as that mod under the folder name.

## Merged tables (mods that ship game tables)

Some mods ship whole copies of stock data tables (`DT_*`, `FMBL_*`: DT_Cars, DT_CarsPresets, DT_AvailableCars,
FMBL_BankLookup…). A copy replaces the whole table, so a copy made for an older game hides what an update added or
renamed (seen after build 26756580: the Delta S4s missing, setup presets renamed `X` → `XPresets`), and two such mods
hide each other's rows. The launcher merges them into one pak of its own.

- **Warning.** A red banner over every page when a switched-on mod ships a stock table and the merged pak is missing,
  made for another build (the game was updated: "Before you play"), or made from other mods (one switched on, off or
  changed). Checked at start, after every mod toggle and when the game closes. "Not now" hides it until the state changes.
- **Merge tables** (or `acrl tables merge [--out <dir>]`; `acrl tables` lists the mods and the state). Per table:
  the current game's rows; each mod's own rows added (with the imports and sub-objects they point at, e.g. FMBL's
  per-bank tables), a later-loading mod's row replacing an earlier one's; a mod row equal to a game row under another
  name (a renamed leftover) dropped; a mod's own version of a game row ignored (listed in the report); tables UAssetAPI
  can't read row by row (DT_RaceEventConfigurations, DT_RaceEventTypes) kept as in the game (the mod's change listed as lost).
- **Output**: `~mods\AcrLauncher Merged Tables\AcrLauncherTables_9_P.*` (no `zz_`: the order comes from `_9_P`). The `_9_P` name gives pak order 1003
  (UE: `_P` +100, `_n_P` +100×(n+1)), above ordinary `_P` mods (103), so it loads after them and wins. A mod whose
  name gives it the same or a higher order is flagged in the report.
- **Safety**: refused while the game runs (a `--out` test build may run with it); work in `<game>\AcrLauncher-work`
  (a test build's: `<out>\work` on the game's drive; hard links to the containers, deleted afterwards); the pak is built, `retoc verify`-ed and read back (row counts) before anything goes into `~mods`.
  State `%LOCALAPPDATA%\AcrLauncher\tables_merge.json`, report `tables_merge_report.txt` next to it ("Open the report").
- **Tools**: bundled `tools\retoc\retoc.exe` (v0.1.5, zen ↔ legacy) and UAssetAPI 1.1.0 (rows ↔ JSON through the build's
  usmap). A mod's tables are read with the game's containers and the other switched-on mods staged next to it (those
  shipping the same tables left out), otherwise retoc can't name what its rows import ("UnknownExport"); rows that still
  point at something missing (a mod they need is off) are left out and listed. A mod copy that doesn't round-trip
  byte-identically under the current usmap (row layout changed) is skipped and listed.
- Needs mappings for the current build (made after an update from Settings → Make mappings).
- **Speed**: one retoc run per source (the game, each mod) for all its tables. `ACRL_TIMING=1` prints how long each
  step of a merge or a mod check took to stderr (`acrl tables merge --out …`, `acrl fixes run --out … --mod …`).
  2026-12-08 on the dev PC: merge 33 → 10 s; Tossa stage check 220–350 → 95–125 s (slowest packages read first:
  the world partition maps take up to a minute each; packages clearly over 128 MB not unpacked; parent lookup on
  several threads).

## Content (cars, stages, menu images)

`src/AcrLauncher.Content` (CUE4Parse + BCnEncoder.Net, same versions as the repo's acr-ref):

- Stock: `DT_Cars` / `DT_CarsTextures` and `DT_TracksVariants` / `DT_Tracks` / `DT_TracksTextures` from the stock
  containers only. Images go row → texture-table row → texture: `CarTexture`, `CarPerspectiveTextureMap`
  (Top/Back/Left); `VariantImage`, `LobbyVariantImage`, `MapSmall`, `ElevationMap`.
- Mods ship a full copy of those tables (stock rows + theirs). Each mod that ships one is opened on its own
  (its `.utoc` + the engine's `global.utoc`), enabled or disabled, and its entries are the rows stock lacks.
  A row added by two mods is reported (only one copy of a table reaches the game).
- Images are decoded on demand (BC1/3/4/5/7, BGRA8) and cached as PNG in `%LOCALAPPDATA%\AcrLauncher\cache\images`, named `slot_version.png`: the slot is the picture (stock or mod id + asset path), the version its container (stock: game build; mod: .utoc size and time). A new version deletes the slot's older file. The sizes the launcher shows (cards 360 px, Home 1000/1920 px, …) are cached the same way in `cache\images\w<width>`, so a start decodes small PNGs instead of the game's full-size pictures (stage backdrops are 7680 px wide). Files of the old naming are deleted at start. A picture is read from the entry's own mod, else from another mod whose container holds the package (enabled first; e.g. a registry pak like `zz_acrxs_lousa_registry_99_P` adds the menu rows of several stages whose textures ship in each stage's own pak), else stock.
- Needs the build's usmap and the Oodle runtime. Both are found on this PC by themselves (`acrl config auto`): each
  usmap is proven on the stock tables, and the winners are copied to `%LOCALAPPDATA%\AcrLauncher`. Set them by hand
  with `acrl config usmap|oodle <path>` or in Settings. Oodle is searched for in FModel's folder and in every
  installed Steam game (3 folders deep). If none loads, the player can click Download Oodle (Settings, or the library's
  "can't be read yet" notice): it fetches `oodle-data-shared.dll` from the OodleUE project on GitHub with CUE4Parse's own
  downloader (what FModel uses), proves it loads and keeps it in `%LOCALAPPDATA%\AcrLauncher\oodle`. Nothing is
  downloaded without that click.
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
  {Value}][date ticks]`. It is read again when the page opens and when ACR closes. The play button on an event
  starts the game straight into it, through to the service park (see Quick launch); the trophy shows its record and
  the stage's times, the wheel the driving assists that quick launch sets for it.
- Crew (`acrl profile`): driver and co-driver names and nationality from the same save.
- Settings → Game display (`acrl video [res=WxH mode=0|1|2 vsync=on|off fps=N hdr=on|off]`): resolution, window
  mode, frame limit, v-sync and HDR in `GameUserSettings.ini`, written only while ACR is closed; the first save keeps
  the original as `.launcher.bak`. Quality levels are left to the game (it keeps them in its save).

## Home

Tiles over the stage's loading picture (also the blurred backdrop of every page); each opens a pop-up (Esc goes back):

- Rally location: the rallies (`DT_TracksLocations`: picture from `DT_TracksLocationsBackgrounds`, logo from
  `DT_TracksLocationsLogos`, country flag), then the rally's main stages (`DT_Tracks`) and a main stage's variants (`DT_TracksVariants`: length, elevation min/max, road width, sectors, surface, difficulty, map and
  elevation pictures). The tile pictures are `UITextures/MenuImages/TrackLoadingBkg` (no table lists them: matched to
  `DT_Tracks` rows by name, `La` dropped; the track's `TrackImage` otherwise).
- Cars by class (`DT_CarsClasses` names), each with a livery menu (`DT_Liveries`; the `<Car>_UserLivery` slot every car
  lists is left out: the game has no livery editor). Stored in the launcher settings (`CarLiveries`), applied by Quick launch only.
- Weather & time, driving assists, race settings: the game's own options (`Data/Options/UIConfigurations/DA_*Option`:
  label, description, the property they set, values from `DT_StringIds` / `ST_Options`), in the game's groups and
  order (`DT_OptionsGroups` → `DT_Options` → DA asset; weather headings `WEATHER_*_TITLE` from `ST_Menu`), stepped
  with arrows. The game also locks some options on others (`Configuration.ConditionalConfigurations`); their
  required values are property bags the reader doesn't decode, so the launcher doesn't lock them. Each option starts at the
  game's default: the weather ones from the default Single Stage (`DT_RaceEventConfigurations` row
  `DefaultSingleStage`, `WeatherOptions`). Race settings and driving aids have no table, so the mod reads their class
  defaults in game (`Default__RaceEventRaceSettingsSingleEventComponent`,
  `Default__RaceParticipantDataComponent.DrivingAids`) for the request's `ask=Target|Path|Kind` lines and writes
  `%LOCALAPPDATA%\AcrLauncher\gamedefaults.txt` (`Target|Path|Value`); until then those rows offer "Game setting"
  (leave the game's value alone). Changed values are stored (`QuickOptions`); Quick launch sends every value shown. Starting wetness and snow are left
  out until their slider ranges are known (the mod logs them).
- Race settings and driving aids defaults: the game's menus on a fresh Single Stage (in-game screenshots,
  2026-11-18), kept in `GameOptionDefs.MenuDefaults` by option key and value label; the mod's class-default read
  (`gamedefaults.txt`) is only used where that table has nothing. Free Drive (`FreePracticeRaceOptions.bFreeDrive`)
  is on the race page like in the game; the mod writes it on the Single Stage settings component like the other race
  options (untested: its log says whether that property exists there).
- Your own car pictures (launcher only, the game's files are untouched): a modded car's card (Home's car picker
  and the Library) has a picture button
  (choose a picture / use the mod's picture), and in the livery menu every non-stock livery (a mod's) has one too. The file is copied to `%LOCALAPPDATA%\AcrLauncher\custom_images`
  and `settings.json` `CarImages` maps `car:<row>@<mod>` / `livery:<row>@<mod>/<livery row>` to the copy. The picked
  livery's picture comes first, then the modded car's; stock cars keep the game's picture otherwise.
  `acrl content --liveries` marks the non-stock ones.
  Library car cards share the picker's livery and picture buttons (`CarButtons` template, `ContentCard.Tile`).
- Library: only content that is in the game now (cars/stages of switched-off mods are left out and counted at the
  bottom). Cars: one list, by brand (`DT_Manufacturers` names) or by class (in `DT_CarsClasses` order); saved as
  `LibraryCarGroups`. Brand headings show the game's logo (`DT_Manufacturers.Logo` → `DT_Textures`); brands it has none
  for (Toyota, Mitsubishi, Porsche, Ford, BMW, Renault, Opel, SEAT, MG) use bundled Simple Icons SVGs (CC0,
  `src/AcrLauncher.App/Assets/BrandLogos`), drawn in white. The launcher's merged tables pak is never read as a content mod (its rows are the other mods').
- Option locks, as the game's pages lock them: each `DA_<Key>Option.Configuration.ConditionalConfigurations` entry
  (requirements on other options → `bIsLocked` / `bIsUnavailable`, optional `LockedValue`). The requirement and locked
  values are property bags whose value bytes CUE4Parse skips, so `OptionLocks.cs` reads them from the package bytes
  (descriptor GUID → name, type, 5 bytes, SerialSize, then a one-property unversioned struct). A locked row is greyed
  with a padlock and no arrows, shows (and Quick launch sends) the locked value when there is one; locks chain
  (Hardcore → Car Damage on → intensities Realistic). `acrl content --options` lists them.
- Location picker: rally cards side by side like the game's Rally Selection (flag, logo, name bar), with the card's
  facts from `DT_TracksLocations` on hover / when picked: country, stage and variant counts, `SurfaceTypesData`
  shares, `DifficultyLevelData.Range` → `DT_TracksDifficultiesRanges` name, `HistoryAndTrivia`.
- Weather tile forecast, built like the game's main-stage forecast (`WB_MainStageWeatherForecast`: four slots):
  slots `DA_WeatherForecastConfig.SlotSeconds` (600) apart from the start time, icons from `DT_WeatherInfo`, and
  temperature ranges per rally: `DT_Tracks.WeatherTypesDistribution` row → `DT_WeatherConfigurations` → WeatherConfig
  → LocationConfig → `DayTemperatures.PerWeatherStateRanges` (map keyed `Weather.State.<DT_WeatherTypes row>`). The
  game picks the temperature inside the range and adjusts it (time of day, weather, elevation) at run time, so the tile
  shows the range. With dynamic weather on, only the first slot's weather is known (the rest show "?").
  `acrl content --forecast` prints the data.
- Personal times: the save's local leaderboard of the Home stage (`LocalLeaderboardsData`: per variant, runs
  `[car][class][weather][time ms][penalty ms][sectors][date ticks]`), filtered by all / this car's class / this car.
  `acrl profile --times` prints them. Event runs are not in it: an event's leaderboard (Events page, trophy icon)
  shows the event's own record from its result, then the stage's Single Stage times.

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
- Modded cars: their presets ship with the car (`Data/Vehicles/<car>/DA_<car>Presets`, listed in a mod's copy of
  `DT_CarsPresets`), read from each switched-on mod the same way; the car row is matched through any container's
  `DT_Cars` (a car catalogue mod often holds the row, not the car's own mod). A stock car keeps the game's presets.
  Snow presets: in build 26756580 only the 131 Abarth and the A110 ship one (no modded car does).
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

- The launcher writes `%LOCALAPPDATA%\AcrLauncher\quicklaunch.txt` (`event=`, `car=`, `stage=`, `livery=`, `skip_splash=`,
  `quit_on_exit=`, one `opt=Target|Path|Kind|Value` per Home option, `created=` unix time). The mod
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
- Home options: after InitNewRaceEvent the mod writes each `opt=` on the live
  `RaceEventRaceSettingsSingleEventComponent` (`WeatherOptions`, `RaceOptions`, `HardCoreOptions`,
  `RacePenaltyOptions`; `FreePracticeRaceOptions` only exists on `RaceEventRaceSettingsFreePracticeComponent`);
  driving aids are written in place on `AcrPlayerProfile.PlayerData.GameOptions.DrivingAids`, then passed to
  `ServerSetDrivingAids` as a fresh table. The first version edited the `GameOptions` struct returned by
  `GetPlayerGameOptions` and sent it back with `SetPlayerGameOptions`; the game sometimes died right there
  (2026-11-19 log stops at that step), most likely UE4SS's by-value struct return pointing at freed memory. `livery=` calls `PlayerCustomizationComponent:ApplyLivery`. Not tested in game yet.
- Events (`event=<DT_FixedChallenges row>`): MainMenu `Challenges` → `FSM_Challenges` list →
  `ChallengesSubsystem:SelectFixedChallenge(id)` → `SelectChallenge` → the event's setup screen
  (`FSM_SetupRaceEventClient` RaceEventSetup; the challenge FSM never sets its `QuickStart`). Tested 2026-11-18: it
  reached that screen. The mod now waits there 2 s, applies the driving aids (the only `opt=` lines an event request
  carries), then fires `StartEvent` (the "Start Challenge" button) → TiresAllocation → StartEvent → service park.
  Not tested in game yet.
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

## Language

Settings → Language picks one of `L.Languages`: en, fr, de, es, it, pl, pt-BR, ru, ja, zh-Hans (`settings.json`
"Language", shared with ACR Table Merger; restart to apply, the
Restart button does it). `--lang <code>` sets it for one run without touching the settings (the CLI takes it too).

- The launcher's own text is written in English and looked up by that text: `L.T/L.F/L.N` in code, `{vm:T '…'}` in
  XAML (`Short=True` for a tight-space form keyed "<English> (short)"). Each language is `AcrLauncher.Core/Strings.<code>.cs`;
  `LocTests` fails when a used text is missing in any of them or a translation loses a `{n}` placeholder. French is
  reviewed; the others were machine-made from it (2026-12-04) and want a native speaker's check. `L.N` only has a
  one/other form, so Polish and Russian use count-neutral phrasing ("Mody: {0}").
- The game's own text (cars, stages, liveries, options, surfaces, location blurbs) comes from the game's translation
  (`L.GameLanguages`: en fr de es it zh-Hans; other languages keep the game's English):
  `Localization/Game/<code>/Game.locres` in `pakchunk0-Windows.pak`, which must be registered *before* `PostMount`,
  then `LoadLocalization`. String tables go through `GetLocalizedString`.
- Matching stays on English: option defaults compare the FText source (`FTextHistory` Base / StringTableEntry),
  surfaces stay row keys (Tarmac, Gravel…) and are only shown translated.
- Still English: crew countries (from the save), mod texts with no stock key, setup names written into the game.
  The launcher's French follows the game's terms (Étape, Livrée, Réglages, Aides à la conduite…).

## Public beta features (2026-12-04)

- **Beta flag**: a version with a `-` (`0.1.0-beta.1` in `Directory.Build.props`) shows a BETA chip next to the
  version and makes the update check include pre-releases. Rally weekends, Pacenotes and Devices show while
  `ShowExperimental` is on (default; Settings → Mods and beta features); `Go()` sends those pages home when it's off.
  It is saved as `ShowExperimentalPages`: the old `ShowExperimental` key (default off until 2026-12-08) is ignored, so
  every existing settings file starts with the pages shown.
- **Update check** (`Core/UpdateCheck.cs`): GitHub API `/releases?per_page=30`, 10 s timeout, User-Agent
  `AcrLauncher/<version>`. Drafts are skipped; tags not starting with a digit (`tablemerger-…`) are other tools';
  semver order with pre-releases. `CheckForUpdates` (default on) and `SkippedUpdate` in settings.
- **Report a problem** (`Core/ProblemReport.cs`): zip in `%LOCALAPPDATA%\AcrLauncher\reports` (last 10 kept) with
  `summary.txt`, the launcher's logs and reports, `settings.json`, the tail of `acr.log` (2 MB) and `UE4SS.log` (1 MB),
  the UE4SS mod list. `Anonymize` swaps the profile path for `%USERPROFILE%` and the user name for `<user>`. Opens
  `issues/new/choose` (templates in `.github/ISSUE_TEMPLATE`).
- **Sorting** (`Core/ModOrganizer.cs`): `Plan` (entries = top folders / loose sets, or the 2nd level inside a category
  folder; the launcher's own folders and `[Paks]` skipped; category = the player's override for the path, the
  pre-sort path or a member id, else the majority detected), `Apply` (both roots, skip when the target is taken,
  rollback), then `Remap` (settings: categories, `group:` fold keys, home car/stage, recent stages, car images,
  profiles) and `RemapRecords` (mod-fix and merged-table state keyed by id, so nothing is checked again). Runs in the
  view model's constructor before content opens a file, and after a category change (files released first).
  `ModTree.Build(mods, IsCategoryFolder)` shows a category folder's children as top entries.
- **Install** (`Core/ModInstaller.cs`, SharpCompress): `Plan` lists an archive without unpacking (UE4SS = the folder
  above `Scripts/main.lua` or `dlls/main.dll`; pak sets by folder, `Updates` = an installed mod with the same container
  names; liveries = folders with livery files, car = the nearest folder named like a game car folder). `Install`
  unpacks to `<game>\AcrLauncher-install` (same drive: moves are renames), refuses `../` entries, sets replaced files
  aside as `.acrl-old` and puts them back on failure. Solid archives and 7z are read with the forward reader, others
  entry by entry (`ExtractAllEntries` refuses non-solid zips).
- **Profiles** (`Core/ModProfiles.cs`): pak ids + UE4SS names; `Diff` → on/off/missing; `Apply` switches off first,
  then on, back as it was if the second step fails. The launcher's own paks and the quick-launch mod are left out.
- **Liveries** (`Core/Liveries.cs`): the game's custom liveries (`acr\Content\LiveryTemplates\README.pdf`):
  `Documents\My Games\acr\Liveries\<car>\<name>\` with `icon.png`, `body_livery_*.dds`,
  `window_livery_albedo.dds`, `livery.json`; 25 per car; folders starting with `_` are skipped (the launcher's off
  switch); new ones only picked up at game start. Car folders don't always match the template names
  (`Hyundaii20NRally2`): matching is case-blind on the game's own folders.
- **Mod check across game updates** (`Content/UsmapLayouts.cs`): for a mod found Current, the check records the
  classes its packages use and a hash of their layout in the mappings (properties, types, parents, structs and enums
  all the way down, plus the mappings' package versions). After a game update the same files whose hash is the same
  under the new mappings are carried over without being read again. Not for mods with material instances or
  blueprint classes (their layout lives in the game's packages).
- **Per-package layout record** (`Content/ModLayouts.cs`, 2026-12-08), for every other mod (fixed ones, stages):
  each package that reads exactly gets a layout set: the natives it's made of, blueprints followed down to them
  (UAssetAPI's blueprint layouts come from the blueprint packages beside it), hashed with the mappings. The game
  blueprints unpacked beside the mod are hashed byte for byte. At the next check of the same mod file only these are
  unpacked and read: material instances with their own shaders, packages that didn't read exactly, packages in a set
  whose hash changed, and (when a game blueprint changed) packages made of blueprints; the mod packages they import
  come out with them. Kept in `%LOCALAPPDATA%\AcrLauncher\fix_layouts\<id hash>.json` (a test build's in
  `<out>\layouts`). Tossa: no layout change 98 → 13 s; build 25170642 → 26756580 (4 natives changed, 14 packages
  incl. the variant maps) 98 → 53 s; same report each time.
- **Startup log** (`Core/StartupLog.cs`): `%LOCALAPPDATA%\AcrLauncher\startup.log`, each step's time since the
  process started, written once the first content read ends; part of the problem report.

## UE4SS mod keys (2026-12-09)

Probe mods (AcrProbeHub, AcrSoundMixer, AcrCarFxProbe, AcrReplayCamTool, FreeCam) carry the **AcrKeys** block (source
`EAWRC_2_ACR_Stages/eawrc-acr/ue4ss/AcrKeys/AcrKeys.lua`, pasted into each `main.lua`; `make_keys_txt.py` writes a
mod's `keys.txt` from its table for a fresh install). Each mod lists its actions in a `keys_setup(name, {{id, default
keys, description}, ...}, kind)` table and binds with `keys_bind(id, fn)`; on-screen texts use `keys_label(id)`.

- `keys.txt` (next to `Scripts/`, rewritten by the mod at every game start, read only by the launcher): `# kind: core |
  hub | yields | plain`, then `id | default keys | description`.
- `keys-user.txt` (written by the launcher, `Core/Ue4ssKeys.cs` `ModKeys.SaveUser`): `id = keys`, only the changed
  actions; no change left = file removed. The mod reads it at load; a bad name keeps that action's default.
- Keys syntax: UE4SS `Key.*` names, modifiers `CONTROL` / `SHIFT` / `ALT` joined with `+`, several keys split by `,`,
  `NONE` = unbound. `SHIFT` / `CONTROL` / `ALT` alone are bound by Windows key code (UE4SS has them only as modifiers;
  `Key.SHIFT` is nil and a nil key stops the script), alone and with that modifier held. Names checked against the Key
  table in `UE4SS.dll` (`Ue4ssKeys.Names`). UE4SS can't unbind: keys change at the next game start.
- Kinds: `core` = the hub (always on), `hub` = a probe of the hub cycle (acts only while active; publishes its keys as the
  shared variable `AcrProbeHub_Keys_<mod>`), `yields` = always on but quiet on a key the active hub probe uses (FreeCam;
  replaces its old numpad-while-ReplayCamTool rule).
- Clash check (`Ue4ssKeys.Clashes`): against the mod's own actions, the other **enabled** mods with a keys.txt, Steam's
  F12 and the quick launch restart key (when AcrQuickLaunch is on). Two hub probes, or a hub probe and a `yields` mod,
  only warn (yellow); the rest is red.
- Folders (`Ue4ssMods.SetFolder` / `ReadFolders`): `Modscrlauncher-folders.txt`, `Name = Debug/Probes` per line, launcher
  list only (UE4SS loads mods only directly in `Mods\`, so nothing moves). `Ue4ssRows` holds folder headers
  (`Ue4ssFolderRow`, fold state in settings `Expanded["ue4ss:<path>"]`, open by default) and the mods under open ones.
- App: UE4SS page, a mod with a keys.txt shows a **Keys** tag; selecting it opens `Ue4ssKeysViewModel` on the right.
  Capture runs in a tunnel KeyDown/KeyUp handler on the window (Esc cancels; a modifier pressed and released alone is
  the key itself).

## ACR Launcher Prototype (2026-12-10)

A second build of the launcher with test versions of future features. Not the experimental pages (Rally, Pacenotes,
Devices), which every build has behind Settings.

- **Build**: `dotnet build src/AcrLauncher.App -p:Flavor=Prototype` (own `bin-prototype` / `obj-prototype`, so it never
  replaces `bin\Debug`; `PROTOTYPE` constant, `Flavor.IsPrototype`). Installer:
  `tools\build-installer.ps1 -Product Prototype` → `dist\AcrLauncher-Prototype-Setup-<version>.exe`, which installs to
  `%LOCALAPPDATA%\Programs\ACR Launcher Prototype` with its own shortcuts and Windows entry (`AcrLauncherPrototype`).
  It shares the standard launcher's settings. The title bar shows PROTOTYPE, and it doesn't check for launcher updates.
  Its icon (exe, window, setup) is `Assets/app-prototype.ico`: the launcher icon with a red outline.
- **Car Tuner** (rail, between Mods manager and Pacenotes): the Car Tuner (`Cars\CarTuner`) ported to C#
  (`src/AcrLauncher.Content/Tuner`), so it runs on any PC with the game, its mappings and retoc. Python, Car Studio
  and Ollama are not used.
  - Its web page `tuner-web/index.html` is the tuner's own page, with Car Studio, picture import, Apply and Pack taken
    out.
  - Sound lab (2026-12-10, Sound tab, `Tuner/Lab`, page `tuner-web/lab.html`): port of `AC_to_ACR/sound_lab` minus the
    recorded engines and the browser audio stream. `Fmod.cs` calls the game's own `Engine/Plugins/fmod/.../fmod.dll` +
    `fmodstudio.dll` (2.03) through function pointers; banks are read from `acr/Content/FMod/Desktop` (mods install
    their car bank there). `LabCars.Build` makes the lab car from the car's data each start (lab_create + lab_physics:
    BC events/levels, the mod's own events by the `AssetGuid` of its `Events/FME_*` packages, now unpacked with the
    car; fingerprint v2), tuned or as built. Mixer control names are found in the bank's globals (acMix*, else a global
    ending like the line, e.g. acMixFocusWRC01Engine). Views/globals use the AcrSoundProbe calibration (constants in
    `LabAudio.cs`). Mixes save to `cartuner\lab\mixes`; the in-game mixer-values.txt is only read. Output goes to the PC
    speakers; the lab goes silent 2.5 s after the page stops polling (view closed, page hidden).
    `acrl tuner lab <car> [--as-built] [--seconds N] [--sound]` prints the lab car and runs it muted: Focus lap 63.2 s,
    same as the Python sim. It is shown in WebView2, using the Edge runtime that Windows ships (`Prototype/WebPageHost.cs`,
    a NativeControlHost). Every request of the page (`https://cartuner.acrlauncher/...`) is answered in-process by
    `TunerApi`; no port is opened.
  - Cars (`TunerSource`): stock cars come from the game's paks. retoc → legacy → UAssetAPI JSON, cached per build in
    `%LOCALAPPDATA%\AcrLauncher\cartuner\stock\<build>`; the first read takes about 5 s. Modded cars are read from each
    pak mod that is switched on and adds `Data/Vehicles/<Id>/DA_<Id>`. Each is unpacked from its own mod and then its
    launcher fix is laid over it (a stage with only stock + fix, which retoc reads cleanly). The cache is fingerprinted
    by mod, fix and build.
  - Tunes are saved as `%LOCALAPPDATA%\AcrLauncher\cartuner\tunes\<car>.json`, the same format as the Python tuner.
  - **Install in game** (`TunerService.Install`):
    1. Writes the tune into copies of the car's packages. As in `apply_tune`, a value the car leaves at its class
       default is copied in from a stock car that sets it.
    2. Writes only packages that read and write back byte for byte, and reads every edited value back.
    3. Packs with retoc to-zen + verify, then reads the container back through retoc.
    4. Installs it as `~mods\AcrLauncher Tunes\<car>\AcrLauncherTune-<car>_10_P` (loaded after the mod and its `_9_P`
       fix). Remove deletes that folder.

    The DT_Cars menu card is shown but not written: the merged tables pak owns it. The game's own packages are not
    written either (a car that uses a stock suspension, for example); the report lists them. A new mod, fix or game
    build marks the installed tune as stale.
  - CLI for tests: `acrl tuner cars | car <id> [stock] [--all] | setup <id> | install <id> [--pack-only] | uninstall <id> [--store <dir>]`.
    Checked 2026-12-10: the field lists match the Python tuner on 4 stock cars (465–765 fields). Pack-only tunes of the
    Focus (DA, torque curve, presets) and the Ypsilon (DA + a BC with raw exports, and a class-default value added) read
    back ok.
  - The page and the tuner's messages are in English only, like the original; the launcher strings around it are
    translated.
- **UE4SS probes** (`ue4ss/probes`, `Core/ProbeMods.cs`): AcrProbeHub, AcrCarFxProbe, AcrDamageProbe, AcrStickerProbe,
  AcrSoundMixer and FreeCam, plus a description of each (AcrQuickLaunch is described too; every build installs it).
  - At start, a probe the game doesn't have is installed switched off, under Debug/Probes.
  - Selecting a probe in the UE4SS tab shows what it does. When its script differs from the bundled copy, it offers
    "Use the copy in the launcher".
  - Only `Scripts\main.lua` (and a README) is ever written. keys.txt, keys-user.txt, hub-state.txt, mixer-values.txt and
    logs are the probe's own.
  - The bundled scripts are copies of the working probes (identical to the installed ones on 2026-12-10). When a probe
    changes, copy its main.lua again and run luacheck.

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
