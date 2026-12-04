# EasyPins Mod for Valheim

## Description
**EasyPins** is a quality of life mod that allows you to pin pickable items and mineable resources in an easy way. No need to open the map to place a pin. Just point at the pickable item or the ore vein and press the shortcut key that comes up in the hover text. **Default [F8]** (Configurable). Press **[F9]** to give that item a name of your own. It's that easy.

---

![Image1][thistle] ![Image2][thistlemap]

---

## More details
**EasyPins** uses the item's name that is displayed when hovering over it as the pin text (See planned features).
Placing of multiple pins on the same item will be prevented.
A configuration file will be created at first startup : BepInEx/config/**RCGaming.EasyPins.cfg**.

---

## Supported targets

| Target | Pin position | Notes |
| --- | --- | --- |
| Pickables (thistle, mushrooms, berries, ...) | The item itself | Never pins the same item twice. |
| Mineable resources (copper, tin, silver, obsidian, rock formations, ...) | Centre of the whole deposit | One pin per deposit, no matter which part of it you point at. |
| Dungeons and caves (sunken crypts, burial chambers, caves, frost caves, ...) | The location's own position | One pin per location; named after what the game calls it ("Sunken Crypt", ...). |

Mineables are not pickables in the game's own code, so they are resolved separately and their
hover text gets the same **[hotkey] Map** hint that pickables have. Detection is structural rather
than tied to a prefab name: an object counts as a resource node when it carries the game's
`Destructible` component (which is how ore deposits are built since the 1.0 update, together with
`DropOnDestroyed` and `HoverText`) or the older `MineRock5` / `MineRock` components.

Dungeons and caves are not one shared object in the game: the sunken crypt hatch is a `Door` with a
key requirement, the "enter" interaction is a `Teleport`, and cave mouths are plain walk-in
triggers. What they do share is a `Location` with an interior (`m_hasInterior`), which is what
EasyPins keys on — so aiming at the entrance, the door, or the terrain of a cave pins that cave.
The name comes from the location's own discover label, falling back to its prefab name, and can be
renamed with `F9` like anything else.

Two things worth knowing about mineable detection:

- The game's own hover detection only reports what you are pointing at when the surface is within
  5 m of your eyes. EasyPins does its own aim raycast on top of that, so you can pin a large
  deposit (or a tree, or a rock) from up to **MaxPinDistance** (default 10 m) instead.
- Ore veins that are still buried (silver in particular) are hidden behind terrain, so the aim ray
  hits the ground instead of the vein. In that case EasyPins pins the closest mineable within
  **MineableSearchRadius** (default 6 m) of the spot you aimed at. Set that to `0` to disable it.

---

## Configuration

| Section | Key | Default | Meaning |
| --- | --- | --- | --- |
| Hotkeys | `HotKey` | `F8` | Key that places the pin for the hovered object. |
| Hotkeys | `RenameKey` | `F9` | Key that opens the custom pin name box for the hovered object. |
| General | `ModEnabled` | `true` | Enable or disable the mod. |
| General | `EnableMineables` | `true` | Also allow pinning ore veins and other large mineables. |
| General | `MaxPinDistance` | `10` | Maximum distance (meters) between you and the spot you are pinning. |
| General | `MineableSearchRadius` | `6` | Radius (meters) used to find a mineable hidden behind the point you aimed at. `0` disables it. |
| General | `EnableDungeons` | `true` | Also allow pinning dungeon and cave entrances. |

---

## Custom pin names

Point at an item and press **[F9]** (configurable) to open a text box with the name the pin would
get. Change it to anything up to **40 characters** and confirm; from then on `F8` uses that name for
that item, everywhere:

- names are stored per *item type*, so naming a tin deposit "Tin" names every tin deposit,
- submitting the game's own name (or an empty box) removes the custom name again,
- if a pin for that item is already on the map, renaming updates it too.

Names are kept in `BepInEx/config/RCGaming.EasyPins.customnames.txt`, one `key<TAB>name` line per
item, which you can edit by hand:

```
# Format: <item key><TAB><pin name>
pickable:$item_thistle	Thistle field
mine:MineRock_Tin	Tin by the shore
```

This file is deliberately separate from `RCGaming.EasyPins.cfg`: BepInEx owns and rewrites that
file, while this is a list you may want to edit yourself. Missing lines simply mean "use the game's
name", so deleting a line is a valid way to reset an item.

---

## Planned features

- **More points of interest**: Extending the functionality beyond pickables, mineables and dungeons.

---

### Installation
1. Place **EasyPins.dll** file into your Valheim's **BepInEx/plugins** folder.
2. Please see the requirements section below. You need **BepInExPack**.
3. Start the game, and the mod will load automatically.

---

### Building
The project references the game's own assemblies. By default it looks for Valheim at
`D:\SteamLibrary\steamapps\common\Valheim`; point it somewhere else by passing the install
directory to MSBuild:

```
msbuild EasyPins.csproj /p:ValheimDir="C:\Program Files (x86)\Steam\steamapps\common\Valheim"
```

#### Linux / macOS

`dotnet build` alone cannot build this project outside Windows, because it targets .NET
Framework 4.8 and needs the BepInEx assemblies. Use the helper script instead:

```
./build.sh                      # finds Valheim through Steam, builds Debug
./build.sh -c Release           # Release build
./build.sh --install            # build and copy EasyPins.dll into BepInEx/plugins
./build.sh --install-bepinex    # unpack BepInEx into the game folder (Steam launch option below)
```

It needs `dotnet` (SDK 6+), `curl` and `unzip`. On the first run it downloads BepInEx
`5.4.23.6` and the .NET Framework 4.8 reference assemblies once into `.tools/` (git-ignored), so
subsequent builds are offline and fast. The output is `bin/<Configuration>/EasyPins.dll` — only the
plugin is produced, the game's own assemblies are not copied because all references are
`Private=false`.

Options: `--valheim-dir`, `--bepinex-core`, `--net48-refs`, `--configuration`, `--help`.

#### Running it on Linux

1. If BepInEx is not installed yet: `./build.sh --install-bepinex`. It unpacks BepInEx
   (UnityDoorstop `run_bepinex.sh`) into the game folder **and** fills in the game executable in
   that script, so it no longer complains about `executable_name`.
2. Start the game in one of these ways:
   - Steam → Valheim → Properties → Launch Options: `./run_bepinex.sh %command%` (recommended,
     this also keeps the Steam API working), or
   - from a terminal: `cd <valheim dir> && ./run_bepinex.sh`.
3. Put the plugin in place with `./build.sh --install`, start the game, and press `F8` while
   pointing at a pickable or an ore vein.

BepInEx's log is `<valheim dir>/BepInEx/LogOutput.log`; it lists `RCGaming.EasyPins` when the mod
loaded. Drop the DLL into `<valheim dir>/BepInEx/plugins` to update it.

If Valheim refuses to start at all, check that the game is really the native Linux build
(`<valheim dir>/valheim.x86_64`). With the Proton/Windows build you would need the Windows BepInEx
and a `WINEDLLOVERRIDES="winhttp=n,b" %command%` launch option instead.

---

## Requirements

- [BepInExPack Valheim](https://thunderstore.io/c/valheim/p/denikson/BepInExPack_Valheim/)

---

<!--Image links from Github-->
[thistle]: https://github.com/roboriaan/Valheim-EasyPins/blob/main/img/Img1.png
[thistlemap]: https://github.com/roboriaan/Valheim-EasyPins/blob/main/img/Img1a.png
