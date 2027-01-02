# ACR Launcher: developer notes

How the launcher is built and how each part works. For players: [the user guide](README.md). Plan and findings: [ROADMAP.md](ROADMAP.md).

## Layout

| Project | What |
|---|---|
| `src/AcrLauncher.Core` | game detection, pak mods (scan / enable / disable), UE4SS mods |
| `src/AcrLauncher.Cli` | `acrl` — the same operations from a terminal, for checks and scripts |
| `src/AcrLauncher.Content` | reads the game's and mods' packages (CUE4Parse, UAssetAPI, retoc): cars, stages, pictures, options, table merge, mod check, pacenotes |
| `src/AcrLauncher.CarStudio` | finds and runs Car Studio, exports a car for it |
| `src/AcrLauncher.App` | Avalonia desktop window (`AcrLauncher.exe`) |
| `src/AcrLauncher.Setup` | the installer around a packed app (`tools\build-installer.ps1`) |
| `tests/AcrLauncher.Core.Tests` | xUnit tests on throwaway folders (never the real install) |

The window (`AcrLauncher.App`): `MainWindow.axaml` is the frame (rail, title bar, search, boxes over every page), `Pages/` has one
file per page (`Page` is their base class, bound to `MainViewModel`), `Styles/` the icons, the templates several pages share and
the control styles. A `LazyPage` in the window builds its page the first time it is shown.

`Directory.Build.targets` leaves SixLabors.ImageSharp out: CUE4Parse-Conversion brings 3.1.12, which has known vulnerabilities, and
only its landscape export (unused here) calls it. The fixed version, 3.2.1, doesn't build without a Six Labors licence key.

## Build and test

```powershell
dotnet build
dotnet test
src\AcrLauncher.Cli\bin\Debug\net10.0\acrl.exe info
src\AcrLauncher.App\bin\Debug\net10.0\AcrLauncher.exe
```

Both take `--game <install folder>`; otherwise `ACR_GAME_DIR`, then the folder chosen in Settings (`GameDir`, kept only
when Steam doesn't lead to it; `GameLocator.FromPicked` accepts a folder inside or above the game), then the Steam libraries.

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
(licences as each NuGet package declares them, plus retoc, acr-mappings, Simple Icons, whisper.cpp / ggml, Inter, .NET; the
licence files the packages carry go into `licenses\<package>`), packed by `tools\pack` into one solid
tar compressed with Brotli (quality 11, 16 MB window; built into .NET, so the setup needs no other decompressor) and
embedded in `src\AcrLauncher.Setup` (one exe, trimmed single-file). The setup installs per user, no admin rights:
`%LOCALAPPDATA%\Programs\ACR Launcher`, Start menu shortcut, desktop shortcut if wanted, an entry in Windows'
installed apps (Uninstall runs `uninstall.cmd`: shortcuts, entry and folder; settings, game, mods, the picture cache and
speech models are kept, and it says so). Whisper.net's packages copy the speech library of every system: the script keeps
`runtimes\win-x64` only (the four DLLs Windows loads) and drops the macOS Metal shader. An
update replaces the files the previous install listed (`installed-files.txt`) and leaves files added since; the new files are
unpacked beside first and moved in all together, or the version before is put back (`Setup/FileSwap.cs`). Switches
for tests: `/dir <folder> /quiet /noshortcuts /noregistry /nolaunch`. A launcher open from the same folder is closed as by its X;
after 15 s the setup asks (it is never killed). `/update` is the launcher's own update: no questions, and it opens the launcher again. Not code-signed: Windows SmartScreen warns on
first run ("More info" → "Run anyway"). Smart App Control (some Windows 11 PCs) can block it outright, with no exception per
app: trimming and ReadyToRun rewrite Microsoft's own .NET files, which lose their signature, and ours have none. The setup
says so before installing, and again at the end when the installed launcher couldn't run (`Setup/SmartAppControl.cs`, in
Windows' language; `/sac 1 /lang <Windows language id>` shows it on any PC). Only signing every shipped file would fix it. Oodle is not bundled (it isn't ours to ship): the launcher looks for one in the
player's other Steam games (e.g. DiRT Rally 2.0 ships `oo2core_9_win64.dll`) and FModel; if none is found, Settings and
the library show a Download Oodle button (see below).

## Linux

Released with every Windows version, from the same sources: `python tools/build_linux.py` after the installer. What to respect in
new code, and the two helper programs it needs: [LINUX.md](LINUX.md), "For developers".

## Car Studio (optional download)

Not in the standard installer: `Core/CarStudioPackage.cs` downloads one file from the launcher's GitHub releases and unpacks it
to `%LOCALAPPDATA%\AcrLauncher\CarStudio`.

- `CarStudioPackage.Current.cs` names the file (`CarStudio-<Id>.tar.br`, the same tar + Brotli as the installer), its size,
  SHA-256 and unpacked size.
