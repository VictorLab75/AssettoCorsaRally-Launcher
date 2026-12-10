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
- Weather/time, race settings and driving aids: built 2026-11-18 (Home pop-ups -> `opt=` lines, written by the mod
  on `RaceEventRaceSettingsSingleEventComponent` and the player's game options), plus `livery=` and `event=`
  (events quick launch). Untested in game. Next: test them; add starting wetness / snow once the mod has logged
  their slider ranges.

## M6 - Home revamp (built 2026-11-18)

Tiles over the stage's loading picture: rally location (main stages, then variants with length, elevation, width,
sectors, difficulty, map), car picker by class with a livery menu, weather & time, personal times (the save's local
leaderboard), driving assists, race settings. Events page: Quick launch per event.
Second pass (same day): locations first (rally picture, logo, flag), option pages in the game's groups with headings
and arrows, event rows with trophy (event record + stage times) and assists icons, event quick launch presses
"Start Challenge" itself. Untested in game: the Start Challenge step, the options, the livery.

## M7 - Game modes, pacenotes, devices (built 2026-11-21)

- **Rally page:** rally weekends from the game's presets (DT_RallyWeekendCalendarPreset), edited or your own (days,
  stages, service park, weather, start time; kept in settings), and time attack. Both start through the quick launch
  mod (`mode=rally|timeattack`, `rally_preset=`, `rstage=` lines). The mod swaps the preset in
  `SelectRallyWeekendCalendarPreset` and builds a custom calendar after `LoadRaceEventRallyWeekendCalendar`
  (`AddDefaultedRallyWeekendSubEvent`). Restart key: `restart.txt`; the mod walks Pause → Restart → Confirm (or
  presses Restart on the results / start screen). Untested in game.
- **Pacenotes page:** variant → GameplayActors data layer → level cells → `PacenoteSetupActor.PacenoteTable` and the
  direction's `CenterSpline` (Hermite-sampled road line, cached per build in `cache\pacenotes`). Calls list, stage
  map zoomed on the picked call (drag along the road), word palette (DT_PacenoteTokens_EA). Your notes:
  `pacenotes\<table>.json`. "Put in game" builds `~mods\AcrLauncher Pacenotes\AcrLauncherPacenotes_9_P` (same table
  path, rows replaced, retoc verify + read-back). Checked by reading the built pak back; not yet heard in game.
  No audio preview.
- **Voice pacenotes (built 2026-11-21):** "Say a call" panel. Whisper (Whisper.net 1.9.1 / whisper.cpp, CPU, English)
  with a model the user downloads from the panel: tiny / base / small `.en-q5_1` from huggingface.co/ggerganov/whisper.cpp,
  sizes and SHA-256 fixed in `WhisperModels`, resumable `.part`, deleted on a checksum mismatch, kept in
  `%LOCALAPPDATA%\AcrLauncher\whisper`. Microphone through winmm waveIn (16 kHz mono, no library). While listening, the
  clip so far is read again every 0.6 s (~0.4 s per pass on base), so the words show as they are said; the final read
  happens on Stop (or Ctrl+Space). `PacenoteVoice` turns the text into game words: each row's spoken form comes from its
  name (Left3 → "left three", LeftHP → "left hairpin", Dist150 → "one hundred (and) fifty"; Events / Pauses / Numbers
  left out); every part of what was said becomes the closest game word, a far-off one shown orange with what was heard.
  Then "Use on the picked call" or "Add as a new call". Checked with Windows text-to-speech clips through the real app
  (`ACRL_VOICE_WAV` test switch) and `acrl voice-wav`; not yet with a real microphone. Installer: +~2 MB (win-x64 natives).
- **Devices page:**
  - HID controllers live (hid.dll; axes and buttons in descriptor order, each shown with what the game binds there).
  - Read-only: the current profile's bindings (EnhancedInputUserSettings.sav) and the wheel settings (PlayerData
    DISettings).
  - Control profiles: whole-file copies of the input saves, never the player save.
  - A wheel button for restart: the launcher writes `restart.flag` while the game runs.
  - Not yet checked with the wheel plugged in: whether the HID order matches the game's AxisN / ButtonN numbers.
- Next: editing bindings and wheel settings (needs the save writers and the numbering check above).

## M8 - Public beta (built 2026-12-04)

- Beta flag (BETA chip, pre-release updates for betas), experimental pages (shown by default, can be hidden).
- Update check against GitHub Releases; Report a problem (anonymized zip + new issue); issue templates, Discussions.
- Source-available licence.
- Install by dropping a `.zip` / `.7z` / `.rar` (pak mods, UE4SS mods, liveries); mod profiles; pak mods kept sorted
  into Cars / Stages / Co-drivers / Misc folders.
- Liveries tab: the game's custom liveries per car, on/off, 25 per car.
- Mod check carried over a game update when the mod's classes are laid out the same.
- JSON by generated code (no trim warnings); ReadyToRun start; startup log.
- 10 languages: the game's six plus Polish, Brazilian Portuguese, Russian and Japanese (machine-made, to be checked).

## Later

Settings editor (`%LOCALAPPDATA%\acr\Saved\Config\Windows`), ReShade / DLSS toggles, Linux build.
