# Tail Tailor

A [Dalamud](https://github.com/goatcorp/Dalamud) plugin for FINAL FANTASY XIV that cuts a hole for your tail into the top and bottoms you wear, with a hem, ring, stitches or a ribbon bow around it. It works on any outfit, modded or not, and shows whichever body mod you have installed.

Nothing has to be prepared per outfit. The changed models are made on your PC when you change gear, from the gear, body and tail you have.

![The settings window](docs/window.png)

> [!IMPORTANT]
> **All of the code in this repository, and this README, was written by Claude, Anthropic's AI model.** The repository's owner came up with the idea, decided how it should behave, and tested it in the game. If you review, reuse or build on this code, please do so with that in mind.

- [Install](#install)
- [Using it](#using-it)
- [How it works](#how-it-works)
- [Together with Clothing Damage](#together-with-clothing-damage)
- [Limits](#limits)
- [Removing it](#removing-it)
- [For developers](#for-developers)
- [Credits and licence](#credits-and-licence)

## Install

You need [XIVLauncher](https://goatcorp.github.io/) with Dalamud, and [Penumbra](https://github.com/xivdev/Penumbra).

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this link, press **+**, and save:

   ```
   https://raw.githubusercontent.com/SkulledRabbit/FFXIVmods/main/repo.json
   ```

   It holds [all of my plugins](https://github.com/SkulledRabbit/FFXIVmods), and you choose which to install.
3. Type `/xlplugins`, search for **Tail Tailor**, and install it.

Optional:

| Plugin | What it adds |
|---|---|
| Lightless Sync or Sundouleia | Players you are paired with see the hole |
| Glamourer | Helps the sync plugins notice changes |
| [Clothing Damage](https://github.com/SkulledRabbit/ClothingDamage) | Tears the gear that already has its hole |

**Installed it as a dev plugin before?** Remove it from your dev plugins first, or both will run at once.

## Using it

`/tailtailor` opens the settings. Holes are on from the start, so changing gear is enough to see one.

| Command | What it does |
|---|---|
| `/tailtailor` | Open or close the settings |
| `/tailtailor on`, `off` | Switch all holes on or off |
| `/tailtailor redo` | Make the holes again, for after changing a mod |
| `/tailtailor report` | Write technical details to `/xllog` |

| Tab | What's in it |
|---|---|
| **All gear** | How holes look on everything |
| **This top**, **These bottoms** | Settings for the piece you're wearing only, or no hole in it at all |
| **Options** | Sharing, when to make holes, pieces with their own settings, and help with problems |

| Page | What's in it |
|---|---|
| **Hole** | Round, square, drop, slit or heart; size; turn; ragged edge |
| **Border** | None, hem, piping or ring, with width, thickness, material and colour |
| **Stitching** | Running stitch, whipstitch, cross-stitch or studs |
| **Ribbon** | A small or big bow, with its size, fullness, loose ends, position, material and colour |

**Moving things.** The upright slider, the one below the picture, and dragging in the picture all move the hole. On the **Ribbon** page they move the bow instead. Right-click a slider to reset it, Ctrl+click to type a number.

**Preview, Apply and Discard.** Your character shows changes a moment after you make them. This is a preview: its files stay out of Penumbra's mod folder, where sync plugins look for files, so they shouldn't be uploaded while you're still trying things. **Apply** keeps the changes and shares them once. **Discard** goes back to how it was. During a preview, paired players may see that gear without its hole.

## How it works

```mermaid
flowchart TD
    A[You change your top or bottoms] --> B[Penumbra says which files belong to them]
    B --> C[The tail is followed to where it leaves the cloth]
    C --> D[The hole is cut, body is fitted underneath]
    D --> E[Border, stitches and bow are built on the cloth]
    E --> F[The changed model is saved to a file]
    F --> G[Penumbra is told to use that file]
    G --> H[Only that gear slot is reloaded]
    G --> I[Sync plugins share the file]
```

### 1. Noticing a change of gear

Every ten frames, the plugin compares a few numbers with the last ones it saw: the model numbers of your top and bottoms, your race and your tail. Nothing else happens until one of them differs or you change a setting.

After a change it waits at least 0.4 seconds and until the new models have loaded, but not much longer than 3 seconds. For a moment during a change, the game still shows the old model for the new gear.

The last 12 pieces are remembered. Their files stay in place, so putting one on again shows its hole right away.

### 2. Finding the files

The plugin asks Penumbra which files belong to the gear, the tail, the bare body and the materials of your character. This is why it works with any body, tail or outfit mod. Original game files are read through Dalamud. No mod file is ever changed.

Two things are read from the character itself:

- **Hidden parts.** Many pieces have parts that only some versions of them show. Parts that are off are not taken for cloth.
- **Shapes.** Gear can have second versions of some areas, such as a narrower waist, that the game switches on so that pieces fit together. The ones that are on near the tail are made permanent in the changed model. Without that, points added by cutting would stay behind, and whole triangles would sink into the layer beneath.

Gear is often made for another race or gender than yours, and the game reshapes it when you put it on. The tail and the body have to go through the same change backwards to end up in the right place, so the plugin uses the game's own table for that.

### 3. Finding where the tail comes out

All tails hang from the same chain of bones. The plugin takes the average position of the points that follow each bone, and draws a line through them, from inside the body along the first 25 cm of the tail. Anything else in the file, such as ears that some tail mods bring along, is ignored.

- Where the line leaves the cloth is where a hole is needed. A piece with several layers can get up to three. Layers less than 2 cm apart along the tail share one.
- If the line misses the cloth but the side of the tail doesn't, such as at a low waistband, the hole goes there.
- **Fit it to my tail** also looks at every edge of the tail model that passes through the cloth. The hole is centred on those points and made as large as they are, plus **Room around it**. The outermost 6% on each side don't count, so that a stray tuft of fur can't make the hole huge.

Characters without a tail, or with **From my lower back** chosen, use a line straight back from the upper part of the hips.

The hole then lies in a flat plane that faces the way the cloth around it does. Moving it follows the cloth in steps of 2 cm.

### 4. Cutting the hole

1. The shape is an outline of 200 points. A ragged edge moves each of them by random noise.
2. For any point in space, the plugin can work out how far it is from that outline.
3. Triangles near the edge are split until they are small enough to follow it. The remaining edges are split exactly where the outline crosses them, and every triangle inside is removed.
4. Scraps smaller than 1 cm² that are no longer attached to anything are removed.
5. The cloth around the cut gets an inside surface, 3 cm wide, and a thin rim, so it looks like fabric and not like paper seen from one side. Cloth with a sewn-in lining already has an inside and doesn't get another.

New vertices take on blended positions, texture coordinates, colours and bone weights from their neighbours, so the cloth moves and looks like the original.

### 5. Fitting the body underneath

Clothes in this game are often smaller than the body beneath them, which would make skin poke through around the hole.

- Skin that would stick out is moved inwards until it sits 3 mm under the innermost layer of cloth, and then smoothed.
- If there is only a single layer of cloth near the hole, it is also moved out a little to lie on the skin. This is never done where there are several layers, including the other piece you wear, because moving one could push it through another.
- Skin close beneath cloth takes on the bone weights of that cloth, so both move together.
- Only the skin that can be seen through the hole is added. The rest of the outfit's own skin stays as it was made.

### 6. Top and bottoms together

Only the **outermost** hole gets a border, stitches and a bow. Holes in the layers and pieces beneath are plain and 4 mm larger all round, so that their edges don't show. Shirts can be tucked in, so the outer piece isn't always the top. The plugin puts both into the same shape and compares where the tail leaves them.

The bow is decided separately. It goes onto whichever piece is on the outside **where the bow is**. That can be a jacket the tail doesn't even touch, over trousers that have the hole. Its status then says **Carries the bow**.

### 7. Border and stitches

These are real geometry, not textures. The outline of the hole is laid onto the cloth point by point, and a profile is drawn along it: a flat band for a hem, a tube for piping and rings. Every stitch is a short thread that comes up out of the cloth and goes back in, and studs are small domes. The number of stitches is adjusted so that they go round evenly.

Where cloth ends, such as at a waistband, the border ends too. All of it takes its bone weights from the cloth beneath and moves with it.

### 8. The bow

The small bow is one ribbon tied once. The big bow has two pairs of loops, folds that run out of the knot, and two pairs of split ends. Both are thin surfaces with two sides, worked out from formulas for the size, fullness and ends you choose.

**Where it goes:**

- **Follow the hole** puts it just outside the border, on top unless you change **Around the hole**.
- Otherwise it has a place of its own, which starts at the top edge of the hole. It's measured from where the hole is *without* being moved, so that moving the hole leaves the bow alone.

A place of its own is a height and a distance to the side. The distance is turned into an angle around the body. From the middle of the hips, at that height, a line is sent outwards in that direction, and the bow goes onto the outermost cloth it meets. Anything beyond a gap of more than 6 cm, such as a sleeve, doesn't count.

**How it lies:** the knot and loops are stiff. They lean the way the cloth does on the whole, go up over whatever is in their way, and move with the knot. The loose ends follow the cloth and move with it. The bow doesn't swing like real fabric.

### 9. Colours

**Same as the cloth** gives a trim the texture coordinates of the cloth beneath it, so it has the same pattern and dyes.

For a colour of its own, the plugin copies the material of the gear and replaces its table of colours with one single colour, with values for shine, roughness and metal that suit fabric, leather, metal or glow. Dyes are switched off in that copy. If the material has a texture for colours, a small white one takes its place. This works for the two materials nearly all gear uses. On anything else, such as sheer cloth, the trim looks like the cloth instead, and the status says so.

### 10. Showing it in game

The changed model is saved to a file, and Penumbra is told to use it through a **temporary mod**. That's a feature of Penumbra for other plugins. It isn't saved, doesn't change your mod settings, and is gone when the plugin or the game closes.

Then only that gear slot is loaded again. The old model stays visible until the new one is ready, so your character doesn't blink. If the game doesn't show the new model after about 240 frames, a full redraw is used, but never in combat. You can turn that off.

Cutting and fitting run in the background to keep the game smooth. They always start from the untouched original, never from a model this plugin made.

### 11. Sharing with other players

This plugin sends nothing over the internet itself. Sync plugins share files they find in Penumbra's mod folder, so applied models are kept there, in a folder called `TailTailor Files`. Penumbra may list it as **Tail Tailor (files)**. There is nothing in it to enable.

- Players see it if you're paired with them in one of those plugins. They don't need this one.
- Previews are kept in the plugin's own settings folder instead, and go back to the same files as before when you discard them.
- Files are deleted once they've been unused for a few minutes, or when the plugin next starts. File names tell game clients apart, so running two characters on one PC is fine.

### What it reads and writes

| Reads | Writes |
|---|---|
| Your character's race, tail, skeleton and worn gear | Changed models and materials, in Penumbra's mod folder or its own settings folder |
| Whether you're in combat | Its settings |
| Gear, body, tail and material files | Temporary Penumbra changes |

It makes no web requests, sends nothing to the game's servers and presses no buttons for you.

## Together with Clothing Damage

Both can run at once. Tail Tailor gives its changes a lower priority in Penumbra, so Clothing Damage finds the gear with its hole already made and tears that. Repairing brings back the version with only the hole.

- If you change the hole while a piece is torn, you see it after that piece is repaired.
- If a piece is already torn when Tail Tailor first sees it, the hole comes after the repair.
- On outfits that are tighter than your body and have several layers, skin can come through in a ring around the hole while the piece is torn.
- Repair your gear before turning Tail Tailor off. Until then, a torn piece may still ask for its border material.

## Limits

- **Big game patches break it for a while.** It has to be checked and rebuilt when Dalamud moves to a new API level.
- **Penumbra needs a collection** for your character. The empty collection can't be used.
- **Others in the same collection** who wear the same gear get the hole too. Give your character a collection of its own to avoid that.
- **The tail is measured in its resting pose.** If your idle pose holds it elsewhere, move the hole a little.
- **The picture shows a general body**, not yours. The hole and bow are where they belong relative to each other, but not always relative to the waist and hips drawn there.
- **Changing mods while wearing them:** press **Redo** to pick up the new version, or turn on **Also when I change mods in Penumbra**.
- **A bow can't go onto a piece whose holes are switched off.**

Third-party tools are against the game's terms of service. Use this at your own risk.

If something looks wrong, press **Copy report** in **Options** and include the text in an issue. It contains gear numbers, file names and folders, and plugin versions, but not your character's name. **Save outfit files** also puts the models you're wearing into one zip. That zip contains files from your mods, so only pass it on if their authors allow it.

## Removing it

1. Uninstall it in `/xlplugins`. Your gear goes back to normal.
2. Delete **Tail Tailor (files)** in Penumbra, or the folder `TailTailor Files` in your mod folder.

## For developers

Building needs the .NET 10 SDK and a Dalamud installation:

```
dotnet build TailTailor -c Release
```

On other systems, add `-p:DalamudLibPath=/path/to/dalamud/` with the slash at the end.

| File | Contents |
|---|---|
| `Plugin.cs`, `Config.cs`, `Looks.cs` | Start-up, commands, settings, drafts of settings |
| `Ui.cs`, `Picture.cs`, `SettingsWindow.cs` | The window and the picture in it |
| `Tailor.cs` | Notices changes of gear and keeps the character up to date |
| `Game.cs` | Everything that talks to the game and to Penumbra |
| `Store.cs` | Where changed models are kept and when they are deleted |
| `Core/Tail.cs` | Finding the tail and where holes go |
| `Core/Shape.cs`, `Core/Style.cs` | Outlines of holes, and everything that can be set |
| `Core/Cutter.cs` | Cutting the cloth |
| `Core/Garment.cs`, `Core/Body.cs` | Putting a changed piece together, fitting the body |
| `Core/Pair.cs` | Which of two pieces gets the border and the bow |
| `Core/Trims.cs`, `Core/Bows.cs` | Borders, stitches, studs and bows |
| `Core/Material.cs` | Coloured copies of materials |
| `Core/Reshape.cs` | Converting models between races |
| `Core/Mdl.cs`, `Core/Geometry.cs` | Reading and writing models, geometry helpers |

**To release a new version**, raise `<Version>` in `TailTailor/TailTailor.csproj`, add a section with the same number to `CHANGELOG.md`, and push. The workflow in `.github/workflows/release.yml` builds it, creates the release, and updates `repo.json`. Players then get the update in the plugin installer.

## Credits and licence

- Code and documentation written by **Claude** (Anthropic).
- Based on [Clothing Damage](https://github.com/SkulledRabbit/ClothingDamage), up to its version 0.8.2.0. Reading and writing models, cutting, body fitting, race shapes, file storage and talking to Penumbra come from there and were changed for this plugin in December 2026. Finding the tail, outlines, borders, bows, materials, the window and the handling of gear changes are new.
- [Dalamud](https://github.com/goatcorp/Dalamud), [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs) and [Lumina](https://github.com/NotAdam/Lumina), which it is built on.
- [Penumbra](https://github.com/xivdev/Penumbra), which makes changing models possible. Its source was used to learn the format of materials and how shapes are switched on.

Licensed under the [GNU AGPL v3](LICENSE). This project isn't affiliated with Square Enix, Anthropic, or the plugins named here.

FINAL FANTASY is a registered trademark of Square Enix Holdings Co., Ltd.
