<p align="center"><img src="docs/images/icon.png" width="112" alt="ACR Launcher icon"></p>

<p align="center"><b>Released December 2026</b></p>

<h1 align="center">ACR Launcher</h1>

<p align="center">
Launcher and mod manager for <b>Assetto Corsa Rally</b>.<br>
Pick your stage, car and weather, chase medals, tune your setups and manage your mods, all before the game starts.
</p>

<p align="center"><b>Version 0.1.1</b> · Windows 10/11 (64-bit) · 10 languages</p>

<p align="center"><a href="https://github.com/VictorLab75/AssettoCorsaRally-Launcher/releases/latest"><b>⬇ Download ACR Launcher 0.1.1</b></a></p>

<p align="center">
<a href="https://discord.gg/EdbkwwVtxc" title="Join the Discord"><img src="docs/images/social-discord.svg" width="36" height="36" alt="Join the Discord"></a>&nbsp;&nbsp;
<a href="https://www.youtube.com/@ACRLauncher" title="YouTube channel"><img src="docs/images/social-youtube.svg" width="36" height="36" alt="YouTube channel"></a>&nbsp;&nbsp;
<a href="https://www.instagram.com/acrlauncher/" title="Instagram"><img src="docs/images/social-instagram.svg" width="36" height="36" alt="Instagram"></a>&nbsp;&nbsp;
<a href="https://www.patreon.com/ACRLauncher" title="Support on Patreon"><img src="docs/images/social-patreon.svg" width="36" height="36" alt="Support on Patreon"></a>
</p>

![Home page](docs/images/home.png)

> Unofficial fan tool, not made or supported by the game's developers or publisher.

## At a glance

- **Plan your run**: rally, stage, car, livery, weather (road wetness and snow level included), assists and race settings,
  straight from the game's own data.
- **Quick launch** *(experimental)*: the game starts and drops you into that stage, no menus.
- **Events and medals**: every challenge in the game, with what you've won and what's left.
- **Search everything**: one search box (**Ctrl+F**) for cars, stages, liveries, events, setups, mods and settings.
- **Car setups**: edit, copy, share and import setups, within each car's real limits.
- **Library**: every car and stage in the game, stock and modded, with pictures. Star your favorites, and give cars,
  stages and liveries your own names and pictures.
- **Car pictures** *(optional)*: render any car in any of its liveries, right on your PC, with **Car Studio**,
  with or without the night lamps.
- **All your mods together**: car and stage mods that would hide each other are merged, so every one of them shows
  up in the game. It happens by itself when you start the game from the launcher. Stage mods that come without a menu
  entry get one.
- **10 languages**: English, Français, Deutsch, Español, Italiano, Polski, Português (Brasil), Русский, 日本語, 简体中文.
- **Mods**: switch pak and UE4SS mods on and off with one click, or delete them. They are kept sorted in Cars, Stages,
  Co-drivers and Misc folders.
- **Mod check**: a colored dot on each car and stage mod tells you if it has all it needs, and what's missing if not.
- **Install by dropping a file**: drop a `.zip`, `.7z` or `.rar` on the window; pak mods, UE4SS mods and liveries
  each go where the game reads them.
- **Mod profiles**: save the mods you have on as a profile, switch back to it in one click.
- **Liveries**: your own liveries for every car, switched on and off, up to the game's 25 per car.
- **After a game update**: mods made for the version before are checked, and those that need it get a small fix beside them.
- **Extras**: small add-ons you can switch on: skip the title screens, a free camera in Photo Mode, a wheel button that
  restarts the stage.
- **To try** *(experimental)*: rally weekends of your own, editing the co-driver's pacenotes, and a live view of your wheel and
  pedals with control profiles.
- **For mod makers** *(experimental)*: a **Mod presentation** page that makes a stage's map, elevation graph, description,
  rally plate, gantry and stickers, from a route you draw in Google Maps. Or import you own using the provided templates.

## All your mods, side by side

Most car and stage mods carry their own copy of the game's lists (the car list, the stage list, the setup presets).
The game only reads one copy of each list, so **with two such mods on, one hides the other**: its cars or stages
simply aren't there. A mod made for an older version of the game can also hide what an update added.

The launcher fixes this by itself. When you start the game from it, it first builds one combined copy if one is
needed: the game's current lists, plus what every mod adds. **All your mods then work together**, and nothing in the
mods themselves is changed.

![The mods manager](docs/images/mods.png)

- It does so again when it's needed: a mod switched on or off, a new mod, a game update.
- To do it earlier, click **Merge now** on the Mods manager page. Do that too if you start the game from Steam: the
  launcher can't merge by itself then.
