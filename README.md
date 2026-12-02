# TJ's Borderlands Mod Manager

Detect your Borderlands installs, install and update the official SDKs, and
browse the official mod catalogs — one click, no browser.

**Supported games:** Borderlands 2, Borderlands: The Pre-Sequel,
Tiny Tina's Assault on Dragon Keep (standalone), Borderlands 3, and
Tiny Tina's Wonderlands.

## What it does

- **Finds your games** through Steam and Epic automatically (with a manual
  folder override when detection misses one).
- **Installs and updates the SDKs** — Willow2 (BL2 / TPS / Dragon Keep) and
  Oak (BL3 / Wonderlands) — straight from the bl-sdk team's GitHub releases,
  with overwritten files backed up first.
- **Browses the official mod catalogs in-app** (the bl-sdk mod databases):
  search, category filter, per-game filtering, mod details with version,
  co-op support, license, and dependencies.
- **One-click installs**, including automatic dependency installs. Handles
  `.sdkmod` files, folder-mod zips, and hybrid zips; mods whose downloads
  aren't direct files get clear manual-install guidance instead of a dead end.
- **Enable / disable / uninstall** without deleting anything: disabled mods
  stop loading, uninstalled mods move to a backups folder.
- **Update checks** for installed mods and for the manager itself. Updates
  never install themselves — you always click. Replaced files are backed up
  before every update.
- **Themes** shared with TJ's Borderlands Save Editor: Borderlands Orange,
  Light, and the Weeknd album palettes (House of Balloons, Kiss Land,
  Starboy, After Hours, Dawn FM, Hurry Up Tomorrow), plus a custom-color
  editor.

## How it works

The catalog mirrors the official site's own data flow: the mod index lives
in [bl-sdk/bl-sdk.github.io](https://github.com/bl-sdk/bl-sdk.github.io)
(one file per mod), and each modern mod's details come from the
`pyproject.toml` in its author's repo. The manager caches the catalog
locally and refreshes it in the background. App data (settings, install
records, backups, catalog cache) lives in `%AppData%\TJModManager`.

Installing a mod writes it into the game's `sdk_mods` folder and marks it
enabled in the in-game menu settings, so it's on at first launch. Mod
changes take effect the next time the game starts.

## Credits

- The SDKs, mod databases, and catalog data are by the
  [bl-sdk team](https://github.com/bl-sdk) and each mod's author — all
  credit for them is theirs. This manager is a front-end; it doesn't host
  or redistribute mods.
- Weeknd album themes use solid colors only. The After Hours title font is
  Aurora's recreation, labeled as such.

## Free + donations

The manager is free. If it saves you time, donations keep the work going:
<https://www.paypal.me/TerryRitzXO>

## Building

Requires the .NET 8 SDK. On Windows:

```
dotnet build TJModManager.sln
dotnet test tests/TJModManager.Tests
dotnet publish src/TJModManager.App -c Release -r win-x64 --self-contained
```

CI builds a single-file self-contained `TJ Ritzs Borderlands Mod Manager.exe`
on every push; grab it from the latest Actions run's artifacts.

## License

MIT. The SDKs and mods it manages keep their own licenses.
