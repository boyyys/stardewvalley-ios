# tModLoader + Calamity on an iPhone: results and plan

Written December 22-23, 2026 for tModLoader v2026.10.3.1, Calamity 2.2.4, More Accessory Slots 1.5.1.
The Stardew app in this repo is the model. The tests are in `terraria-scout/`, started with the
"Terraria scout 2" workflow (branch `terraria`; machines: `linux`, `arm`, `mac`).

## What the tests show

An iPhone app can't create machine code while it runs. So code is either **precompiled** when the
app is built, or read line by line by an **interpreter**, which is much slower. "iPhone way" below
means our Mono (the .NET version phones can use) with precompiled code plus the interpreter.

Every run marked Calamity was checked for Calamity's own blocks in the saved world
(`check_mods.py`); a run where tModLoader quietly turned Calamity off fails.

| Medium world, time to generate | Intel server | ARM server |
|---|---|---|
| PC .NET, no mods | 32 s | 26 s |
| iPhone way, no mods | 67 s | 79 s |
| PC .NET, Calamity | 53-55 s | 45-46 s |
| iPhone way, Calamity precompiled | 140-182 s | 169-173 s |
| iPhone way, Calamity only interpreted | 495 s | not run |

| Game logic per frame (60 fps allows 16.7 ms) | bosses, average | 60 enemies at once, average | frames over 16.7 ms, of 600 |
|---|---|---|---|
| PC .NET, Intel | 0.74 ms | 2.1 ms | 0 |
| iPhone way, Intel | 1.5-1.75 ms | 6.1-7.3 ms | 0-1 |
| iPhone way, Intel, Calamity only interpreted | 2.8 ms | 14.4 ms | 178 |
| PC .NET, ARM | 1.1 ms | 3.1-3.3 ms | 1 |
| iPhone way, ARM | 2.3-2.4 ms | 10.5-12.1 ms | 3 and 79 (two runs) |

- All 155 of Calamity's hooks go in, with no failures. A hook on a method that precompiled code
  calls ran 200 times in 200 frames.
- More Accessory Slots loads and registers its 50 slots.
- No errors in about 35,000 frames covering Calamity's 48 boss parts and 258 other enemies.

**Not covered by these server tests:** drawing, lighting, sound, touch, memory use. They run without
a screen, and each boss only got 8 seconds, so not every attack was seen. For the rest see "Steps".

## What had to be solved

1. **"Could not find CalamityMod".** On Mono, MonoMod (the library behind hooks) puts each helper
   method in a small assembly of its own, which can't see a mod's code. Its other way, .NET's
   DynamicMethod, can, but MonoMod looks for a private field `mhandle` that .NET's Mono calls
   `_mhandle`. Fix: correct that name in MonoMod.Core.dll and set `MONOMOD_DMDType=dynamicmethod`.
   (An AssemblyResolve handler also gets past the error, but Calamity then fails on MonoMod's
   stricter code writer.)
2. **Crash in memory cleanup.** A Mono bug on Intel only: trampolines tag a pointer with 1+4, the
   interpreter strips only the low two bits. Fixed in `patch_mono_terraria.py`. ARM doesn't tag it.
3. **Hooked methods can't be precompiled.** `terraria/app/hook-list.txt` names them (166 of
   tModLoader's); they are marked and stay in the interpreter. The list first came from a server,
   which never draws, so 18 methods for water, lava, light and drawing were missing and Calamity's
   changes to them did nothing; the tests now fail when a hook doesn't go in (all 472 do). Where mods
   only wrap a method, its own code moves to `<method>__body` and stays precompiled ("wrap").
4. **tModLoader's hook into the class library.** Left out; the class library's check
   (`ValidateAssemblyNameWithSimpleName`) is changed directly before precompiling.
5. **Interface-call trampolines ran out** at 4,096; the tests use 65,536.
6. **Errors thrown by precompiled code skipped interpreted code**, so a mod's `catch` never saw
   them. Found by the phone test in the simulated iPhone: Mono's stack walker drops a marker that
   sits exactly at the stack pointer (`>=` instead of `>`). Depends on how the C compiler lays out
   one function. The arm64 iPhone build had it 128 bytes away from the bad spot, so probably fine
   there even before the fix in `patch_mono_terraria.py`.
7. **MonoMod doesn't know iPhones.** `patch_monomod.sh` skips its platform detection, which isn't
   needed when hooks go through the interpreter.
