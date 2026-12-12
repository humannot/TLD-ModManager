# TLD Mod Manager

A MelonLoader plugin for **The Long Dark** that keeps your mods up to date and lets you browse and install new ones from inside the game. Mods and their updates come from GitHub releases.

> **Unofficial project.** This plugin is not endorsed by and not affiliated with Hinterland Studio (the developers of The Long Dark), MelonLoader or the tldmods.net website. All mentioned names and materials belong to their respective owners.

## Features
- **Auto-update on launch.** The plugin loads before your mods, compares installed versions with the latest GitHub releases and replaces outdated files before the game loads them, so no extra restart is needed.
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
- **Tiles with preview images** on the *Mod catalog* tab (switch to a plain list with *VIEW*); *Installed* and *Updates* stay lists. The details panel shows the image at full size (up to 550 px high; the content below moves up for smaller images). Previews are cached in `UserData/ModManager/img`. PNG and JPEG are shown; mods whose only image is WebP or GIF show their name instead.
- **Ask on first run.** The first time the game starts with the plugin you are asked whether to update mods at launch; if you say yes, updating starts from the next launch. You can flip it any time with the *UPDATE ON LAUNCH* button in the manager.
- If a mod file is locked by the running game, the change is applied on the next launch (`UserData/ModManager/pending`).
- The plugin lists itself as an installed mod and cannot remove itself. **Check manager update** looks at this repository's latest GitHub release and downloads a newer `ModManager.dll`; press *Restart game* afterwards and the new version is swapped in.
- **Follows the game language.** The interface is in Russian when the game is set to Russian, English otherwise.

## Where mods come from
By default every mod comes from **GitHub releases**; nothing is fetched from tldmods.net.
- The mod list (one `owner/repo` per line) is kept with the job that builds the catalog and comes to the manager inside the catalog file. It was collected from the posts in the *Mods* channels of The Long Dark Modding Discord (#new-mod-releases, #untested-mod-releases, #probational-mod-releases, #contributor-mod-releases, #mod-showcase), and once a day GitHub's code search adds every repository whose source declares a MelonLoader mod for the game (`[assembly: MelonGame("Hinterland", "TheLongDark")]`). Add your own repositories to `UserData/ModManager/github.txt`.
- **The catalog file.** Every hour a scheduled job runs `tools/CatalogBuilder`, which reads the latest release, release notes and README of every repository in the list and of GitHub's search results through the GraphQL API, and publishes the result as `github.json` on the `catalog` branch. The manager downloads that one file (only when it changed) instead of asking GitHub hundreds of times, so the whole catalog is there at once and GitHub's limits do not matter. It asks GitHub directly only for repositories the file does not cover (your own additions, tldmods.net mods) and when the file cannot be loaded.
- **Discord.** When the job has a `DISCORD_BOT_TOKEN` secret, the builder also reads #new-mod-releases, #untested-mod-releases, #probational-mod-releases and #contributor-mod-releases with that bot: repositories posted there are added to the mod list, and a mod's newest post becomes its card. The `# Name v1.0` line is the name, the text up to *Links* is the description, an attached PNG or JPEG is the picture, *Requirements* gives the dependencies and "tested on v2.61" the game version. The *Mod catalog* tab then gets a switch for the channels (*New*, *Untested*, *Probational*, *Contributor*) and for mods only found on GitHub. Without the secret Discord is not read and the catalog is built from the mod list.
- A GitHub mod shows the game version it is made for (the badge and *Game version* line, amber when older than your game): the version named in its release notes or README ("updated for 2.60", "TLD v2.59"), or the game version current when the release came out, whichever is newer.
- A GitHub mod without a Discord post shows its README as the description (as plain text, cut at 3,000 characters) and the README's pictures (PNG and JPEG; badges left out); without one it shows GitHub's preview card of the repository.
- GitHub's repository search adds more (topic `thelongdark` and MelonLoader repositories that mention The Long Dark, pushed to in the last two years).
- A repository becomes a mod when its latest release has a version tag, contains a `.dll` or `.modcomponent` and is from December 2022 or later (older releases predate the game's current Il2Cpp build and do not load); pre-release tags such as `beta` or `test` are skipped. Mods from the list are updated at launch when *Update on launch* is on; mods found only by search are never installed automatically. Nobody reviews the files: read the mod page first.
- Dependencies of a GitHub mod are the other mods its README names where it speaks of requirements (shown under *Dependencies*, with *Download missing*). Installing a mod also reads the assemblies its DLL references and installs those that are mods of the catalog, so a dependency the README leaves out still comes along.
- With `UseTldmods = true` the tldmods.net catalog is loaded too and comes first: a catalog mod whose files are downloaded from a GitHub repository is checked against that repository's latest release, and a release from any other repository (a fork) never replaces it.
- The catalog is refreshed in the background at launch and then every hour while the game runs; the refresh button does it right away. Results are cached in `UserData/ModManager/github.json`.
- The manager itself never signs in to Discord: the channels are read only by the catalog builder, with a bot, because reading them with a user account is against Discord's terms.

### Setting up the Discord bot
1. Create an application at https://discord.com/developers/applications, add a bot and turn on **Message Content Intent** (Bot page). Copy its token.
2. A server admin invites the bot (OAuth2 → URL Generator, scope `bot`, permissions *View Channels* and *Read Message History*) and lets it see the four channels.
3. Give the token to the job running the builder as `DISCORD_BOT_TOKEN`. The first run reads the whole history of the channels; later runs read only new messages.
## Installation
1. Install MelonLoader 0.7.x.
2. Put `ModManager.dll` into `TheLongDark/Plugins/` (**Plugins**, not Mods).

Download it from the [Releases](https://github.com/humannot/TLD-ModManager/releases) page.

## Settings
Stored in `UserData/MelonPreferences.cfg`, section `[ModManager]`:
- `AutoUpdate` (default `false`): update mods at launch.
- `AskedAutoUpdate`: set once you answer the first-run question.
- `UseTldmods` (default `false`): also load the tldmods.net catalog; the *Connect tldmods.net* switch next to *Update on launch* flips it and reloads the list.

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