- **Stages missing from the game's menu**: some stage mods bring the stage but no entry to pick it from. Merging makes
  one, with the length, sectors, heights and surface measured from the stage itself. You find them under **Mod stages**,
  in Free Practice.
- Two mods that each add a rally of the same name share one, with the stages of both.
- The combined pak is checked before it goes into the game, and a report lists anything that couldn't be merged.

## Your cars, your pictures

![Editing a car's names and picture](docs/images/names.png)

You can edit a car or stage changes its names and its picture, in the launcher only: the game and the mods are left as
they are.

- **Choose picture** takes any picture from your PC, for a car, a livery or a stage.
- **Render picture** draws the car in the livery you picked, from your own game files. It needs **Car Studio**, an optional
  add-on (about 250 MB to download, 420 MB on disk). Click the button and the launcher downloads and installs it for you; you
  can uninstall it in **Settings**.

## Screenshots

**Choose a rally and the conditions**

<img src="docs/images/location.png" width="49%" alt="Rally locations"> <img src="docs/images/weather.png" width="49%" alt="Weather and time of day">

**Events and medals** · **Car setups**

<img src="docs/images/events.png" width="49%" alt="Events and medals"> <img src="docs/images/setups.png" width="49%" alt="Car setups">

**Library: cars and stages**

<img src="docs/images/brand.png" width="49%" alt="Cars by brand"> <img src="docs/images/stages.png" width="49%" alt="Stages">

**UE4SS mods and settings**

<img src="docs/images/ue4ss.png" width="49%" alt="UE4SS mods"> <img src="docs/images/settings.png" width="49%" alt="Settings">

**For mod makers: a stage's map and its rally plate** *(experimental)*

<img src="docs/images/presentation.png" width="49%" alt="Mod presentation: the road and its map"> <img src="docs/images/plate.png" width="49%" alt="Mod presentation: a rally plate drawn for the stage">

## Coming next

- **Car Tuner**: rework the physics and sound of your modded cars, and render their in-game pictures.
- **A library of mods**: curated and vetted, to install from the launcher.
- **Career mode**: a custom career, with historic rallies and scenarios.
- **Deeper device settings**, including throttle curves.
- And more to come.

## Install

1. Download **`AcrLauncher-Setup-<version>.exe`** from the [latest release](https://github.com/VictorLab75/AssettoCorsaRally-Launcher/releases/latest) and run it. It isn't code-signed yet, so Windows may warn the first time: click
   **More info**, then **Run anyway**.
2. Say yes to the install and choose whether you want a desktop shortcut. No admin rights needed, nothing else to
   install.
3. Start it. The game is found through your Steam libraries.

To update, run the newer setup over the old one. Your settings, setups and mods are kept.

## First start

The launcher reads the game's files to show its cars and stages. For that it needs two things:

- **Mappings** for your game build. If there are none, a prompt asks you to make them: click **Go to mappings**,
  then **Make mappings**. The game opens for about a minute and closes again.
- **Oodle**, the game's compression library. It's usually found in your other Steam games; if not, click
  **Download Oodle**.

Switching mods and launching the game work without them.

## Good to know

- Your game progress is only read, never written. Setups and display settings are written only while the game is
  closed, and a backup of the original is kept.
- Switched-off mods are moved to `ACR-Disabled-Mods` in the game folder, never deleted.
- Pak mods are kept sorted into `Cars`, `Stages`, `Co-drivers` and `Misc` folders in `~mods` (you can turn this off
  in Settings). The game loads mods by file name, so this changes nothing in game.
- At start the launcher asks GitHub whether a newer version is out. Nothing is downloaded, and you can turn the
  check off in Settings.
- Something wrong? **Settings → Help and feedback → Report a problem** makes a zip of the logs (your Windows user
  name taken out) and opens a new issue here, for you to attach it.

## More

- [Full user guide](docs/README.md): every feature, what the launcher changes on your PC, troubleshooting.
- [Developer notes](docs/DEVELOPMENT.md): building, the installer, and how each part works.
- [Roadmap](docs/ROADMAP.md).
- Chat with other players and the developer: [Discord](https://discord.gg/EdbkwwVtxc).
- News and videos: [YouTube](https://www.youtube.com/@ACRLauncher) and [Instagram](https://www.instagram.com/acrlauncher/).
- Support the project: [Patreon](https://www.patreon.com/ACRLauncher).
- Questions and ideas: [Discussions](https://github.com/VictorLab75/AssettoCorsaRally-Launcher/discussions). Bugs:
  [Issues](https://github.com/VictorLab75/AssettoCorsaRally-Launcher/issues).

## Licence

Source-available, not open source: you can read the code here, but not copy, reuse or redistribute it without
permission. See [LICENSE](LICENSE). Third-party components keep their own licences.
