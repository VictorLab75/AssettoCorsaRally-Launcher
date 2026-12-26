<img src="images/icon.png" width="128" alt="ACR Launcher icon"/>

# ACR Launcher

A Content Manager–style launcher for **Assetto Corsa Rally**: pick your stage, car and conditions, follow your
medals, edit your setups and manage your mods, all outside the game.

**Version 0.1.21** · Windows 10/11 (64-bit) · English, Français, Deutsch, Español, Italiano, Polski, Português (Brasil), Русский, 日本語, 简体中文

> **Download**: the installer is on the [latest release](https://github.com/VictorLab75/AssettoCorsaRally-Launcher/releases/latest). (The *Car Studio* release is an add-on the launcher downloads by itself: nothing to do with it by hand.)

![Home page](images/home.png)

> ACR Launcher is an unofficial fan tool. It is not made or supported by the game's developers or publisher.
> 
> It reads the game's own files to show its cars, stages and options. Anything it writes is listed under
> [What it changes on your PC](#what-it-changes-on-your-pc).

---

## Contents

- [Features](#features)
    - [Home](#home)
    - [Events and medals](#events-and-medals)
    - [Car setups](#car-setups)
    - [Library](#library)
    - [Mod library](#mod-library)
    - [Pak mods](#pak-mods)
    - [Install mods](#install-mods)
    - [Mod profiles](#mod-profiles)
    - [Merged tables](#merged-tables)
    - [UE4SS mods](#ue4ss-mods)
    - [Liveries](#liveries)
    - [Mod fixes](#mod-fixes)
    - [Rally weekends and time attack](#rally-weekends-and-time-attack)
    - [Pacenotes](#pacenotes)
    - [Devices and controls](#devices-and-controls)
    - [Mod presentation](#mod-presentation)
    - [Settings](#settings)
- [Install](#install)
- [First start](#first-start)
- [Update](#update)
- [Uninstall](#uninstall)
- [What it changes on your PC](#what-it-changes-on-your-pc)
- [Troubleshooting](#troubleshooting)

---

## Features

**Search everything** (the bar at the top, or **Ctrl+F**) looks through cars, stages, liveries, events, setups, mods, pages
and settings. The arrow keys and Enter open what it finds. **Esc** clears any search box.

### Home

The Home page shows the stage you're about to drive over its loading picture, with tiles for everything you can set
before the start.

- **Change stage**: the game's rally locations, side by side like the game's Rally Selection, with each rally's
country, number of stages and variants, surface and difficulty. Then the rally's stages and their variants, with
length, elevation, road width, surface and maps.

- **Weather & time of day**: start time, time acceleration, starting weather, dynamic weather, road wetness, snow level (where the game allows snow) and grip. A four-slot
forecast with the temperature range for that rally is built the way the game builds its own.

- **Driving assists** and **Race settings**: the game's own options, in the game's groups and order, with the game's
descriptions. Options the game locks on others (Hardcore mode, for example) are locked here too.
Driving assists stay as you set them in the game unless you pick one here.

- **Car**: cars by class, each with its liveries, your own installed ones included. Search them, or show one class, one
brand, the stock cars or the mods only. A car or a livery can be given a
picture of your choice (see [Your own names and pictures](#your-own-names-and-pictures)). Cars and stages can be
[favorites](#favorites).

- **Personal times**: your best runs on the stage from your save, filtered by all cars, this car's class or this car.
- **Launch** starts the game normally. **Quick launch** (experimental) starts it and goes straight into a Single Stage
with the Home car, stage and options, skipping the splash screens. See [Quick launch](#quick-launch-experimental).

<img src="images/location.png" width="49%" alt="Rally locations"/> <img src="images/weather.png" width="49%" alt="Weather and time options"/>

#### Quick launch (experimental)

Quick launch needs UE4SS in the game. The launcher installs its own small Lua mod for it (`AcrQuickLaunch`).

- The launcher leaves a one-time request file, and the mod reads it when the game starts. Without a request (a normal
**Launch**), the mod does nothing.
- **Close the game when I leave the stage** (on by default, in the Quick launch ▾ menu): in a quick-launched session,
pause → Main menu closes the game.

- If a race is in progress, the game shows its resume dialog first, and the choice is left to you.

Parts of it are still being tested in game. If something goes wrong, the last step it reached is shown when the game
closes.

### Events and medals

![Events page](images/events.png)

- Every fixed challenge in the game, in the game's groups (Locations, Cars, Rally…): car, stage, weather, start time and
the gold, silver and bronze targets.

- Your results and medals are read from your save, so you can see what's left to win at a glance.
- The trophy button shows the event's record and the stage's times. The wheel shows the driving assists Quick launch
will use.

- The ▶ button starts the game straight into that event, as far as the service park (through Quick launch, so
experimental too).

- The crew (driver and co-driver names and nationality) comes from your save.

Your save is only read, never written.

### Car setups

![Setups page](images/setups.png)

The setups you made in the game, by car (click a car to unfold its setups), with the game's own setting names, units
and help text.

- The page is laid out like the game's: the same tabs, with the car in the middle.
- **Edit** values within the car's ranges, with the arrows on each side of a value or the bar under it. Parts such as discs, calipers,
gear sets, ratios and ramps offer the choices the game gives that car. Left and right can be linked. Point at a setting to read
the game's description of it.

- **Setup for** Tarmac, Gravel or Snow picks which ranges and defaults apply.
- **Game defaults** for every stock car and surface: change a value on one and it becomes a new setup.
- **Sort** the cars with the button next to the search box: your setups first, or by manufacturer, name, favorites or class.
- **Surfaces**, **Weather** and **Tags**: click one to change it, five of each at most, like in the game.
- **Rename**, **Duplicate**, **Delete**.
- **Export** a setup to a `.acrsetup` file to share it, and **Import** one from a friend.
- Edits stay in the launcher until **Save** (or **Discard**).

Setups are written only while the game is closed, and only after the file reads back byte for byte. The first write
keeps the original as `.launcher.bak`, and every write keeps the previous file as `.launcher.prev`.

### Library

Every car and stage in the game right now, stock and modded, with the game's own pictures.

![Cars, by brand](images/brand.png)

- **Cars** in one list, by **Brand** (with the brands' logos) or by **Class** (in the game's class order).
- **Stages** grouped by stage, with length and surface.
- **Search**, and **All / Stock / Mods** filters.
- Cars and stages of mods that are switched off aren't shown. A line at the bottom counts them.

<img src="images/cars.png" width="49%" alt="Cars, one list"/> <img src="images/stages.png" width="49%" alt="Stages"/>

#### Favorites

Click the star on a car or a stage to make it a favorite. The star in the Library's bar (and at the top of Home's car and
rally pickers) shows **All**, **Favorites first** or **Favorites only**, for cars and for stages separately.

#### Your own names and pictures

![Editing a car's names and picture](images/names.png)

The pencil on a car or stage card (and on mods' stages in Home's stage picker) edits its names and its picture, in the
launcher only: the game and the mods keep theirs.

- **Cars**: name, brand and class. A brand or class can be changed for every car that has it ("WR Evo2" to
  "WRC 2002-2006"), or for one car, which moves that car to another class.
- **Liveries**: your own installed ones and those of mods, listed under the car's names. The livery's files and folder keep
  their name.
- **Stages**: name, main stage, rally and country. The flag follows when the game has that country.
- An empty box goes back to the game's name. Searches find a car or stage by either name.

- **Choose picture** sets the picture of the livery picked on the card, or of the car itself with "Game's choice".
  On a stage it sets the picture of the stage and all its variants, in every page of the launcher. The X next to it goes
  back to the game's or the mod's picture.
- In a car's livery list, the picture button of a livery (your own ones and those of mods) opens a box with its **icon** and
  its **image**: choose a file for either, or have the image rendered.
- **Render picture** makes the image on your PC, with the car and the livery you picked. Tick **With night pods** to have the
extra night lamps on the car, if it has some. It needs **Car Studio**, an
  optional download (the button is grey without it, and offers it when clicked).

Car cards show the brand's logo, and the picked livery's icon in the corner unless the card already shows a picture of that
livery (or it is the car's default one).

#### Car Studio

An optional part of the launcher that draws pictures of cars from the game's files on your PC. Download it from the grey
**Render** button or from **Settings → Car Studio** (about 250 MB): the launcher downloads and installs it by itself, and you
can uninstall it in the same place. It's kept in
`%LOCALAPPDATA%\AcrLauncher\CarStudio`; it holds no game content.

### Mod library

![Mod library page](images/library.png)

Stages, cars, liveries and other mods to install from inside the launcher. The list is read from the project's GitHub page.

- **Download** gets the mod, checks that the file is the right one, puts it in the right folder and installs it. The game must be
  closed to install.
- Search the cars and liveries by name, author or description, and narrow the liveries to one car.
- Some mods have to be fetched from their author's site: the button opens it.
- **Updates**: mods installed from here update by themselves while the game is closed. Turn it off for one mod on its line, or for
  all of them in **Settings → Mods**.
- **Ratings**: give one to five stars to a mod you've downloaded. The mod, your stars and a random number are sent, so that each
  player counts once. No name, no account.
- **Submit your mod** opens the launcher's Discord, where you can send yours for review.

### Pak mods

![Pak mods page](images/mods.png)

- Every pak mod in the game folder, sorted into **Car**, **Stage**, **Co-driver** and **Misc** from what each mod
contains. You can change a mod's category if it was guessed wrong.

- **Switch a mod on or off** with its toggle. A folder holding several mods is a group: one toggle switches all of them,
and it unfolds to show its members.

- **Search**, sizes, and an **Open folder** button.
- **Delete** a mod with the bin next to its size. The launcher asks first: the mod is deleted for good. Switch it off instead
  if you only want it out of the game. The launcher's own entries (fixes, merged tables) have no bin.
- The small arrow next to the mods button (or a right click or long press on it) goes straight to pak mods, UE4SS mods or
  liveries.
- Pick a mod to see what it adds to the game.
- **Mod check**: the dot beside a car or stage mod tells you if it has all it needs. Point at it to see the whole list, with
  what's missing.
  - **Green**: everything is there.
  - **Green with an orange outline**: the mod is fine, only optional things are missing.
  - **Red**: something the mod needs is missing.

  It looks at the menu entry, the pictures, the car's data and sound, its dust, mud, damage and rain effects, the parts that
  come off, the stage itself and its data, and clashes with your other mods. Results are remembered, and checked again
  when a mod or the game changes. It reads files only: a green dot doesn't promise that the mod drives well.

A mod that's switched off is moved to `ACR-Disabled-Mods` in the game folder, keeping its layout. Switching it on moves
it back. Only the mod's pak files move. Switching deletes nothing, nothing moves while the game is running, and a move that
fails halfway is rolled back.

**Kept sorted.** (Tracks and mods that ACR Daily installed stay directly in `~mods`, where it looks for them.) Each mod goes in the folder of its category in `~mods` (and in `ACR-Disabled-Mods` when it's off):
`Cars`, `Stages`, `Co-drivers` or `Misc`. A new mod is sorted when the launcher starts or when it's installed; changing a
mod's category moves it to the new folder. The game loads mods by the names of their files, not their folders, so
sorting changes nothing in game. Your choices (home car and stage, categories, pictures, profiles) follow the mods to
their new folders. Turn it off in **Settings → Mods**.

### Install mods

Click **Install mods…** on the mods page, or drop a `.zip`, `.7z` or `.rar` (or a folder) on the window (a big
`.7z` unpacks much faster when 7-Zip is installed on the PC). The launcher
lists what it found before anything is copied:

- **pak mods** (`.pak` / `.utoc` / `.ucas` sets) go into `~mods`, in a folder of their own, in their category's folder.
  A newer version of a mod you already have replaces it where it is, switched on or off as it was;
- **UE4SS mods** (a folder with `Scripts\main.lua` or `dlls\main.dll`) go into `ue4ss\Mods`, switched on;
- **liveries** go into the game's liveries folder for their car. The launcher finds the car in the names (the folder, the
  archive, "Skoda Fabia 2024"), else it compares the livery's picture with the game's own templates. When it isn't certain it says
  **Best guess: check the car**, and when it can't tell you pick the car.

You can rename each item or leave it out. Readme files and pictures are left out. The archive is unpacked next to the
game first, and only moved into place once all of it is out, so a broken archive changes nothing. The game must be
closed.

### Mod profiles

The **Profile** bar above the pak mods saves which pak and UE4SS mods are on now under a name. Pick a profile to see
what switching to it would change, then **Switch to it**: the mods it has are switched on, the others off, in one go.
A profile's mod that is no longer installed is listed, and the rest still switches. The launcher's own paks (merged
tables, mod fixes, pacenotes) follow your mods by themselves and are not part of profiles.

### Merged tables

Some mods ship whole copies of the game's data tables (the car list, setup presets and so on). Such a copy replaces the
whole table, so a copy made for an older version of the game can hide cars or presets an update added, and two such
mods hide each other's additions. Merging puts them back together: **every mod you switch on works alongside the
others**, and the mods themselves are left untouched.

You have nothing to do: when you click **Launch**, **Quick launch** or any other start, the launcher merges the tables
first if they need it, shows a progress bar, then starts the game. **Start the game now** skips the wait. To merge
earlier, click **Merge now** on the Mods manager page. It builds one pak of the launcher's own
(`AcrLauncher Merged Tables`):

- the current game's rows are kept;
- each mod's own additions are added on top;
- what can't be merged is listed in a report.

The pak is checked before it goes into the mods folder. It's made again after a game update, or when you switch a table
mod on or off. If it can't be made, the game isn't started and the launcher says why; start it again to play without it.

With ACR Daily installed, the stages go in a second pak (`AcrLauncherTables_998_P`) that ACR Daily adds to its own stage list.
After your mods change, the launcher has ACR Daily update that list before the game starts, which takes about a minute.

A game started from Steam itself doesn't go through the launcher: merge before that with **Merge now**.

Some stage mods bring only the stage, without the entry the game needs to list it in its menu. Merging the tables also
makes that entry, whatever the stage: its length, sectors, heights, road width and surface are measured in the stage
itself, and it's named after the mod's folder. These stages are grouped in a rally called **Mod stages**, offered in
Free Practice, with the game's neutral pictures. Tyres and weather are those of the game's closest stage on the same
surface. If the mod gets an entry of its own later, merge again and that one is used instead.

When several mods each add a rally of the same name in the same country, the merged tables keep one, with the stages of
all of them.

### UE4SS mods

![UE4SS mods page](images/ue4ss.png)

The Lua mods run by UE4SS, with a toggle each. The toggles edit UE4SS's `mods.txt`.
When ACR Daily installed UE4SS, a mod you switch on also gets an `enabled.txt`, because older versions of ACR Daily rewrite `mods.txt`.

Click a mod to put it in a folder of the list (type a name, `/` makes a sub-folder, e.g. `Camera/Replay`); folders fold
with their arrow like the pak mod groups. The folders are only in the launcher's list: UE4SS still loads every mod from
its own folder in `Mods`.

A mod marked **Keys** lets you change its keys: click it and its keys show on the right. Click a key, then press the new
one (with Ctrl, Shift or Alt if you want; Esc cancels). **+** adds a second key for the same thing, **✕** leaves it with
no key, **↺** puts the mod's own key back, and **Reset all** does that for every key of the mod. The new keys are used
from the next game start. Under each action, the launcher warns when a key is also used by another mod that is on,
by Steam (F12 takes a screenshot) or by the quick launch restart key.
Red means both would act on the same press; yellow means it's fine, because only one of them listens at a time.

### Liveries

The **Liveries** tab of the mods page lists your own liveries, car by car, from
`Documents\My Games\acr\Liveries\<car>`, the folder the game reads them from (the game makes it on its first start).

- **Switch a livery on or off**: a livery that's off stays on disk with a `_` in front of its folder name, which the
  game skips.
- The game reads at most **25 liveries per car**; the launcher won't switch on a 26th.
- **Delete** sends a livery to the Recycle Bin.
- The game only picks up new liveries when it starts, so liveries are switched on and installed with the game closed.

To make one, see the game's own `acr\Content\LiveryTemplates\README.pdf`.

### Mod fixes

A game update can change how the game reads its data, and a mod made for the version before may then crash it. When a mod you
have on hasn't been checked for this version of the game (after an update, or when you install or switch on a mod), the
launcher checks it by itself while the game is closed.

- A mod that needs it gets a small fix of its own in `~mods\AcrLauncher Mod Fixes`, loaded after the mod. The mod's own files
are never changed, and the fix goes when the mod is switched off.
- A bar shows the progress. If you click **Launch** meanwhile, the game starts when the check is done, or right away with
**Start the game now**. A report lists what was fixed and what to look at.

### Rally weekends and time attack

Started through [Quick launch](#quick-launch-experimental), so it needs UE4SS.

- **Rally weekend**: start from one of the game's rally presets, then change its stages: which one, its day, its weather and
start time, a service park before it or not. Add, remove or reorder stages and days (4 days at most). **Save as your rally** keeps it, and **Drive
this rally** starts it.
- **Time attack**: pick a stage and start it as a time attack.
- The car and the driving assists come from Home.
- **Restart key**: the game has no restart button. Pick a keyboard key here, and the launcher's UE4SS mod presses Restart in the
pause menu for you, in every session.

### Pacenotes

![Pacenotes editor](images/pacenotes.png)

Change what the co-driver says on a stage, the game's own or one from a mod you have on.

- The page starts with your notes, by rally location. Click a note to open it, right-click to rename or delete it.
- Pick a stage: its calls show in a list and on the stage map, with the scenery around the road (tick **Hide** to leave it out).
Drag the map to look around, right-drag to turn and tilt it, zoom with the wheel. Move a call along the road, change its words (those the co-driver
knows), add or delete calls.
- **Save** keeps your notes in the launcher, under a name. A stage can have several layouts; one at a time goes in the game.
- Notes saved on a full stage also go to its shorter variants driven the same way. A variant you edited by hand is left alone.
- **Copy** a layout to the other variants that use the same road in the same direction.
- **Put in game** writes the switched-on notes into a pak of their own, `~mods\AcrLauncher Pacenotes`, with the game closed.
The game's own notes are not changed: switch yours off and put in game again to get them back.
- **By voice** (optional): say a call and its words are written for you. The speech is read on your PC, nothing is sent. It needs a
speech model, downloaded only when you press **Download**.

### Devices and controls

See what your wheel, pedals and gamepad do.

- Every axis and button moves live on the page, with the game action it's bound to.
- The game's bindings and wheel settings are shown, read from its save. They are changed in the game.
- **Control profiles**: save a copy of the game's bindings and input presets under a name, and put it back later, to go from a
wheel to a gamepad for example. The game must be closed. The files a profile replaces are kept beside it
(`.launcher-before-restore`, and your very first ones as `.launcher-original`).
- **Restart button**: pick a wheel button that restarts the stage (also in Settings → Extras).

### Mod presentation

For people who make mods (experimental). Everything that makes a stage or a car mod look finished in the game's menus, in
one project: a folder in `Documents\ACR Launcher\Mod presentations`.

![Mod presentation](images/presentation.png)

- **Stage data, map and elevation**: make the stage as a route in Google Maps, Mapy, Apple Maps, OpenStreetMap or Bing and
paste its link (a GPX, KML or GeoJSON file, two coordinates or a stage mod you have work too). The launcher finds the
road and fills in the length, heights, surface, places and start position, draws the map and the elevation graph of each
variant in the game's style. The target buttons set a variant's start and finish with a click on the map. Maps hardly ever
tell a road's width: the launcher guesses it from the kind of road (shown with ≈), a stage mod gives the measured one.
- **Description**: tick what one sees along the road and press *Write a description*: a text in the manner of the game's
own, another one at each press. Or copy a prompt for an AI assistant.
- **Rally plate, gantry, stickers, livery icon**: open the template in your image program and save your picture in the
project's folder. It shows where the game puts it, with checks of its size and transparency. The gantry and
both stickers can be made from the plate, in the layout of the game's own ones and with the plate's two main colours.
- **A plate drawn for the stage**: the launcher offers designs that go with the stage's country, landscape, heights and
bends. It says only Rally and the name. Change its words and colours, put a picture of yours on it, or ask for another version. *Validate this plate*
saves it and makes the gantry and both stickers from it; those you made yourself are kept.

![A rally plate drawn for the stage](images/plate.png)

- **Menu photos**: a UE4SS mod takes each picture in Photo Mode at its exact size. Not tried in the game in this form yet.
- **Export all** writes every picture under its name for Unreal, and a data sheet with the values of the game's tables.

rally-maps.com doesn't let other programs read its maps: open its page, make the same route in Google Maps or Mapy, and
paste that link.

### Settings

![Settings page](images/settings.png)

The page has a box for each subject. Point at a setting to read more about it.

#### Launcher

- **Language**: English, Français, Deutsch, Español, Italiano, Polski, Português (Brasil), Русский, 日本語, 简体中文. The game itself is translated in English, French, German, Spanish, Italian and
Simplified Chinese; in Polish, Portuguese, Russian and Japanese its names stay in English. The game's names (cars,
rallies, options, liveries) come from the game's own
translation.

- **Use the game's font**: shows the launcher in the font of the game's menus.

- **Updates**: at start the launcher asks GitHub whether a newer version is out, and shows a banner and a blinking button at the bottom left if so (**See the
new version** opens the release page; **Not now** skips that version). Nothing is downloaded. Turn the check off here,
or **Check now**. A beta version also hears of newer betas; a release version only of releases.

- **Car Studio**: download or uninstall the optional tool that renders pictures of your cars and liveries.

- **Show experimental features**: the [Mod presentation](#mod-presentation) page, built but not yet tried enough in the
game. Off by default.

#### Mods

- **Keep pak mods sorted** into folders (see [Pak mods](#pak-mods)).

- **Update mods by themselves**: the mods the launcher installed itself, while the game is closed.

- **Extras**: small add-ons for the game that come with the launcher, each with its own switch (all off at first). They
need UE4SS, don't show in your mods lists, and apply from the next game start:
  - **Skip the title screens**: the logos and "press any key" are passed by themselves.
  - **Free camera**: in Photo Mode the free camera flies anywhere, as fast as you want. It stays off while the FreeCam mod
is on.
  - **Livery pictures in the game's menus**: car select and the race setup screen show each car in the livery you picked for
it, with the pictures you rendered or chose on the Cars page. A livery without a picture shows the car's: the one you made for it, or the game's.
  - **Restart stage button**: a wheel button that restarts the stage (keep the launcher open). Its keyboard key is on the
Rally page.

#### Game

- **Game path**: where the game is and its build.

- **Game display**: resolution, window mode, frame limit, V-sync and HDR, written to the game's `GameUserSettings.ini`
while the game is closed. Graphics quality stays in the game's own menu.

- **Reading cars and stages**: the mappings file and the Oodle runtime the launcher needs (see [First start](#first-start)).
Both are normally found by themselves.

- **Make mappings**: after a game update, makes a new mappings file. ACR starts briefly (about a minute), is read from
the outside without changing anything, and closes again. The launcher can do this by itself when the game closes after
an update, after a 20-second countdown you can stop.

#### Help and feedback

**Report a problem** opens a box to write what happened. **Send the report** sends it to the launcher's team with the
launcher's logs and settings, the end of the game's and UE4SS's logs, what Windows noted about their crashes, and your
mod lists, with your Windows user name taken out. You get a number to quote. **Make a zip instead** shows the same files
as a zip in Explorer and opens a new issue on GitHub to attach it to. Nothing is sent by itself. When the launcher closed
by itself, it offers a report at the next start. Links to the project page and to Discussions
(questions and ideas).

## Install

1. Download **`AcrLauncher-Setup-0.1.21.exe`** from the [latest release](https://github.com/VictorLab75/AssettoCorsaRally-Launcher/releases/latest). A `.sha256` file comes with it: you can check
   the download with `Get-FileHash AcrLauncher-Setup-0.1.21.exe` in PowerShell.
2. Run it. The installer isn't code-signed yet, so Windows SmartScreen may warn on the first run: click
   **More info**, then **Run anyway**. If Windows 11's Smart App Control is on, it can block the launcher completely: the
   installer tells you, and Windows has no exception for a single app.
3. Answer the installer's questions:
    - **Install?** It shows the folder: `%LOCALAPPDATA%\Programs\ACR Launcher`.
    - **Desktop shortcut?** A Start menu shortcut is always added.
    - **Start it now?**

The installer needs no admin rights and installs for your Windows user only. Everything the launcher needs is
included, so you don't have to install .NET or anything else.

**Requirements:** Windows 10 or 11 (64-bit) and Assetto Corsa Rally on Steam. The game is found through your Steam
libraries.

## First start

To show the game's cars, stages and options, the launcher reads the game's files. It needs two things, and finds both
by itself in most cases:

| What | Why | Where it comes from |
| --- | --- | --- |
| **Mappings** (`.usmap`) for your game build | describes the layout of the game's data | found on your PC, or made by **Settings → Make mappings** |
| **Oodle runtime** | the game's files are compressed with Oodle | found in your other Steam games or FModel's folder; otherwise click **Download Oodle** |

- **No mappings for this build?** The launcher offers to make them: ACR starts for about a minute and closes again.
Don't play in the meantime.

- **No Oodle on your PC?** The library and Settings show a **Download Oodle** button. It fetches
`oodle-data-shared.dll` from the OodleUE project on GitHub (the one FModel uses) and keeps it in the launcher's
folder. Nothing is downloaded unless you click it.

Switching mods on and off, the game display settings and launching the game work without either of them. The pages
that show the game's content, the setup editor and the table merge wait for them.

## Update

The launcher tells you when a new version is out (see [Settings](#settings)). Run the newer
`AcrLauncher-Setup-<version>.exe` over the old install (close the launcher first; the installer asks if
it's still open). It replaces the launcher's files and removes the ones the new version no longer has. Your settings,
setups, mods and the game are kept.

## Uninstall

- **Windows Settings → Apps → Installed apps → ACR Launcher → Uninstall**, or
- run `uninstall.cmd` in the install folder.

It asks first, then removes the shortcuts, the installed-apps entry, the install folder and Car Studio if you downloaded it. These are kept:

- your launcher settings: delete `%APPDATA%\AcrLauncher` to remove them;
- the picture cache, the speech models, your pacenotes, control profiles and pictures: delete `%LOCALAPPDATA%\AcrLauncher`;
- the game and its mods, with what the launcher put there: the `AcrLauncher …` folders in `~mods` (merged tables, mod fixes,
  pacenotes) and its UE4SS mods.

> Mods that are switched off stay in `<game folder>\ACR-Disabled-Mods`. Switch them back on before uninstalling if you
> want them in the game.

## What it changes on your PC

| Where | What | When |
| --- | --- | --- |
| `%LOCALAPPDATA%\Programs\ACR Launcher` | the launcher | install / update |
| `%APPDATA%\AcrLauncher\settings.json` | your launcher choices | when you change one |
| `%LOCALAPPDATA%\AcrLauncher` | picture cache, mappings and Oodle copies, logs, your own car and stage pictures, your pacenotes, control profiles, speech models (only if you download one) | as needed |
| `%LOCALAPPDATA%\AcrLauncher\CarStudio` | Car Studio | only if you download it |
| `<game>\acr\Content\Paks\~mods` ↔ `<game>\ACR-Disabled-Mods` | mods moved when you switch them on or off | on your click, game closed |
| `<game>\acr\Content\Paks\~mods\AcrLauncher Merged Tables`, and `AcrLauncherTables_998_P` with ACR Daily | the merged tables pak | when you start the game from the launcher and it's needed, or on **Merge now**, game closed |
| `<game>\acr\Content\Paks\~mods\AcrLauncher Mod Fixes` | a small fix beside each mod an update of the game broke (see [Mod fixes](#mod-fixes)) | by itself, game closed |
| `<game>\acr\Content\Paks\~mods\AcrLauncher Pacenotes` | your pacenotes | on **Put in game**, game closed |
| `%LOCALAPPDATA%\acr\Saved\SaveGames` (`EnhancedInputUserSettings.sav`, `InputPreset*.sav`) | the game's bindings, from a control profile (the files before are kept) | when you restore a profile, game closed |
| `CarSetupsDataSaveSlot.sav` (the game's setups) | your setup edits (`.launcher.bak` / `.launcher.prev` kept) | on **Save**, game closed |
| `GameUserSettings.ini` (the game's display settings) | resolution, window, frame limit, V-sync, HDR (`.launcher.bak` kept) | on **Save**, game closed |
| `<game>\…\ue4ss\Mods` | UE4SS `mods.txt` toggles; the `AcrQuickLaunch` mod; the `AcrLauncherExtras` mod (Settings, Extras); the `StageMenuShots` mod (Mod presentation, menu photos); UE4SS mods you install; a mod's `keys-user.txt` (keys you changed); `acrlauncher-folders.txt` (the list's folders) | on your click / Quick launch |
| `Documents\ACR Launcher\Mod presentations` | your mod presentation projects and their exports | when you make one |
| `<game>\acr\Content\Paks\~mods\Cars`, `Stages`, `Co-drivers`, `Misc` | pak mods sorted by category (same in `ACR-Disabled-Mods`) | at start and on install, game closed (can be turned off) |
| `<game>\AcrLauncher-install` | archives unpacked while installing, removed after | on **Install** |
| `Documents\My Games\acr\Liveries` | liveries installed, switched on/off (`_` prefix) or sent to the Recycle Bin | on your click, game closed |
| `%LOCALAPPDATA%\AcrLauncher\reports` | problem-report zips (the last 10) | on **Report a problem** |

Your game progress (`PlayerDataSaveSlot.sav`) is only read, with one exception: if the car you last selected in the game comes from a mod that is gone, the launcher selects a stock car in its place, as the menu could otherwise be empty or crash. It keeps the save it replaces next to it (`.lastcar.bak`, `.lastcar.prev`).

## Troubleshooting

- **"Cars and stages can't be read yet"**: open **Settings → Reading cars and stages** and read the status line. It
says whether the mappings or Oodle are missing. Use **Make mappings** or **Download Oodle** accordingly.

- **After a game update the cars are missing**: the game build changed and needs new mappings. Accept the offer, or
use **Settings → Make mappings**.

- **"Windows didn't let the launcher read the game"** (older versions: *access denied, 0x80070005*): Steam or the game
probably runs as administrator. Start Steam normally, or click **Try as administrator**.

- **"Tables not merged, so the game wasn't started"**: the message says why. Start the game again to play without the merge.
- **A mod won't switch on or off**: close the game first; files can't be moved while it runs.
- **Anything else**: **Settings → Help and feedback → Report a problem**, then **Send the report**.
- **Quick launch stopped halfway**: the launcher shows the last step it reached when the game closes. Use **Launch**
meanwhile.

Third-party components and their licences are listed in `THIRD_PARTY_NOTICES.txt` in the install folder, with licence texts in its
`licenses` folder.

Brand logos for brands the game has none for are from [Simple Icons](https://simpleicons.org) (CC0); the
logos are trademarks of their owners.