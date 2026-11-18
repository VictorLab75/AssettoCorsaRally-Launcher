# ACR Launcher — roadmap

Goal: a Content Manager–style launcher for Assetto Corsa Rally: manage mods, browse content, and start a
stage straight from the launcher (car, stage, conditions) without going through the game menus.

Each milestone ends with something that can be tested on the real install before the next one starts.

## M1 — Mod manager core (current)

- Find the game (Steam registry, `libraryfolders.vdf`, `appmanifest_3917090.acf`, `ACR_GAME_DIR`), read the build id.
- Scan pak mods in `acr\Content\Paks\` & `acr\Content\Paks\~mods` and the disabled store `<game>\ACR-Disabled-Mods` (same layout).
  A mod is a folder that directly holds pak sets; a loose set at the root is its own mod.
  IoStore sets are `.pak` stub + `.utoc` + `.ucas` and always move together; incomplete sets are flagged.
- Enable / disable by moving only the pak-set files (same drive, so instant even for 10 GB `.ucas`),
  conflict pre-check, rollback on failure, refused while the game runs.
- UE4SS Lua mods: list `ue4ss\Mods`, toggle in `mods.txt`.
- CLI (`acrl`) for scripted checks + a first Avalonia window. Launch via `steam://rungameid/3917090`.

## M2 — Profiles and conflicts

- Named profiles (set of enabled pak + UE4SS mods), one-click switch.
- Read each mod's `.utoc` directory index (CUE4Parse) and show which mods override the same package,
  including the menu registry tables (`DT_Levels`, `DT_Tracks`, `DT_TracksVariants`, ...).
- Zip / folder install with a mod metadata file.

## M3 — Content browser

- Cars, stages, variants from the game's DB tables (stock paks + enabled mods), via CUE4Parse + the build's usmap.
- Thumbnails / menu art where the tables point to them. Rebuild the cache per build id.

## M4 — Registry merge

- Generate one merged registry container from all enabled mods, so mods that each add rows to the same
  tables no longer overwrite each other. (Same problem the Sando stage manager and the Copies Registry solve per project.)

## M5 — Quick launch (the hard part)

Findings so far (build 25170642):

- The main menu is a state machine, `/Game/Data/Fsm/Templates/Main/FSM_MainPCClient`. Its `MainMenu` state has a
  `QuickGoToTrack` trigger → `SetQuickStart(true)` → `SelectSingleStage` → `SetupSingleEvent`.
- `FSM_SetupRaceEventClient` state `CheckQuickStart`: with `QuickStart` true it skips `RaceEventSetup` (the setup
  screens) and goes straight to `StartEvent`.
- The event to start is described by `RaceEventConfiguration` { Type, Value = InstancedStruct of
  `RaceEventConfigurationInstanceSingleStage` (Discipline, Track, WeatherOptions, EligibleCars, ...) }.
  Saved player configurations exist (`SavedRaceEventsConfigurations`, `FsmActionRaceEventFromPlayerConfiguration`).
- There is also an `ExecuteAutoflow` state and `FsmActionAutoflow` / `FsmActionFlowExecute` actions, worth a look.

Plan: a UE4SS mod that reads a request file written by the launcher, fills the player's race configuration
(track, car, weather) and fires the `QuickGoToTrack` path. First spike: fire `QuickGoToTrack` alone from UE4SS
and see which configuration it starts.

Built 2026-11-18 (untested in game): `ue4ss/AcrQuickLaunch` + Home "Quick launch" / `acrl quick`. More findings:
- `SelectSingleStage` calls `ServerSetRaceEventConfigurationId(SingleStageRaceEventConfigurationId)`;
  `InitNewRaceEvent` = RaceEventFromPlayerConfiguration + SettingsRandomization + InitPlayerRaceConfiguration;
  `StartEvent` runs the garage autoflow `SetCompatibleCarGoingToRaceFlow`, saves the configuration, then
  `FSM.Flow.StartRaceEvent`.
- Track picker: `PlayerRaceConfigurationComponent.ServerSetTrack(GarageComponent.GetSelectedTrackVariantId)`; car:
  `PlayerProfile.SetRaceEventDefaultCar(GarageComponent.GetSelectedCarId)`. `UFsm.Trigger` / `IsValidTransition` take
  `FFsmTransition { Type (1 = State), Value }`. Every state has a hookable BP `OnEnter_<State>`.
- Function names came from a UE4SS header dump of 2026-11-07 (C:/acr_gc/work/spike/dump, read-only).
- Next: weather/time (in `FWeatherOptions` of the race configuration; no setter found yet besides lobby ones).

## Later

Settings editor (`%LOCALAPPDATA%\acr\Saved\Config\Windows`), ReShade / DLSS toggles, livery install, Linux build.
