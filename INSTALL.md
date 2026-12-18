# Modded Stardew Valley on your iPhone

Nobody has tested this exact version on a phone yet. Go in order and stop at the first step that fails.

You need:

- Stardew Valley 1.6.15 on a PC or Mac (the PC copy is the safer pick, since the original author built with it)
- A GitHub account
- A spare Apple ID (don't use your main one)
- A USB cable and about 5 GB free on the computer

## 1. Build the app shell (GitHub does this)

1. Fork https://github.com/123huaiyy/StardewValley-iOS on GitHub.
2. Open the **Actions** tab on your fork and turn workflows on.
3. Get the changes in `iphone-changes.patch` added to the fork (Claude can do this).
4. Run **Build StardewValley-iOS (SVMono)**. The first run can take a few hours.
5. When the **ios-build** job is green, download **StardewValley-iOS-Shell**. Keep it as a zip.

The shell has no game files in it. Never upload your game, or the finished app from step 2, to GitHub.

## 2. Add your copy of the game

You need Python 3.9 or newer (python.org). In the project folder, run:

Windows:

    py scripts\package_ipa.py --build "%USERPROFILE%\Downloads\StardewValley-iOS-Shell.zip"

Mac:

    python3 scripts/package_ipa.py --build ~/Downloads/StardewValley-iOS-Shell.zip

If it can't find the game, add `--game "<folder>"`. In Steam: right-click the game > Manage > Browse local files.

This makes `StardewValley-personal.ipa`. It contains your copy of the game, so don't share it.

## 3. Put it on your phone

1. Install Sideloadly on the computer, from sideloadly.io only.
2. Plug in your iPhone, pick `StardewValley-personal.ipa`, sign in with the spare Apple ID and start.
3. On the iPhone, turn on Settings > Privacy & Security > Developer Mode. It restarts.
4. Trust the Apple ID in Settings > General > VPN & Device Management.

With a free Apple ID the app stops opening after 7 days. Install it again the same way, over the top. Don't delete the app first, because that deletes your saves.

## Updating to a newer build

1. Download the new **StardewValley-iOS-Shell** from the latest green build and replace the old zip.
2. Run `package_ipa.py` again, exactly as in step 2.
3. Install the new `.ipa` with Sideloadly over the old app, using the **same Apple ID**. Don't delete the app first. Your saves and mods stay.

## 4. Test in this order

1. **Plain game.** Open it, start a new farm, sleep one night, close it and reopen it. Does the save load?
2. **One small mod.** Copy Content Patcher into the mods folder (below) and check the game still opens.
3. **Expanded.** Add Farm Type Manager and Stardew Valley Expanded, then start a *new* farm. Expanded needs a fresh save.

Expect the first launch with Expanded to be slow. Play a few in-game days before getting attached to a farm.

## Where things go

In the iPhone's Files app: On My iPhone > Stardew Valley

| What | Folder |
| --- | --- |
| Mods | `mods` (unzip on the computer first) |
| Saves | `StardewValley/Saves` |
| Logs | `dotnet/console.log` and `dotnet/bridge.log` |
| SMAPI log | `StardewValley/ErrorLogs` |

Copy your saves off the phone often, and only ever use *copies* of your PC saves.

## If it crashes

Send Claude `console.log`, `bridge.log`, the SMAPI log, and what you were doing.

Things to try from the gear button in the game:

- Turn off the last mod you added
- Art quality > Memory saver
- Frame rate > 30 or 40, if the phone gets hot

## Stay safe

- Get mods from Nexus on your computer and copy them over. Skip the app's built-in Nexus tab, so you never sign in or enter an API key inside it.
- Steam achievements, cloud saves and online invites won't work in this version.
- Stardew Valley 1.7 will break this. Don't update the copy you build from.