8. **Calamity's lists were filled in too early** (dark lines between blocks of dirt). A class's static
   fields get their start values any time before their first use; .NET does it at that use, Mono as
   soon as the class is touched. Calamity's list of plants asks for the numbers of its own tiles, got 0
   for all of them, and 0 is dirt. `patch_mono_terraria.py` makes mods' classes wait for the first use
   (`TERRARIA_LAZY_STATICS` when precompiling); the pretend mod of the phone test checks it.
9. **The game's main thread lost the fast cores.** Terraria raises and restores its priority at each
   round of light, and Mono does that in a way that makes iOS forget the thread is the important one.
   Also in `patch_mono_terraria.py`. Not visible in any test on GitHub.

## The app

| Part | From | State |
|---|---|---|
| .NET runtime | Stardew's iOS Mono build + `patch_mono_terraria.py` | runs on a real iPhone |
| Precompiled code | CoreLib and System.* in the kit; tModLoader, FNA, ReLogic and the mods added by `pack.py` as `Frameworks/lib<name>.dylib` | works on ARM Linux and in the simulated iPhone; without mods on a real one |
| Hooks | `interphooks` | works, also in the simulated iPhone |
| Graphics, sound, video | SDL2, FNA3D, FAudio, Theorafile | works on a real iPhone |
| App shell, files, logs | `terraria/app/native/main.m`, `terraria/app/Host` | works on a real iPhone |
| Touch controls | `terraria/app/native/controls.m` | works on a real iPhone |
| Packing on the owner's Mac | `terraria/app/pack.py` | writes a complete iPhone file on GitHub's Macs in about a minute, with stand-ins for Terraria's files |

### Steps, each with a pass mark

1. **Start on the phone, no game.** *Done: all 12 checks passed on an iPhone 17 Pro Max (iPhone18,2,
   iOS 27.4) on 2026-12-22.* The app "Phone Test" (`terraria/phonetest`) checks precompiled and
   interpreted code together, hooks, code edits, a pretend mod loaded from memory, threads with
   memory cleanup, and speed. Build: workflow "Terraria iOS", `phonetest`.

   | | ARM Linux | iPhone |
   |---|---|---|
   | Precompiled loop | 98.7 ms | 85.8 ms |
   | Interpreted loop | 625 ms | 522 ms |
   | 1000 moving things, per frame | 0.164 ms | 0.111 ms (worst 0.18) |
   | Threads + hooks + memory cleanup | 1,024,769 rounds, 401 cleanups | 1,814,236 rounds, 531 cleanups |

   So the phone is somewhat faster than the machine behind the ARM numbers above. iOS gave the app
   3.5 GB before it would be closed for using too much memory. The server with Calamity used 1.4 GB
   without any pictures, so memory is the number to watch from here on.
