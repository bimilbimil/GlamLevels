# Glam Levels

![Glam Levels icon](glamlevels.png)

Automatically saves your Penumbra mod priorities when you apply a Glamourer design, and restores them instantly when priorities drift.

## The problem it solves

You have multiple Glamourer designs, each depending on specific mods winning priority conflicts in Penumbra. Switching between designs (or installing new mods) reshuffles those priorities, breaking your looks. Fixing them manually every time is tedious.

**Glam Levels handles this automatically.**

## Requirements

- [Glamourer](https://github.com/Ottermandias/Glamourer)
- [Penumbra](https://github.com/xivdev/Penumbra)

## Installation

Add the following URL to Dalamud's custom plugin repositories:

```
https://raw.githubusercontent.com/bimilbimil/GlamLevels/main/repo.json
```

## How it works

**First apply** — When you apply a Glamourer design to your character for the first time, Glam Levels saves a snapshot of your current Penumbra mod priorities under the design's name.

**Priorities drift** — After switching designs, installing new mods, or reshuffling priorities for another look, your saved design may no longer render correctly.

**Fix it** — Apply the Glamourer design again, then run `/glamlevel fix` (or click **Fix**). Glam Levels puts every enabled mod back to the priority it had for that design and redraws your character so the result shows right away. Mods installed after the snapshot was taken are pushed to priority -999 so they can't interfere.

**Changed your mind?** — If you've intentionally adjusted priorities and want to update the saved snapshot, run `/glamlevel update` (or click **Update**).

## How designs are recognised

Glamourer doesn't report which design is applied, so Glam Levels compares your character's equipment with every saved design. A design matches when every armour and accessory slot it applies is exactly what you're wearing. Dyes and glasses help tell similar designs apart.

**Weapons are ignored for matching**, because Glamourer skips a design's weapon when it doesn't fit your current job. A design's weapon only counts when you're on a job that can use it, to tell apart designs that differ only by weapon.

Only designs applied to **your own character** are tracked. Looks applied to other players (by sync plugins), to GPose actors, or to minions are ignored.

### When two designs look the same

If several designs have exactly the same gear, Glam Levels can't tell which one you applied. It saves the snapshot with a date name like `Design 06/28 15:30` and lists the candidates in chat. While that design is still applied, either:

- Open `/glamlevel` and pick the right design from the **Identify...** dropdown next to the date-named entry.
- Or run `/glamlevel identify <design name>`.

If a snapshot with that design's name already exists, the date-named one is merged into it: the existing snapshot keeps its saved priorities and is linked to the design from then on.

Looks that don't match any saved design — a customization-only design, a look pasted from the clipboard — aren't saved automatically. Use `/glamlevel save <name>` for those.

## Commands

| Command | Description |
|---|---|
| `/glamlevel` | Open or close the Glam Levels window |
| `/glamlevel fix` | Restore priorities for the currently applied design |
| `/glamlevel fix <name>` | Restore priorities for a specific saved design |
| `/glamlevel update [name]` | Replace the current (or named) design's saved priorities with the current ones |
| `/glamlevel identify <name>` | Link the currently applied, unidentified snapshot to a Glamourer design |
| `/glamlevel rename "<old>" "<new>"` | Rename a saved snapshot |
| `/glamlevel list` | List all saved design snapshots |
| `/glamlevel save <name>` | Manually save the current priorities under a custom name |
| `/glamlevel delete <name>` | Delete a saved snapshot |

Names with spaces work as-is, e.g. `/glamlevel fix Summer Outfit`. `rename` needs quotes around names that contain spaces.

If your gear has changed since you applied the design (a gearset change, for example), `fix` and `update` fall back to the design you applied last.

## UI

Open the window with `/glamlevel`. Snapshots are listed alphabetically; use the filter box to find one. The design you applied last is marked **(applied)**. Each row has:

- **Fix** — restore priorities for that design
- **Update** — replace the snapshot's priorities with the current ones
- **Identify...** — shown for snapshots not linked to a design; pick the Glamourer design it belongs to
- **~** — unlink the snapshot from its design (hold Ctrl+Shift). It is re-linked the next time the design is applied.
- **X** — delete the snapshot (hold Ctrl+Shift)

**Snapshot colors:**
- **Yellow** — no fingerprint yet. It is filled in the next time you apply the design (unlinked snapshots need Identify... first).
- **Red** — the Glamourer design no longer exists. Safe to delete.

At the bottom of the window:
- **Redraw character after Fix** — redraw through Penumbra after restoring, so you don't need Redraw Self. On by default.
- **Reset All Fingerprints** (hold Ctrl+Shift) — unlink every snapshot at once. Each is re-linked when its design is next applied.

## Edge cases

- **Only enabled mods are changed.** Disabled mods don't affect how you look, so Fix leaves them alone. This avoids creating Penumbra settings for mods you never configured.
- **New mods installed after a snapshot was taken** are pushed to priority -999 when enabled, so they can't conflict with the original design.
- **Mods that existed at snapshot time with priority 0** are reset back to 0, even if another design moved them higher.
- **Deleted mods** are reported as "no longer installed" and skipped.
- **Inherited collections** — if a drifted mod's settings come from a parent collection, fixing it gives your character's collection its own copy of that mod's settings (this is how Penumbra stores a different priority).
- **Temporary settings** — Glamourer can apply a design's associated mods as temporary Penumbra settings, which override the normal priority. Glam Levels restores the normal priority and tells you when temporary settings still override it; re-applying the design in Glamourer refreshes them.
- **Collections** — a snapshot is restored into the collection it was saved from. If your character now uses a different collection, Fix tells you; use Update to re-save the design from your current collection.