- Published: `carstudio-1` (2026-12-15). Upload a new one to a release tagged `carstudio-<Id>`, **not** marked as latest (the update check skips tags that aren't versions).
  Never replace a published file: older launchers check its checksum. A new runtime gets a new Id, and the launcher then shows
  "Update Car Studio".
- The download resumes, is checked, and is unpacked beside the final folder before it takes its place. Uninstalling the
  launcher removes it too.
- `AcrLauncher.CarStudio/StudioRunner` finds and runs the studio (beside the launcher → `ACRL_CARSTUDIO` → downloaded).
- `App/CarStudioViewModel` is the download box and the Settings box. Render buttons have the class `render`, and `missing`
  (grey, still clickable) without a studio.

## Pak mods

- Deleting (`ModStore.Delete`): the mod's pak-set files, for good, then the folders this empties. Every file is renamed to
  `.deleting` first, so a file in use stops it before anything is gone. Other files in the folder stay and are reported.
  `ModStore.IsLaunchers` mods (fixes, merged tables, pacenotes, tunes) have no bin.
- UE4SS mods (`Ue4ssMods.Delete`): the whole folder, moved out of `Mods` first (same reason), then its lines in `mods.txt` and
  `acrlauncher-folders.txt`. No bin on `AcrQuickLaunch`, on ACR Daily's mod while it is installed.

- Enabled: anything in `acr\Content\Paks\~mods`, plus non-stock containers in `acr\Content\Paks\` itself
  (stock = `pakchunkN[optional]-Windows.*` and `global.*`, never listed or moved).
- Disabled: `<game>\ACR-Disabled-Mods`, same relative layout; Paks-root mods go under `ACR-Disabled-Mods\[Paks]\`.
  A mod has the same id in both places (`Cars`, `Repacked/Turini Copy (extracted)`, `[Paks]/zz_Foo_P`).
- Only the pak-set files (`.pak` `.utoc` `.ucas` `.sig`) move; other files in a mod folder stay put.
- Refused while the game runs; all targets are checked first; a failed move is rolled back.
- Each pak set is a mod. A folder holding 2+ mods is a group (one checkbox for all, foldable, members indented);
  a folder with one set shows as that mod under the folder name.

## Mod requirements check (2026-12-17)

The dot beside a car or stage mod in the mod manager (`Content/ModChecks.cs`, `ModRowItem.CheckLines`; `acrl content --checks`
lists them all): green when everything is met, green with an orange outline when only optional points are missing, red when a main
requirement is, its list on hover. Other mods have none.

- **When**: at the end of each content read, from what it already holds (rows, container file lists), plus a few name lists per
  mod car (about 1 ms each) and the containers' import lists. No picture, mesh or level is opened.
- **Remembered** (`Content/ModCheckCache.cs`, `%LOCALAPPDATA%\AcrLauncher\cache\mod-checks.json`): run again only when a mod's files or
  switch, the game build, the mappings, the banks, the language or the launcher changed (0.9 s → 0.02 s for 54 mods).
- **Stage, main**: files, menu entry, level, location and country, rally plate, five menu pictures, stage data, description.
  The game's blanks (`T_EmptyTexture`, `T_DefaultBackground`, `T_RallyPlateGeneric`) count as missing.
- **Car, main**: files, menu entry, blueprint, FMOD banks (the `/Game/Banks/` names in the blueprint that aren't the game's must be
  a `.bank` under `acr\Content\FMod` or in a mod's `.pak`), four menu pictures, liveries.
- **Car, optional** (an orange dot when missing, never red): dust / mud / damage maps of its own, windscreen droplet sockets and the
  `Windows` slot, a `_DetachableParts` list, an own `SK_ColliderSkin`, livery pictures, year and brand logo.
- **Car, optional, what it borrows**: default setups (`DT_Cars.SetupPresets` → `DT_CarsPresets`), gear sets (`DT_GearsSets` rows its
  `DA_` names), wipers, driver pose, dashboard: own, another car's, or none.
- **Stage, optional**, from the import lists of the level and its `_Generated_` cells: pacenote tables (own, or a stock stage's of the
  same name), start / finish triggers, `RaceSector` / `RespawnPlanes` (native classes: searched in the first 2 MB of the cells that
  hold the route, where the name list is), `BC_WeatherActor` and a known weather row, `BakedData` and `BP_CollisionInspector`.
  Not told: whether the ground has the UE collision knocked props need (its meshes would have to be read).
- **Any mod, optional**: the update check's verdict for this build (left out when it wasn't checked), files also in another switched-on
  mod with another size (tables, `FMBL_BankLookup` and the containers of one mod folder excepted), textures of 8K or more.
- **Cost**: about 0.7 s for 48 mods, most of it opening containers the read itself doesn't need (`ACRL_TIMING=1` prints it).
- **Split mods**: a mod is checked with the ones that are on (registry paks, separate tables); one that is off, with all of them. Its own menu entries count; another mod's only for a level or car without one.

## Merged tables (mods that ship game tables)

Some mods ship whole copies of stock data tables (`DT_*`, `FMBL_*`: DT_Cars, DT_CarsPresets, DT_AvailableCars,
FMBL_BankLookup…). A copy replaces the whole table, so a copy made for an older game hides what an update added or
renamed (seen after build 26756580: the Delta S4s missing, setup presets renamed `X` → `XPresets`), and two such mods
hide each other's rows. The launcher merges them into one pak of its own.

- **When.** A switched-on mod ships a stock table and the merged pak is missing, made for another build (the game was updated), or
  made from other mods (one switched on, off or changed). Checked at start, after every mod toggle and when the game closes.
- **By itself at a start** (2026-12-17; `MainViewModel.WaitForTables`, `TablesViewModel.MergeBeforeStart`): every start merges first
  when needed and goes on by itself. A merge that fails holds that start and says why; the next one goes without (tried once per
  state and session). Stop is "Start the game now". The mods pages tell of the merge to come and offer "Merge now".
- **The merge** (or `acrl tables merge [--out <dir>]`; `acrl tables` lists the mods and the state). Per table:
  the current game's rows; each mod's own rows added (with the imports and sub-objects they point at, e.g. FMBL's
  per-bank tables), a later-loading mod's row replacing an earlier one's (the stages the
  earlier one listed are kept: Camiers and Frencq both ship a rally `CoteOpale` with only their own stage, 2026-12-15), and rallies mods add
  under one name with different rows joined into the last loaded one (`SameRallies`: `CoteOpale` + `Touquet`); a mod row equal to a game row under another
  name (a renamed leftover) dropped; a mod's own version of a game row ignored (listed in the report); tables UAssetAPI
  can't read row by row (DT_RaceEventConfigurations, DT_RaceEventTypes) kept as in the game (the mod's change listed as lost).
- **Output**: `~mods\AcrLauncher Merged Tables\AcrLauncherTables_9_P.*` (no `zz_`: the order comes from `_9_P`). The `_9_P` name gives pak order 1003
  (UE: `_P` +100, `_n_P` +100×(n+1)), above ordinary `_P` mods (103), so it loads after them and wins. When a
  table mod's name gives it the same or a higher order (`zzz_…_100_P`), the pak takes the next number instead
  (`AcrLauncherTables_101_P`, `TableMods.StemAfter`): until 2026-12-15 such mods' copies hid the merged tables in game.
- **Beside ACR Daily** (2026-12-25/26, `TableMods.Sharing`; agreed with its author): ACR Daily (from 0.2.31.6, known by its
  `%APPDATA%\ACR Daily\app.json`, `AcrDaily.Find`; an older one is treated as before) makes its own stage list
  (`zz_acrdaily_stagelist_999_P`) and car list (`zz_acrdaily_carlist_9000_P`). The merged stage tables (the ones its list is made
  of, `AcrDaily.IsStageTable`) go in `~mods\AcrLauncherTables_998_P`, under its list, which reads them as one more set; the
  stages directly in `~mods` are left to it. The other tables stay in the folder above, under its car list. Its lists and ACR
  Remixer's tables are never read nor counted for the pak number. A stage mod that itself loads at `_998_P` or higher: one
  pak over them all. Before a start, when a pak changed since its last answer, `ACR-Daily.exe --rebuild-lists` makes its lists
  again (`DailyLists`); when it can't and no list is left, the tables are merged again with every stage (`Sharing.Split`).
  Its last answer is in `acr_daily_lists.txt` beside the merge's state. Not on Linux.
  `acrl tables merge --out <dir> --acr-daily` builds the shared tables as a test.
- **Stages without a menu entry** (2026-12-15): a switched-on mod with a level no `DT_Levels` (the game's or a mod's)
  lists gets its rows made by the merge (`StageEntries`, from what `StageLevels` reads): DT_Levels, DT_Tracks,
  DT_TracksVariants (one per route), DT_DataLayers if the level has layers, and one shared location `AcrLauncherModStages`.
  Routes: the GameConfigurator's configurations whose layers hold a `SplinesActor`, or the persistent level's one (no
  layers: `DataLayers.Common` empty). Length = first to last `RaceSector` along the centre spline, sectors = gates − 1,
  surface = the baked collision's physical material under the line (a line with ground under less than 4/5 of it is
  dropped). Checked against the game's 11 stages. Tyres, weather, wear and AI data: the stock variant on that surface
  closest in latitude. Neutral: pictures, country, difficulty 0; `RaceEventTypes` FreePractice only. The state keeps the
  mods looked at (`Levels`) and the entries made (`Stages`, variant row → mod id), which is how the library lists them
  under the stage's own mod.
- **Safety**: refused while the game runs (a `--out` test build may run with it); work in `<game>\AcrLauncher-work`
  (a test build's: `<out>\work` on the game's drive; hard links to the containers, deleted afterwards); the pak is built, `retoc verify`-ed and read back (row counts) before anything goes into `~mods`.
  Where the game's drive can't hard-link (exFAT, FAT32) those are copies, 24 GB: `WorkCopies` makes each once a run and moves it
  from one mod's folder to the next (mod check and merge; the pacenotes build still copies them twice).
  State `%LOCALAPPDATA%\AcrLauncher\tables_merge.json`, report `tables_merge_report.txt` next to it ("Open the report").
- **Tools**: bundled `tools\retoc\retoc.exe` (v0.1.5, zen ↔ legacy) and UAssetAPI 1.1.0 (rows ↔ JSON through the build's
  usmap). A mod's tables are read with the game's containers and the other switched-on mods staged next to it (those
  shipping the same tables left out, and those packed in another container format, `IoStoreToc.OtherFormat`: retoc opens no
  folder with two formats; those whose file list misses a package too, `IoStoreToc.Unlisted`: retoc stops there whatever it
  is asked for, "has no path name entry"; mod check and pacenotes do the same), otherwise retoc can't name what its rows import ("UnknownExport"); rows that still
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

## Events and medals

- Events page (`acrl events [--all]`): the game's fixed challenges from `Challenges/DT_FixedChallenges*`
  (groups, categories, car, stage, weather, start time, medal times or positions), with the player's results from
  `%LOCALAPPDATA%\acr\Saved\SaveGames\PlayerDataSaveSlot.sav`. The save is only read (shared with the game): each
  result is `[id][medal u8: 1 gold, 2 silver, 3 bronze]["/Script/acr"][RaceEventChallengeResultDataTime|Position
  {Value}][date ticks]`. It is read again when the page opens and when ACR closes. The play button on an event
  starts the game straight into it, through to the service park (see Quick launch); the trophy shows its record and
  the stage's times, the wheel the driving assists that quick launch sets for it.
- Crew (`acrl profile`): driver and co-driver names and nationality from the same save.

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
  with arrows. The game also locks some options on others (`Configuration.ConditionalConfigurations`), and so does the
  launcher: `Content/OptionLocks.cs` reads the required and locked values from the package bytes (they are property bags
  CUE4Parse skips), and an option whose requirements all hold is locked at its locked value. Each option starts at the
  game's default: the weather ones from the default Single Stage (`DT_RaceEventConfigurations` row
  `DefaultSingleStage`, `WeatherOptions`). Race settings have no table, so the mod reads their class
  defaults in game (`Default__RaceEventRaceSettingsSingleEventComponent`) for the request's `ask=Target|Path|Kind` lines and writes
  `%LOCALAPPDATA%\AcrLauncher\gamedefaults.txt` (`Target|Path|Value`); until then those rows offer "Game setting"
  (leave the game's value alone). Changed values are stored (`QuickOptions`); Quick launch sends every value shown.
  Driving aids are the player's own choice for every race: they start at "Game setting" (`GameOptionDef.IsPlayerChoice`), only
  the ones picked in the launcher are sent, and the mod passes the profile's own to the race (`ServerSetDrivingAids`) either way.
  Until 0.1.20 they started at the game's defaults, so each quick launch put the gearbox back to automatic.
- Starting road wetness and snow level (`OptionKind.Percent`, sent as 0–1; range = the class defaults of
  `SettingDiscreteValueProviderFloatRange`, 0–1 by 0.01). Wetness has a minimum per starting weather
  (`DA_OptionHandlersConfigurationDataAsset` → `OptionHandlerStartingTrackWetness.PerWeatherTypeMin`: light rain 20 %, rain and
  storm 25 %). Snow needs `bSnowAllowed` on the rally's LocationConfig (all but Greece): where it is off, the snow row and the
  three snow weathers are not offered and the snow level is sent as 0.
- The weather and options are read right after the cars and stages, before any picture (the pictures held the reader for
  2.6 s on a first start, 5.7 s on one core); a quick launch pressed earlier waits (`WaitForOptions`). Before 2026-12-17 it
  started without any option and the game kept its last Single Stage's weather.
- Race settings defaults: the game's menus on a fresh Single Stage (in-game screenshots,
  2026-11-18), kept in `GameOptionDefs.MenuDefaults` by option key and value label; the mod's class-default read
  (`gamedefaults.txt`) is only used where that table has nothing. Free Drive (`FreePracticeRaceOptions.bFreeDrive`)
  is left out (2026-12-27): only a free practice has it, and a quick launch starts a Single Stage, where it did nothing.
- Your own stage pictures: the same edit box on a stage (`MakeStagePicture`, key `stage:<track row>@<mod id>` in `CarImages`:
  one for all variants of the main stage from the same mod). Shown on the cards, Home's backdrop, the picker's tiles and
  variant page; a rally without a picture of its own, and the launcher's "Mod stages", takes the first one (`LocationTile.OwnPicture`).
- Your own car pictures (launcher only, the game's files are untouched): the edit box of a car card (pencil, Home's car picker
  and the Library) has "Choose picture" for the picked livery, or for the car with "Game's choice" (`PictureField`, `ContentViewModel.MakePicture`);
  in the livery menu every non-stock livery (a mod's or the player's) has a button that opens a box (`LiveryPictures`) with its icon
  (`liveryicon:` key of `CarImages`) and its picture. The menu's rows always show the icon. "Render picture"
  (`PictureRender` → `MainViewModel.RenderCarAsync` → `StudioRunner.PictureAsync`: Car Studio's 3/4 view, about 15 s on a fast PC, assigned when done; a player's livery
  is drawn from its DDS files through the car's `DA_<Car>_UserLivery`). Those instances' own base and clear coat values are
  the car's defaults and stay unless `livery.json` gives others; a missing roughness / metallic / coat mask file leaves the
  game's `T_UserLiveryDBG_*` stand-in (0 / 0 / full coat), never the standard livery's texture or the master's white default.
  One value is not the game's: a default base coat more metallic than 0.1 is drawn at 0.1 (`CarExport.StudioBaseMetallic`,
  not on rims, not when `livery.json` sets it), because metal paint goes nearly black in the dark studio.
  The livery is read on UV2 in every studio master (paint, grille, carbon). The file is copied to `%LOCALAPPDATA%\AcrLauncher\custom_images`
  and `settings.json` `CarImages` maps `car:<row>@<mod>` / `livery:<row>@<mod>/<livery row>` to the copy. The picked
  livery's picture comes first, then the car's own, then the game's or the mod's.
  `acrl content --liveries` marks the non-stock ones.
  Library car cards share the picker's edit and livery buttons (`CarButtons` template, `ContentCard.Tile`).
- Library: only content that is in the game now (cars/stages of switched-off mods are left out and counted at the
  bottom). Cars: one list, by brand (`DT_Manufacturers` names) or by class (in `DT_CarsClasses` order); saved as
  `LibraryCarGroups`. Brand headings show the game's logo (`DT_Manufacturers.Logo` → `DT_Textures`); brands it has none
  for (Toyota, Mitsubishi, Porsche, Ford, BMW, Renault, Opel, SEAT, MG) use bundled Simple Icons SVGs (CC0,
  `src/AcrLauncher.App/Assets/BrandLogos`), drawn in white. The launcher's merged tables pak is never read as a content mod (its rows are the other mods').
- The user's own names (launcher only, `Core/NameEdits.cs`, `Content/NamedContent.cs`, `App/NameEditor.cs`): `settings.json`
  `Names`, keyed on table rows, not on the mod: `car:`, `brand:`, `class:` (every car of it), `car-brand:`, `car-class:` (one car,
  over the shared one), `livery:<car>/<livery>` (those the game doesn't ship; the id sent to the game stays), `stage:`, `track:`, `rally:`, `country:` (the rally's row, or the track's without one).
  `ContentViewModel.ApplyNames` writes them on the cards; `ContentCard.GameCar` / `GameStage` keep the game's. Saving
  raises `NamesChanged` (same cards, no new read), not `Loaded`. A changed country takes its flag from
  `ContentCatalog.CountryFlags`. Never match anything to the game on a card's names, only on rows.
- Car cards: `ContentCard.Logo` (`BrandLogo`: the brand of the shown name first, then the brand the car had),
  `CarTile.LiveryIcon` (only when the picked livery isn't the car's default one, `IsDefaultLivery`, and has no picture of the user's).
- Favorites: `FavoriteCars` / `FavoriteStages` (rows) and `FavoriteFilter` / `FavoriteStageFilter` ("First", "Only", none) in
  the settings; `FavoriteView` for each kind, used by the Library and Home's pickers. The location picker is made again after a
  change, but not while a stage's page is open (`_locationsStale`). Setups sort: `SetupsSort`.
- The player's liveries (`Core/Liveries.cs`) are in the cards' livery menus as `usergen_<folder name>`, the id the game's
  save uses (`Liveries.RowPrefix`); read again when Home or the Library opens. `livery=usergen_…` not tested in game yet.
- Small windows (`MainWindow.FitWindow`): pages are laid out for 1280×800 at least; under that the whole page is scaled down
  (`Scaler`), title bar height excepted.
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
  range, snapped to the step), and the game's default for the picked surface next to it. Parts with a
  single choice (discs, calipers, pads…) are always listed, as in the game.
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
- Quick start goes CheckQuickStart → StartEvent; the menu's Start goes RaceEventSetup → TiresAllocation → StartEvent. The
  skipped step left the tyres allotted for the last stage. Since 2026-12-24 the mod calls
  `RaceEventUtils.AutoSetTiresAllocationForLocalPlayerParticipant` once stage, car and options are set (log lines `tyres (…)`);
  snow tyres in Sweden confirmed in game 2026-12-24.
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
- Settings check: after the quick start the mod reads the race settings again every second until the menu is gone, writes
  what changed again (3 times at most) and logs `NOT SET Target.Path` for what isn't in place; the launcher shows those when
  the game closes (`QuickLaunch.NotSet`). Not tested in game yet.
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
"Language"; restart to apply, the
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

## Settings file

`%APPDATA%\AcrLauncher\settings.json` (`LauncherSettings`) is written to a `.tmp`
and renamed. `settings.json.prev` is the last good copy: the file from the save before. A start that finds `settings.json`
damaged keeps it as `.bad` and reads `.prev`; without that one it starts on the defaults and says so. A file that can't be
opened (antivirus, sync tool) is tried again for a second, then the launcher runs on defaults and saves nothing.

## Memory (2026-12-17)

- **Mod check** (`Content/MemoryCap.cs`): while it runs the process is capped at 12 GB, or 3/4 of the PC's memory if that is less
  (4 GB at least). A package read with the wrong layout takes a count from the wrong bytes and asks for arrays of tens of GB:
  31 GB for one stage mod, and the launcher peaked at 99 GB on a PC that had it to give. Under the cap such an array is
  refused at once, which is the same answer: that layout doesn't read the package. `MemoryCap.Workers` sets how many
  packages are read side by side (one per 6 GB of the cap).
- **Mappings**: one usmap for the game and every open mod (`ContentReader`); each had its own before, about 25 MB each.
- **Pictures**: one decoded at a time per 6 GB of memory, 4 at most (`ContentReader.Decoding`): a stage backdrop is 200 MB
  while it's made, and the pages ask for all of theirs at once the first time.
  A texture is decoded and written in strips under 85 KB (`Png.Write` with a strip): all of them the first time peak at 1.5 GB
  instead of 3 GB, with the same pixels.
- **Out of sight**: when the game starts, or another window is used for two minutes (`ContentViewModel.GiveBackUnseen`), the pages not
  on screen and the game's file index are let go and the heap is compacted; a page takes 0.1 to 0.25 s to be built again.
  `System.GC.ConserveMemory=5` keeps the heap from holding holes. About 290 MB is .NET, Skia and the graphics driver.
  Measured with 54 mods: 389 MB idle on Home (406 before), 678 MB after every page (731), 583 MB once out of sight.
- **Mods' containers** are closed after a load (`ContentReader.CloseMods`) and opened again when one is needed.

## Public beta features (2026-12-04)

- **Beta flag**: a version with a `-` (`0.1.0-beta.1` in `Directory.Build.props`) shows a BETA chip next to the
  version and makes the update check include pre-releases. Since 0.1.20 Rally weekends, Pacenotes and Devices always
  show; only Mod presentation waits for `ShowExperimental` (off by default; Settings → Launcher), and `Go()` sends it home
  when it's off. It is saved as `ShowExperimentalFeatures`: the older `ShowExperimental` and `ShowExperimentalPages` keys
  are ignored, so every existing settings file starts with it off.
- **Update check** (`Core/UpdateCheck.cs`): GitHub API `/releases?per_page=30`, 10 s timeout, User-Agent
  `AcrLauncher/<version>`. Drafts are skipped; tags not starting with a digit (`tablemerger-…`) are other tools';
  semver order with pre-releases. `CheckForUpdates` (default on) and `SkippedUpdate` in settings.
- **Updating from within** (`Core/LauncherUpdate.cs`, `UpdateViewModel`): Get the update downloads the release's
  `AcrLauncher-Setup-<v>.exe` (Linux: `AcrLauncher-Linux-<v>.tar.gz`) to `%LOCALAPPDATA%\AcrLauncher\update`, checked against
  the SHA-256 GitHub lists for the file (`digest`). Then, once the mods folder is free and with the usual question about edits
  not saved: Windows runs the setup with `/update /dir <folder>`, Linux unpacks over the folder. The release's page opens
  instead when the release lacks the file, or the launcher wasn't installed (no `installed-files.txt` / `README-Linux.md`) or
  can't write to its folder. To try it: a Debug build in a folder with an `installed-files.txt`, `ACRL_UPDATE_FEED` = a JSON
  file like GitHub's answer whose downloads are on `http://127.0.0.1:<port>`, `ACRL_UPDATE_ARGS` = `/noregistry /noshortcuts /noue4ss`.
- **Report a problem** (`Core/ProblemReport.cs`): zip in `%LOCALAPPDATA%\AcrLauncher\reports` (last 10 kept) with
  `summary.txt`, the launcher's logs and reports, `settings.json`, the tail of `acr.log` (2 MB) and `UE4SS.log` (1 MB),
  the UE4SS mod list. `Anonymize` swaps the profile path for `%USERPROFILE%` and the user name for `<user>`. Also
  `windows/crashes.txt`: what Windows logged about the launcher's and the game's crashes (`CrashWatch.WindowsEvents`).
  `game/crashes.txt`: the game's own notes on its crashes of the last 7 days (`GameCrashes.Read`): the last one with its
  graphics card, driver and call stack, the others a line each. Named fields only, never the account or PC ids.
  `SendAsync` posts the zip to the launcher's server (`/v1/report`), which hands it to a private Discord channel; **Make a
  zip instead** opens `issues/new/choose` (templates in `.github/ISSUE_TEMPLATE`). In Debug builds `ACRL_REPORT_SERVER`
  names another server.
- **Last car** (`Core/LastCar.cs`): each time the cars are read (launcher opened, mods changed) and before every start, a last selected car that is neither stock nor from a switched-on mod
  is replaced by the i20 N Rally2 in `PlayerDataSaveSlot.sav` (an unknown car empties the game's menu background and can
  crash it). The menu shows another record: the car with the newest date in the save's "last used" list (seen in game
  2026-12-26), so the new car gets the newest date there too, and is added when it was never driven. When only one of the two
  is gone, the other one's car is kept. Nothing else but the sizes changes; a save laid out differently is left alone. Backups:
  `.lastcar.bak` (the first one) and `.lastcar.prev`. `acrl last-car [row]` shows or sets it. A mod removed
  by hand and the game then started from Steam, the launcher not opened in between, is the one case it can't see.
