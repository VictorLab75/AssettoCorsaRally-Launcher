<p align="center"><img src="docs/images/icon.png" width="112" alt="ACR Launcher icon"></p>

<h1 align="center">ACR Launcher</h1>

<p align="center">
A launcher and mod manager for <b>Assetto Corsa Rally</b>.<br>
Pick your stage, car and weather, chase medals, tune your setups and manage your mods, all before the game starts.
</p>

<p align="center"><b>Version 0.0.8</b> · Windows 10/11 (64-bit) · English / Français</p>

![Home page](docs/images/home.png)

> Unofficial fan tool, not made or supported by the game's developers or publisher.

## At a glance

- **Plan your run**: rally, stage, car, livery, weather, assists and race settings, straight from the game's own data.
- **Quick launch** *(experimental)*: the game starts and drops you into that stage, no menus.
- **Events and medals**: every challenge in the game, with what you've won and what's left.
- **Car setups**: edit, copy, share and import setups, within each car's real limits.
- **Library**: every car and stage in the game, stock and modded, with pictures.
- **Mods**: switch pak and UE4SS mods on and off, and keep table mods working after game updates.

## Screenshots

**Choose a rally and the conditions**

<img src="docs/images/location.png" width="49%" alt="Rally locations"> <img src="docs/images/weather.png" width="49%" alt="Weather and time of day">

**Events and medals** · **Car setups**

<img src="docs/images/events.png" width="49%" alt="Events and medals"> <img src="docs/images/setups.png" width="49%" alt="Car setups">

**Library: cars and stages**

<img src="docs/images/brand.png" width="49%" alt="Cars by brand"> <img src="docs/images/stages.png" width="49%" alt="Stages">

**Mods and settings**

<img src="docs/images/mods.png" width="49%" alt="Pak mods"> <img src="docs/images/settings.png" width="49%" alt="Settings">

## Install

1. Run **`AcrLauncher-Setup-0.0.8.exe`**. It isn't code-signed yet, so Windows may warn the first time: click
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
- A red **Before you play** banner means a mod ships game tables: click **Merge tables** before playing.

## More

- [Full user guide](docs/README.md): every feature, what the launcher changes on your PC, troubleshooting.
- [Developer notes](docs/DEVELOPMENT.md): building, the installer, and how each part works.
- [Roadmap](docs/ROADMAP.md).