2. **Title screen, no mods.** *Reached in the simulated iPhone on 2026-12-23, with stand-in pictures.
   First start on the real iPhone the same day: accepts the owner's Terraria, .NET, hooks and the
   graphics chip (OpenGL ES 3) work, then stopped at the music, because SDL allows one sound output on
   iOS and Terraria opens two. Fixed in `build_fnalibs_ios.sh`; that evening it reached the title
   screen on the phone with real art and music, made a medium world in about 3.5 minutes, loaded it in
   about 8 seconds and ran "very smooth".*
   After that: new touch controls (`controls.m`, `editor.m`, `loupe.m`, `controls_art.h`), the full map, and the game's own
   interface moved in past the rounded corners and the island (`Host/Inset.cs`). Seen in the simulated
   iPhone; not on the phone yet.
   The phone allows 3.5 GB; `pack.py --mods` asks for more, which needs an installer that passes it on
   (Sideloadly doesn't; AltStore Classic does).
   *Dec 24: `pack.py --mods` worked on the owner's Mac. On the phone the app closed when he switched the
   three mods on: too much memory, see "Memory".*
   Terraria is at 1.4.6.2 now, but tModLoader still checks for 1.4.5.8: `pack.py` uses the copy that
   Steam's console downloads (`download_depot 105600 105603 7648670563869725321`).
   Workflow "Terraria iOS":
   - `client` starts the real tModLoader client with OpenGL ES 3 and stand-ins for Terraria's
     pictures and fonts (`terraria-scout/client`; no game files), on normal .NET and the iPhone way.
   - `app` builds the iPhone app without any game code (`terraria/app/build_shell.sh`, the "kit"),
     runs the packing tool on it as the owner's Mac will, and starts the result in the simulated
     iPhone with the same stand-ins.

   **Ownership check stays.** Without Steam, tModLoader compares the Terraria program file with
   known copies (`CheckGoG`, which also accepts the Steam copy). `pack.py` makes the same check
   first and packs the owner's own program file, so tModLoader's check passes on the phone. Only the
   test library in `terraria-scout/client`, which never goes into the real app, answers differently.
   *Pass: menu visible on the phone with sound, 60 fps.*
3. **Play without mods** using a virtual gamepad. *Rehearsed on ARM Linux:* the test makes a character
   and a medium world (88 s), enters it, walks, jumps and uses a tool through an SDL virtual controller.
   In the simulated iPhone it makes a small world (84-237 s), enters it, walks, jumps and uses a
   tool through the app's own touch controller. That runs at 1-10 fps,
   because a GitHub Mac draws without a graphics chip; it says nothing about the phone's speed.
   *Pass: 20 minutes in a new world, save, reopen.*
4. **Calamity + More Accessory Slots.** *Rehearsed on ARM Linux* (`client-mods`): both load, medium
   world in 179 s, the Desert Scourge appears, 40 s of play. `pack.py --mods` adds them.
   Switching them on in the running game (`client-mods-late`) works there, too. In the simulated iPhone
   (`app`, part `test-mods`) the app starts with all three switched on and reaches the menu, on Intel
   and on Apple chips.
   Long tour on ARM Linux (`client-mods` with `STANDIN_SOAK=1 PLAY_LIMIT=2400`): 66 bosses and boss
   parts, 27 places, all of Calamity's items, save, menu, the same world again: 18 minutes, no
   errors, 2.1 GB at most.
   In the simulated iPhone with Calamity: a medium world, a boss, the bag, the map, another app and
   back.
   *Pass: a boss fight at 60 fps (30 at worst), memory steady for 30 minutes, save reopens.*
   When the player leaves the app it stops drawing, saves character and world and waits.
5. **Touch.** `terraria/app/native/controls.m`: sticks and buttons that drive the virtual controller,
   shown only while playing; elsewhere a tap is a mouse click. The owner finds them intuitive.
   Holding the right stick or the sword button keeps weapons and tools going (`GameActions.KeepHitting`);
   the crosshair is Terraria's own lock-on; with the bag open a finger that rests on an item is a right
   click. The mouse pointer is hidden except while the stick aims a tool or a block.
   The keyboard comes up by itself for names and chat; for the search box of the mod lists, which
   takes text all the time, there is a keyboard button instead.

### Speed

On the real iPhone Calamity ran (December 25) but "choppy". On ARM Linux, without the picture work
that a phone's graphics chip does, running up and down the country:

| ms on the server | Before | Now |
|---|---|---|
| Drawing all blocks again, every 4th frame | 42.7 | 6.8 |
| Light of the whole screen | 9.7 | 6-7 |
| The heaviest kinds of frame, average | 71 | 13-15 |
| Other frames, average | 21-28 | 8 |
| Every frame's game step | 7.5 | 6.3 |
| Making a medium world, seconds | 122 | 91 |

- **Hooks without the interpreter in between** (`interphooks/FastHooks.cs`, tmlpatch `slots:`). The game's
  own calls of a hooked method go through a field that holds a chain of precompiled delegates.
  137 of 166 methods; the rest have a hook that belongs to an object or an edit without a copy.
- **Precompiled copies of the methods that mods edit** (`interphooks/Baked.cs`, tmlpatch `bake:`). The
  client test on normal .NET writes down what Calamity changes (`mod-edits`: only its own few lines
  and check numbers of the game's); `pack.py` makes copies with these changes and precompiles them.
  At run time a copy is used only if it is exactly what the mod just made. 58 of 61 methods. **After a
  Calamity update the kit needs a new `client-mods` run**; without one everything works, but slower.
- **The way to the world's blocks** (`tmlpatch/Tiles.cs`, `tiles:`). Every question about a block went
  through the generic class `TileData<T>`, which has a start method; Mono, compiling beforehand, has
  to check each time that it has run and can't build it into the caller. The methods of `Tile` now
  read five plain fields. Making a world: 122 to 101 s, the game's own work 10.9 to 10.1 ms a frame.
- **Larger small methods are built into their callers** (`BUILD_IN` in `pack.py`): 101 to 91 s, 10.1 to
  9.6 ms. Building in small methods of the other classes with a start method (`inline:20`) gave nothing.
- **No painted copies of unpainted blocks** (`unpainted:`). The game kept a copy of the picture of
  every kind of block and wall in case it is painted, and looked it up twice for every block.
- Light and blocks land in different frames (`Host/Balance.cs`).
- The controller hints at the bottom, laid out again each frame, are off.
- `Host/Pace.cs` writes a line every 10 s to console.txt: frames a second, the slowest frame, what
  drawing and each step cost.
- `AB=<step>,<step>` as `kit` of `client-mods` plays again on the same machine with one more change each
  time (GitHub's machines differ by a third, so nothing else is a fair comparison).
- `CLIENT_TRACE=run STANDIN_RUN=70` as `kit` of `client-mods` makes a profile (`run.speedscope.json.gz`); with
  `STANDIN_FIGHT=1` in a crowded fight, with `CLIENT_TRACE=world` while a world is made.

Kit 51850257281 (December 25) has all of this. Checked: a tour of 66 bosses, 27 places and 2,671 items with
save and reload on ARM Linux; packing on an Apple-chip Mac; the practice game in the simulated iPhone
without mods, and with Calamity on an Intel Mac, where only the step "to another app and back" failed:
at one picture a second the other app never came to the front (it works without mods, and with
Calamity it did on a faster Mac before). Two errors show up in the tour on normal .NET as well, so they
aren't ours: Calamity's `StormWeaverFlashSky.Draw` (one lost frame) and the game's music when the
Desert Scourge comes. The Re-Logic start screen took the window's points for the picture's pixels
(`TerrariaHost.StartScreen`).

### Aiming (December 26)

He plays Calamity on his iPhone with the kit above: "it's working well". Two wishes from that:

- **The right stick turns the player.** Terraria turns the player only by walking, and in tModLoader a weapon
  that goes on by itself never lets go, so a held stick kept hitting the first way. Now every swing or
  shot starts towards the pointer (`GameActions.TurnAtStart`, `TurnWhile`), also while walking the other
  way. `STANDIN_AIM=1` measures it for six kinds of items, both ways of aiming.
- **The circle and the cross are back.** Only the mouse's arrow stays hidden. The button shows which one is
  on: circle, the game's smart cursor (on at each start, as in the game), or cross, moved by hand. With the
  cross and a tool or block in hand a gentle push only moves it; all the way, or the hit button, also
  digs or places.

### JIT mode (December 26)

Opened with StikDebug and its script universal.js, the app gets memory that may hold code
(`native/jit.m`, taken over from Stardew's `native/bridge.m`), gives it to Mono and sends StikDebug away.
Opened normally, or when anything about that fails, everything is as before. The menu shows
"Engine: JIT" (green) or "Engine: normal, JIT off" (orange, with the reason), console.txt too.

- **The precompiled code stays in use; the JIT replaces only the interpreter** (Mono's hybrid mode).
  Stardew compiles everything. Compared on one ARM Linux machine with Calamity:

  | | Interpreter | JIT beside precompiled code | JIT for everything |
  |---|---|---|---|
  | Game's own work a frame, running around, ms (middle value) | 15.6 | 14.3 | 14.6 |
  | The same in a fight with 28 enemies | 31 | 22 | 24 |
  | Making a medium world, s | 141 | 136 | 154 |
  | Code made while running, MB | - | 13 | 54-62 |

- A hooked method is never precompiled (`interp:`), so the JIT compiles it and hooks write a jump at its
  start. A method that has precompiled code can't be hooked, in either mode.
- The JIT may build the game's small methods into others (Stardew's may not), but never MonoMod's own
  placeholders: with the app's limits of 60/120 it did, and the game stopped at the start.
- Mods' classes start late with the JIT, too (dirt!).
- Tests: `AB=jit48,purejit124` compares, `JIT=48` runs `client-mods` with the JIT from the start, both in a
  region mapped twice as on the iPhone (one view runs, one is written). The tour of all bosses, places
  and items passes, 13.2 of 48 MB used. `JIT=1` as `kit` of `app`, `test-mods` does it in a simulated
  iPhone, on Apple-chip Macs only. **None was free, so on Apple's system it is untested.**

### Changing the touch controls (December 29)

He asked for a menu like the Stardew app's to change the controls, for clearer icons, and for joysticks
that can be invisible.

- **The menu** (`native/editor.m`): "Edit controls" at the top left in the game's menus, and the button with
  the game controller next to the open bag. Drag to move, with or without a grid; tap one to change its
  size and how see-through it is, to hide it or to put it back; or change all at once. Its panel looks for a free place and can be dragged. "Map buttons" shows
  those of the full map. Everything is saved in the app's own settings (`touch controls`), as parts of
  the screen, and stays when a newer version is installed over the app. The bag can't be hidden: it is the
  way back to the menu. While the menu is open in a world the game's auto-pause holds the world.
- **Invisible joysticks** work as before; only the pictures are gone. Since the thumb can't see the middle, it
  comes to the thumb for up to a third of the way, and the area is 12 points larger.
- **Icons**: 18 x 18 pixels, drawn for this app. The hook's button is also the game's button to open, use
  and talk (B on a controller), which nothing showed: next to something to use it turns into a hand.
- Tests: `what=controls` is the controls by themselves in a small app, in which a simulated finger drags,
  slides, hides and resets (a few minutes; pictures in `controls-pictures`, and every touch with its times in
  `touches.txt`: some of GitHub's Macs are so slow that a lifted finger arrives seconds late). In the real game the practice
  player goes to the guide, sees the hand, talks to him with the button, and opens the menu.

### Colours, buttons that come and go, jumping on the stick, controllers, the magnifier (December 30)

- **The menu** has pages now: Look, Color, Joysticks, Controller. Twelve colours or any, for all buttons or one.
- **Only what is usable is shown**: hook/use, mount, cursor, attack, lock on, heal, mana, buffs.
  `GameActions.Possible()` asks with the game's own methods (`QuickMount_GetItemToUse` and the like,
  `LockOnHelper.RefreshTargets`), 15 times a second, buffs and enemies less often. They go 0.7 s after they
  stop being of use. If a newer tModLoader lacks one of the methods they simply stay ("can't tell what is
  usable" in console.txt).
- **Up on the left stick jumps**, from "Jump at", standing or walking; not at a rope, where up climbs.
- **Sticks**: measured by the practice player (`[play] right:`, `up:`, ...): FNA cuts 24 % (left) and 27 %
  (right) off each axis, then the game walks from a quarter of the rest, up and down from 0.4. So it
  took a push of 45 %, and aiming near an axis snapped to it. `through()` in `controls.m` makes up for it.
- **Real controllers** (`look_at_controllers()`): SDL gets them from iOS, Bluetooth or plugged in. Terraria
  listens to the first one only, which can be the touch buttons'; so every controller answers for all.
  While playing A jumps, B/LT hook, open and talk, RT attack, X heal, Y bag, D-pad mount, lock on, mana,
  buffs; "Terraria's own layout" is a switch. In windows it is always the game's layout. While one is used the
  buttons on the screen are gone and the screen stays lit; a touch brings them back.
  What iOS doesn't know as a game controller (some cheap ones have a mode switch: iOS or MFi) can't work.
- **Magnifier** (`loupe.m`, `building()` in `controls.m`): with a tool or a block in hand. The picture is
  copied on the graphics chip just before it goes to the screen. A tap uses the item once, sliding only
  aims, resting goes on using it; with a tool resting after sliding does, too. The hotbar and the minimap
  get their taps as they are.
- **Quick taps**: the game looks at the controls once per step, so in a stutter a tap could come and go unseen.
  A press of a button now stays for three looks, and SDL's event tells of a finger that is already gone
  (`set_button()`, `finger_lands()` in `controls.m`).
- **Taps in the inventory** went astray on the phone. After the joystick the game takes the player for one with a
  controller: when the first tap told it otherwise, `UILinkPointNavigator.Update` put the pointer back where it was
  before the inventory opened (`NavigatorUnCachePosition`), and the pointer is only read again when the finger
  moves. `GameActions.FingerPoints` now makes a finger a mouse as soon as a window is open.
  `in_bag()` in `controls.m`: the game takes clicks while it draws, so one waits for a picture; sliding aims, with
  the magnifier next to the slots; resting is a right click.
- **A slot and a half too far left**: the game makes its interface's matrix anew whenever its size is set, also to
  what it was, and the margin was gone while taps were still shifted back; `Inset.Update` checks it for every
  picture. With a controller the game puts the pointer on a slot itself, that must not be shifted at all.
  console.txt tells of the first 40 taps ("[app] bag:", "[host] bag:").
- **Outside the slots** a resting finger was a right click as well, which throws the item on the pointer. With a
  block or a tool it now uses that for as long as it is down (`GameActions.Outside`, `app_outside`).
- **The lines in the dirt came back** on his phone, and dirt broke as soon as it was placed (wood did not). Same
  cause as in December's point 8: Calamity's `TileFramingSystem.PlantTypes` and `CalamityGlobalTile.GrowthTiles`
  full of zeros. It shows with Calamity's code run by the JIT (`AB=purejit124`): Mono also starts a class right
  after the JIT has compiled a method of it (`mini.c`), and before an object is made. Both fixed in
  `patch_mono_terraria.py`; checked with the JIT for everything, beside precompiled code, and with Calamity not
  precompiled. The practice player now places dirt in front of a dirt wall and looks through the mods' lists.
  Not known: whether his app ran in JIT mode, and why there some of Calamity's code had no precompiled version.
- Open: with `TERRARIA_AOT_MODS=/none` (Calamity only in the interpreter, which the app never does) the game ends
  without a word while it makes a world.
- Reading the game's code: `tModLoader.dll` from its public release with the Python packages dnfile and dncil.
- Kit: run 52887753885, commit 02de3ff. Not tested by anyone yet: a real controller, and any of this on a real iPhone.
- Tests: `what=controls` for all of it with a finger and a pretend controller; in the game the practice
  player checks the buttons, jumps, climbs a rope, builds and digs with the magnifier, and plays with a
  second pretend controller that is plugged in, pulled out and plugged in again.

### Memory

iOS closes the app at about 3.5 GB. Measured on ARM Linux, blank stand-ins for Terraria's own art:

| | At the menu | In a world |
|---|---|---|
| No mods | 0.9 GB | 1.2 GB |
| Calamity | 3.6 GB | - |
| Calamity, pixel art kept at half size | 2.7 GB | 2.5 GB |

Since then counted the way iOS does, without what is only a copy of a file (Calamity, half size):

| | Highest, while the mods load | At the menu | Making a medium world | In it |
|---|---|---|---|---|
| Before | 2.9 GB | 2.4-2.6 GB | 2.6 GB | 2.2 GB |
| With `Host/Cleanup.cs` | 2.2 GB | 1.8 GB | 2.0 GB | 2.2 GB |
| ... and pictures packed until drawn | 1.6 GB | 1.1 GB | 1.4 GB | 1.5 GB |

**The phone uses more than the tests**, because its art is real: without mods 1.5 GB at the menu and
2.0 GB in a small world (from its log of December 24, before any of this), where the simulated iPhone
has 0.45 GB at the menu. So Calamity needed about 3.8 GB, and iOS closed the app while its pictures
loaded. `patch_fna3d.py` now keeps every picture packed (10,000 take 61 MB) until it is drawn, and
packs it away again after two minutes unused, or three seconds when memory is very tight.

What was in the way: .NET clears unused objects when it finds the time, and keeps the buffers that
pictures are unpacked in for reuse, up to 64 MB each and one set per thread (620 MB when Calamity has
loaded; `client-mods-heap` lists such things). `Cleanup.cs` drops both while the mods load, when they
have loaded and when the limit gets close; each time takes about 0.1 s. Terraria's own art comes on
top on the phone. console.txt has a line for every change of 0.1 GB, and after a crash iOS's report is
saved next to it at the next start (`crash-report.json`; none when iOS closed it for its memory).

`terraria/scripts/patch_fna3d.py` stores a picture at half size when every 2 x 2 block has one colour,
which is how Terraria's art is drawn: 96% of 10,000 pictures. It looks the same.

Step 1 and 2 decide whether the project works. Allow for several builds per step.

### Rules and limits

- **Precompiled code contains tModLoader's and Calamity's code**, so it must never be uploaded or
  shared, and this repository is public. GitHub can build the parts without game code; precompiling
  and packing happen on the owner's computer, as `package_ipa.py` does for
  Stardew's game files.
- **Mods are fixed when the app is packed.** Updating Calamity means packing again. A mod added on
  the phone would run interpreted (slower), and one that hooks a method not on the list wouldn't
  work properly.
- A free Apple ID means reinstalling every 7 days, as with Stardew.
- The client needs a free Mac on GitHub to be tested as an app; at busy hours that takes a while.
- One Calamity world generation step ("Irradiating one of the oceans") is about 10x slower than on
  a PC, 52-68 s. Cause not found; it only matters when making a world.
- Small worlds fail in Calamity's ShimmerShrine step, on normal .NET as well. Use medium or large.
- Now and then Calamity can't make a medium world either: its Abyss step looks upwards for ground
  without a limit and leaves the map. It depends on the seed; the game shows an error and another try
  works. 10 of 10 worlds worked on ARM Linux, on both runtimes; in the simulated iPhone seed 1234
  fails every time (Apple's sine differs in the last digit, so maps differ) and 1235 works.