- **One launcher at a time** (`Core/SingleInstance.cs`): a named mutex, and a pipe the next one uses to bring the open
  window to the front before it closes. Release and Debug builds count apart. One that doesn't answer for
  10 s is frozen: the next one opens all the same. Debug builds: `--another` opens a second one.
- **After a crash** (`Core/CrashWatch.cs`): a file per running launcher in `%LOCALAPPDATA%\AcrLauncher\running`, removed on
  a normal close. One left behind (same exe and version, PC not restarted since) makes the next start offer a report, and
  the cars and stages load only once that box is closed.
- **Actions log** (`Core/ActionLog.cs`, `App/ActionWatch.cs`): `%LOCALAPPDATA%\AcrLauncher\actions.log`, one line written at
  once for each page, click, status message, job (start and end), picture made and error, with the memory in use, and when
  the window stops answering. Never typed text. 512 KB at most (the last half stays); the session before is
  `actions.previous.log`, the last crashed one `actions.crashed.log`. All three go in the problem report. New long or
  native work: wrap it in `ActionLog.During`.
- **Oodle** (`Content/OodleProbe.cs`): each runtime found is tried in a second process (`--try-oodle`) before the launcher
  loads it: one from another game can crash the process.
  The one Download Oodle fetches too: OodleUE builds it for AVX2 only (0xC000001D on an older processor).
