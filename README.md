# TLD Mod Manager

A MelonLoader plugin for **The Long Dark** that keeps your mods up to date and lets you browse and install new ones from inside the game. Mods come from GitHub releases, and you can also turn on the tldmods.net catalog.

> **Unofficial project.** This plugin is not endorsed by and not affiliated with Hinterland Studio (the developers of The Long Dark), MelonLoader or the tldmods.net website. All mentioned names and materials belong to their respective owners.

> **Made with AI.** The plugin and this README were written with the help of AI.

## Features
- **Auto-update on launch.** The plugin loads before your mods, compares installed versions with the latest releases and replaces outdated files before the game loads them, so no extra restart is needed.
- **In-game manager.** Open it with the **Mod Manager** button in the main menu (right above *Quit*) or with **F8**:
  - tabs for *Installed*, *Mod catalog* and *Updates*, plus search by name, author or category;
  - one-click install, with all dependencies installed first;
  - every dependency is marked present or missing, and **Download missing** fetches the rest;
  - update one mod or all of them, disable or enable a mod without removing it (its files get a `.disabled` suffix), remove a mod;
  - **Update all** (on the Installed and Updates tabs), **Refresh list**, **Open mods folder** and **Restart game** buttons.
- **Sorting** by name, last update or author; click the active sort again to reverse it.
- **Game version.** Every mod shows the game version it was last tested on (for example `TLD v2.59`), as a badge on its image, in the list and in the details. The mark turns amber when that version is older than your installed game (for example a mod tested on `TLD v2.51` while you run 2.60), because such a mod may no longer work.
- **Translate description.** With the game in Russian, a button at the bottom of the details panel translates the selected mod's description into Russian and shows the translation under the original text (the same button hides it). It uses the free [MyMemory](https://mymemory.translated.net/) service (no key; machine translation; about 5,000 characters a day, results are cached in `UserData/ModManager/translations.json`). The description text is sent to that service.
- **Esc** closes the manager.
- **Tiles with preview images** on the *Mod catalog* tab (switch to a plain list with *VIEW*); *Installed* and *Updates* stay lists. The details panel shows the image at full size. The game reads PNG and JPEG; WebP and GIF pictures (and ones over 6 MB) are fetched as smaller PNG copies from the [wsrv.nl](https://wsrv.nl) image service.
- **Ask on first run.** The first time the game starts with the plugin you are asked whether to update mods at launch; if you say yes, updating starts from the next launch. You can flip it any time with the *UPDATE ON LAUNCH* button in the manager.
- If a mod file is locked by the running game, the change is applied on the next launch.
- The plugin lists itself as an installed mod and cannot remove itself. **Check manager update** looks for a newer release of the plugin and downloads it; press *Restart game* afterwards and the new version is swapped in.
- **Follows the game language.** The interface is in Russian when the game is set to Russian, English otherwise.

## Where mods come from
A GitHub mod whose README has no picture shows the one [tldmods.net](https://tldmods.net) lists for it, even with tldmods.net turned off.
- **GitHub (default).** Mods are taken from the GitHub releases of the repositories in the mod list. The list is kept up to date automatically, and it is also the source of the mod descriptions, pictures and dependencies shown in the manager. The catalog refreshes in the background at launch and then every hour while the game runs; the refresh button does it right away.
- **Your own repositories.** Add any `owner/repo` to `UserData/ModManager/github.txt`, one per line.
- **tldmods.net (optional).** Turn on the *Connect tldmods.net* switch next to *Update on launch*. Its catalog is loaded too and comes first. A mod downloaded from a GitHub repository is checked against that repository's latest release, and a release from any other repository (a fork) never replaces it.

A mod from GitHub appears in the catalog when its latest release has a version tag, contains a `.dll` or `.modcomponent`, and is from December 2022 or later (older releases predate the game's current build and do not load). Pre-release tags such as `beta` or `test` are skipped. Mods from the list are updated at launch when *Update on launch* is on; mods found only by search are never installed automatically. Nobody reviews the files, so read the mod page first.

Dependencies of a mod are shown under *Dependencies*, with *Download missing* to fetch them. Installing a mod also installs the catalog mods its DLL references, so a dependency the description leaves out still comes along.

## Installation
1. Install MelonLoader 0.7.x.
2. Put `ModManager.dll` into `TheLongDark/Plugins/` (**Plugins**, not Mods).

Download it from the [Releases](https://github.com/humannot/TLD-ModManager/releases) page.

## Settings
Stored in `UserData/MelonPreferences.cfg`, section `[ModManager]`:
- `AutoUpdate` (default `false`): update mods at launch.
- `AskedAutoUpdate`: set once you answer the first-run question.
- `UseTldmods` (default `false`): load the tldmods.net catalog too; the *Connect tldmods.net* switch flips it.

## Limitations
- It installs `.dll`, `.modcomponent` and `.zip` downloads. Mods distributed as `.7z`, `.rar` or an installer show a **Mod page** button instead.
- An installed mod is recognised by the `MelonInfo` inside its DLL or by its file name. If the version is unknown (for example a hand-copied `.modcomponent`), auto-update leaves it alone and the manager offers the update instead.
- Disabling and enabling take effect at the next game start. A disabled mod still counts as present when another mod's dependencies are checked.
- The main-menu button depends on the game's menu code; if a game update breaks it, F8 still opens the manager.

## Building
```bash
dotnet build -c Release -p:Deploy=true
```
The game path is set in `Directory.Build.props` (`TLDDir`) or with `-p:TLDDir=...`.