- **Sorting** (`Core/ModOrganizer.cs`): `Plan` (entries = top folders / loose sets, or the 2nd level inside a category
  folder; the launcher's own folders and `[Paks]` skipped; category = the player's override for the path, the
  pre-sort path or a member id, else the majority detected), `Apply` (both roots, skip when the target is taken,
  rollback), then `Remap` (settings: categories, `group:` fold keys, home car/stage, recent stages, car images,
  profiles) and `RemapRecords` (mod-fix and merged-table state keyed by id, so nothing is checked again). Runs in the
  view model's constructor before content opens a file, and after a category change (files released first).
  `ModTree.Build(mods, IsCategoryFolder)` shows a category folder's children as top entries.
- **Install** (`Core/ModInstaller.cs`, SharpCompress): `Plan` lists an archive without unpacking (UE4SS = the folder
  above `Scripts/main.lua` or `dlls/main.dll`; pak sets by folder, `Updates` = an installed mod with the same container
  names; liveries = folders with livery files, car = the nearest folder named like a game car folder, else see **Livery's car** below; sound banks = the
  `.bank` files under any `FMod/Desktop` folder, into the game's `acr\Content\FMod\Desktop` with their subfolders: one
  already there as it is is left, one that differs is replaced when it is a mod's and refused when it is the game's own. Mods put banks in the
  game's folders too (`EngExh/General`), so `Core/GameBanks.cs` tells them apart by the game's list of its loose files
  (`Manifest_NonUFSFiles_Win64.txt`: every stock bank, no mod's); when the list is missing or names no bank in that top folder,
  nothing in `StockBankFolders` is replaced). What an install left out stays on screen over every page until dismissed
  (`MainViewModel.LeftOutText`), quiet Mod library installs included. Banks stay when their mod is deleted. A loose container
  file brings the others of its set from its folder, and a set without its `.utoc` or `.ucas` is refused. In an update each
  set of the archive goes to the folder of its own installed copy, on or off. `Install`
  unpacks to `<game>\AcrLauncher-install` (same drive: moves are renames) and refuses `../` entries. Files first arrive beside
  their place as `.acrl-new`, then are swapped in by renames: the old ones go aside as `.acrl-old` and come back on failure.
  A swap cut short (launcher killed, PC off), banks included, is put back at the next install (`RestoreInterrupted`). A .7z is unpacked by the PC's 7-Zip when it is installed
  (`SevenZip`: all cores, 10 to 20 times faster), else, or if that fails, by SharpCompress, whose 64 MB dictionary limit is
  raised (7-Zip Ultra is just over it). Solid archives and 7z are read with the forward reader, others
  entry by entry (`ExtractAllEntries` refuses non-solid zips).
- **Livery's car**, when no folder in the archive (nor the dropped folder or the two above it) is called like a car's:
  `Core/LiveryCars.cs` reads it in the names, nearest first (livery folder → archive), against the words of each car's folder
  name and title. Model words (fabia, s4, 206) with the brand or of 4+ letters are sure; the brand alone, a tie settled by common
  words (Evo 2, WRC), or another class in the name (a "Yaris Rally1" when only the Rally2 is there) is a guess
  (`InstallItem.CarGuessed`, "Best guess: check the car" under the box). What isn't sure goes to `Content/LiveryMatch.cs`: the
  body picture against the game's `LiveryTemplates\<car>\<car>_Body.png` wireframes. Panels = what the wireframe closes off from
  the picture's border; for each color change of the livery, the distance to the nearest panel border and the angle to it
  give log-odds (`Weights`, learned on 33 liveries: 14 of players', 19 stock ones; each car's own left out when it was tested:
  26 of 30 first, no wrong one ahead by more than 0.015, `Gap` = 0.02). Modded cars have no template: names only. `LiveryCarTests.Real_liveries_…` runs it on real files (`ACRL_LIVERIES`, `ACRL_GAME`). Stickers-only
  liveries usually stay unsure. A quiet install (Mod library) opens the review for a guess. Solid archives over 400 MB aren't looked into.
- **Profiles** (`Core/ModProfiles.cs`): pak ids + UE4SS names; `Diff` → on/off/missing; `Apply` switches off first,
  then on, back as it was if the second step fails. The launcher's own paks and the quick-launch mod are left out.
- **A library livery that was deleted** (`Core/LibraryLiveries.cs`): cars and stages are installed as long as one of their paks is
  there; a livery has none, so its folders ("car/name") are kept in the settings (`CatalogLiveries`), read from the downloaded
  file. None of them left: not installed, Download is back and no automatic update brings it in again. One switched off counts as there.
- **A livery's icon** (`Core/LiveryShine.cs`, `App/LiveryIconFile.cs`): a livery that comes through the Mod library gets the
  shine of the game's own icons on its `icon.png` when it isn't there yet. What the player drops on the launcher stays as it is.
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
- **Quick scan** (`Content/QuickScan.cs`, 2026-12-15), before anything is unpacked: the mappings of this build and every
  older one known are compared (names laid out differently, and what holds them), and the package headers in the
  containers say which classes each package is made of. A package of unchanged classes only, without material
  instances, isn't unpacked or read; one whose changed classes are told by its objects is read in part (only those
  objects parsed, the rest kept as bytes), and first with the older layouts: when none reads it there's nothing to bring
  up, so its write-back proof is skipped. Needs Oodle; without it, or with `ACRL_FULLCHECK=1`, everything is read as
  before. A check that used it keeps no layout record (the classes weren't all read): the next update scans again.
  Tossa 4 min 35 s → 18-30 s, same 16 packages rewritten byte for byte; same for the Yaris Rally2 LF and Ypsilon
  (made for 25170642). What's left on a big stage is its maps with `DMSplineComponent`s.
- A mod's date says nothing about the build it was cooked against, so newer mods are checked too (Tossa of 2026-12-08:
  16 material instances with another build's shaders). Once per mod file and build: results are keyed on the mod's
  path, and `ModFixes.Find` takes the one of the same file under another folder (moved or renamed by hand).
- **Startup log** (`Core/StartupLog.cs`): `%LOCALAPPDATA%\AcrLauncher\startup.log`, each step's time since the
  process started, written once the first content read ends; part of the problem report.

## Extras, search, names (2026-12-16)

- **Extras** (`Core/Extras.cs`, `App/ExtrasViewModel.cs`, `ue4ss/AcrLauncherExtras`): one bundled UE4SS mod for skip titles
  and the free camera. `Extras.Apply` runs at each refresh: installs/updates the mod when something is on, writes `extras.txt`
  (read at game start) and switches mods.txt. Kept out of `Ue4ssMods.List` by `NotMods`. The free camera is left out while the
  player's own FreeCam mod is on. Keys go through AcrKeys; `keys.txt` is bundled so they show before the first game start.
- **Restart wheel button**: `RestartButtonViewModel` (Settings, Extras); controllers are read only while picking, `RestartWatcher`
  does the rest.
- **Livery pictures in the menus** (public since 0.1.20): `pictures_apply` in the mod's `main.lua` swaps `CarImage` on
  `WB_CarButton_C` (car select) and `WB_HubCarButton_C` (the race setup car tile of every mode and lobby). It only searches
  while the menus' `FSM_MainPCClient_C` is there. `Extras.PicturesOf`: the profile holds no livery for a car whose livery was
  never changed (`*default`), and a picture made for the car itself (`*car`) stands in for liveries without one. Cars
  sharing one stock picture (X7R1 Pumas) are told apart by the button's id or name.
- **Search**: `Core/TextSearch.cs` (every word, no case or accents) behind all the search boxes; `App/GlobalSearchViewModel.cs`
  for the bar, its sources in `MainViewModel.SearchSources`. A search box gets Esc by the class `search`.
- **Car titles**: `NamedContent.FullName` puts the brand in front unless the name has it.
- **Night pods**: `CarExport.Options.NightPods` also takes the hidden `*AuxLights*` components.

## Mod presentation (2026-12-16)

- `Core/MapLinks.cs` reads route links and files without the network; `Core/MapServices.cs` follows short links (redirects
  only) and asks for the road (Valhalla), place names (Nominatim, 1 request/s) and heights (Terrarium tiles). Other
  servers: `map-services.txt` next to settings.json, lines `routing = `, `places = `, `heights = `. These are public
  servers with fair-use rules: requests go out only when the user presses Read the road. Keep `MapServices.Credit` shown.
- rally-maps.com: robots.txt and a bot check shut programs out. Never scrape it.
- `Core/Presentation.cs`: the project (`project.json`), variants, data sheet, description, map and graph geometry.
  `Content/StageRoads.cs` fills a project from a stage mod's level. `App/PresentationDrawing.cs` draws,
  `App/PresentationView*.cs/.axaml` is the page.
- `presentation/` holds the templates: to replace one, keep its file name and size (`gantry_template.psd/.png`,
  `plate_template`, `sticker_round_template`, `sticker_wide_template`, `livery_icon_template`). `gantry_view.bin.gz` is
  the gantry's front view (texture position and light per pixel). `gantry_colours.png`: where `PresentationDrawing.Gantry`
  paints (red = fabric, green = second colour), the band layout all the game's gantries share. The gantry, plate and
  livery icon templates are the user's own; the gantry one is a blank made over the game's texture, and the plate's PSD
  holds the game's generic plate as its bottom layer: settle that before they are published.
- Rally plates: `Core/PlateRules.cs` (what is known of a stage, which designs and colours go with it, by country and
  region) and `App/PlateMaker.cs` (the drawings, SkiaSharp, one `Draw…` per design, 483 x 219 units at any scale). A new
  design: an entry in `PlateRules.Designs`, its score in `DesignsFor`, a `Draw…` method and its name in the language
  files. Designs must differ in composition, lettering and edge, not only in colour, and hold no artwork of a game.
  `PlateMakerViewModel` only previews; *Validate* writes plate.png + plate_large.png, then `PresentationViewModel.MakeAll`
  makes the gantry and the stickers, but never over a picture that isn't in the project's `Made` list.
- `presentation/fonts/`: the plates' lettering, with its licences and SOURCE.txt. A script a font lacks (Japanese…) is
  drawn with one of Windows' own.
- `Core/StageText.cs` writes the descriptions: only what the line, heights, surface and ticked landscapes show. The
  width guess is `RoadFinder.GuessWidth` (from Valhalla's `road_class`). The map arrow aims at the middle of the first
  kilometre (`StageDrawing.Ahead`). `PresentationGuide` = the explanations that open over the page.
- `ue4ss/StageMenuShots`: the photo mod; `PresentationKit.InstallPhotoMod` writes its `shots.txt`. Not game-tested.

## UE4SS mod keys (2026-12-09)

A UE4SS mod whose keys can be changed in the launcher carries the **AcrKeys** block in its `main.lua` (for one to copy:
`ue4ss/AcrLauncherExtras/Scripts/main.lua`). Each mod lists its actions in a `keys_setup(name, {{id, default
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
- Wheel buttons (2026-12-28): a mod whose keys.txt has `# wheel: yes` (`keys_setup(..., kind, true)`; YarisRally1Dash) also takes
  `GenericUSBController_Button12_044F_B66E`, the game's own key name (HID button number, `HidController.Id`), no modifiers. The
  mod reads them itself (`keys_wheel(id)` + `PlayerController:IsInputKeyDown`); UE4SS can't bind them. While a row waits, the
  panel listens to the keyboard and every plugged wheel (`HidInput`, Xbox pads left out: the game names those `Gamepad_*`).
  Any other mod never gets such a name. Linux: no wheel input in the launcher yet, keys only.
- Clash check (`Ue4ssKeys.Clashes`): against the mod's own actions, the other **enabled** mods with a keys.txt, Steam's
  F12 and the quick launch restart key (when AcrQuickLaunch is on). Two hub probes, or a hub probe and a `yields` mod,
  only warn (yellow); the rest is red.
- Folders (`Ue4ssMods.SetFolder` / `ReadFolders`): `Mods\acrlauncher-folders.txt`, `Name = Debug/Probes` per line, launcher
  list only (UE4SS loads mods only directly in `Mods\`, so nothing moves). `Ue4ssRows` holds folder headers
  (`Ue4ssFolderRow`, fold state in settings `Expanded["ue4ss:<path>"]`, open by default) and the mods under open ones.
- App: UE4SS page, a mod with a keys.txt shows a **Keys** tag; selecting it opens `Ue4ssKeysViewModel` on the right.
  Capture runs in a tunnel KeyDown/KeyUp handler on the window (Esc cancels; a modifier pressed and released alone is
  the key itself).

## Setups page layout, pacenotes of shorter variants (2026-12-22)

- Setups tabs (`SetupsViewModel.Layout`, `SetupTab`) follow the game's own setup screen: same order, boxes and car picture (from
  above or from the side). `SetupsPage.PlaceAbout` puts the description at the right from 1000 px, else in a strip below.
  Surfaces, weather and tags (`SetupMark`): 5 of each at most, the game's limit.
  The look is the game's too: tab strip, see-through boxes titled below with a red frame under the mouse, `< value >` over a thin bar
  (`SetupBar`, `SetupRow.Less`/`More`, styles in `Controls.axaml`), the car blurred behind (`CarBlur`). While no setting is pointed at,
  the right shows the tab's own text from DA_CarSetupDefinition GroupTypes.Description (`SetupLabels.GroupTexts`).
- `PacenoteVariants.FullOf`: `...Cut1Forward`, `...Short2Reverse` belong to `...FullForward`, `...FullReverse`. Saving a full
  version copies its layout to them (`ApplyToParts`, geometry by `PacenoteCopy.Apply`) under the same name. `PacenoteEdit.Own` =
  saved by hand on a variant: never written over, and listed. `PacenoteEdit.Full` = what it was copied from. Files older than
  these flags are copied to `pacenotes\backup` before they are written over the first time. Switch, Rename and DeleteWithParts
  take the copies along.
- Start page (no stage open): `Board` = one `PacenoteBoardTile` per location that has notes, one unfolded at a time (`BoardOpen`).
  Pictures are the stage picker's, read once the page has been shown (`ShowBoard`). Notes of stages that are not loaded go under "Other".
  A click on a note opens it, a right click opens its menu (`BoardNote`); beside an open stage the click opens the menu (`NoteItem`).
- `PacenoteCopy.Apply`: a target keeps its own start, Finish and Stop calls (from the game's notes), and nothing lands past its Finish.
  `ByWords` matches the game's notes of both stages by their words (each match checked on the road) and moves every call by what
  the matching game calls differ by; `ByRoad` (projection) is for stages whose words differ. `acrl pacenotes-copy <stage>` = dry run.

## Pacenotes: modded stages and the map's scenery (2026-12-21)

- **Pacenotes pak name** (`PacenoteEdits.Stem`, `AcrLauncherPacenotes_999_P`): a modded stage keeps its notes in its own pak,
  some with a number in the name (`semetin_30_P`), so ours loads after every mod. "_9_P" up to 0.1.22 (GitHub issue 11).
- **Modded stages** are read the way the game loads them: the stock containers plus every switched-on mod holding a level or
  stage tables (the launcher's merged tables too), the mods sharing their folders, and the fixes, in one provider, the last
  loaded winning (`OpenStagePaks`, `StageMods` in `PacenoteReader.cs`). Split mods (Créquy: 17 paks, Frencq-Widehem, Tossa)
  and stages with made menu rows (Cicekly, Elva, Ruidecanyes) open. A mod's level may have no data layers: its main map and
  layer-less cells are searched too. What is kept of a mod's stage is stamped with all those mods (`ModStamp`).
- `PakHandles` pads a `.ucas` to whole 16-byte blocks: some mods' files end inside the last one, and CUE4Parse then can't
  read the last package (Créquy's pacenotes cell).
- **Scenery** (`SceneryReader.cs`, `StageScenery.cs`): read once per level in the background, all variants share it, kept
  in `%LOCALAPPDATA%\AcrLauncher\cache\scenery\<build>\<level>_<stock|mod-stamp>.scenery` (2 to 5 MB; older stamps of
  the same level are deleted). Objects (trees by trunk, buildings, fences, cars, big unknown objects as grey blocks) come
  from mesh names and bounds within 400 m of every route of the level; HLOD and grass are skipped. The ground is the
  level's ground meshes painted from above (hillshade + kind; road kind from the baked collision's surface) in tiles of
  0.25 / 1 / 4 m per pixel. Trees over the road, and buildings or blocks the road runs through, are drawn faint. Objects of
  other variants' GameplayActors/RallyProps layers are hidden. 10 to 30 s the first time (about 1 GB more memory meanwhile,
  given back after); the calls can be edited meanwhile. `acrl scenery <variant> [dir]` makes one and prints its counts.
- Map: `StageMapScenery.cs` draws the ground pictures (perspective matrices when tilted, cut between 0.3 and 9 camera
  distances) and the objects (flat from above; tilted standing up, far first). The Hide tick next to Scenery (`PacenotesScenery`,
  on by default) turns it off. The road line takes the scenery's surface under it: gravel brown, tarmac grey.
- Chicane bales (`SM_ChicaneBale*`) and start/finish gantries are kinds of their own (file "ACRSCN4"); the game keeps
  them in each variant's own layers, so the map shows the picked variant's only, and the same spot in two variants is
  kept once per variant. A gantry blueprint (`/Gantries/` class) gives its root beam only, its mesh taken from the
  blueprint's template chain when the level doesn't repeat it (Wales); the legs its construction script adds are left
  out. Drawn flat as an outlined box, tilted as two posts and the beam at its top.
- The stage picker lists variants in the game's order (as the home page), not by name.
- Camera (2026-12-21, replaces "Road ahead"): left-drag pans, right-drag orbits (sideways turns, up/down tilts, 0 to
  80°, never under the ground), the wheel zooms; Top view sets the tilt back to 0, Whole stage fits from above. Turn and
  tilt live in `PacenoteMapState.Heading`/`Pitch` and stay when another call or stage is picked.
- Speed: ground meshes are read once (only when painted, several at a time), big maps are scanned in pieces side by
  side, the baked collision is read while the ground is painted, both finenesses are painted on two threads; output is
  byte-identical (Mikolajki 25.7 → 14 s, Turini 23.7 → 14 s, Tossa 25.8 → 21 s). A read once started finishes and is
  kept even if another stage is picked meanwhile; one level is read at a time. `acrl scenery <variant> --fresh` ignores
  the kept file.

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
