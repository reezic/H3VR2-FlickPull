# Flick Pull

By Rezic. Version 1.0.0.

An unofficial fan mod. Not affiliated with or endorsed by RUST LTD, RETUBED, or Valve.

## Compatibility

Built for **RETUBED 0.2.14**, game build **v200596** ("Update 2 - Patch 2"). Mods are tied to the RETUBED release:
after a RETUBED update, use a Flick Pull release made for it.

## Installing

1. In RETUBED, open the **Mods** page and check **Mods on** (the first time, RETUBED downloads BepInEx).
2. Drop `Rezic-Flick_Pull-1.0.0.zip` (or `FlickPull.dll`) on the Mods page, or press **Install...**.
3. Make sure Flick Pull is checked and press **Play**.

## What it does

Flick Pull is a BepInEx 5 plugin for [RETUBED](https://github.com/TimBuckrue/RETUBED) (Hot Dogs, Horseshoes & Hand Grenades 2 on PC VR).
It adds a point-and-flick pickup:

1. Point an empty hand at a loose item. A thin beam shows the item you are aiming at, and the controller ticks.
2. Squeeze and hold **grip** to lock on. The beam turns orange.
3. **Flick your wrist** back or up toward yourself. The item flies to your hand along an arc.
4. Keep holding grip and you catch it (Auto-Catch). With Auto-Catch off, squeeze again as it arrives.

The game's own distance grab (hold **B / Y**, point, grip) still works. Flick Pull stays idle while B / Y is held, and
while your hand is close enough to grab something normally. Held items, items on your body, items in storage
(kinematic), enemies and items over the mass limit are never pulled.

## Settings

The settings are on a **Flick Pull** tab in the VendOS **ConfiguR** menu, after RETUBED's own tabs. They are also
under **Settings** on RETUBED's **Mods** page.

| Setting | Default | What it does |
|---|---|---|
| Flick Pull | On | Turns the mechanic on or off. |
| Pull Range | 8 m | How far away items can be pulled from (2 to 15 m). |
| Flick Sensitivity | Medium | How small a flick launches the item. High = the smallest flick. |
| Auto-Catch | On | Catch the item automatically if grip is still held when it arrives. |
| Show Beam | On | The line from your hand to the targeted item. |
| Max Mass (Mods page only) | 30 kg | Heavier items cannot be pulled. |

## Building

1. In RETUBED, turn mods on once on the Mods page.
2. Open PowerShell in this folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1 "<your RETUBED folder>"
   ```

This makes `FlickPull.dll` and `Rezic-Flick_Pull-1.0.0.zip`. Rebuild after each RETUBED update.

## Problems

Check `recompdata\mods\BepInEx\LogOutput.log` for `Flick Pull loaded.` Each pull and catch is logged there too.
When you report a problem, attach that file and say which RETUBED version you have.

## Tuning

The feel is set by constants at the top of `FlickPullBehaviour` in `FlickPull.cs`:

- `ConeDegrees`: how forgiving the aim is.
- `FlickSpeed` / `FlickTurn`: the flick thresholds for each sensitivity.
- `CatchDistance`: how close the item must get to your hand to be caught.
- The flight time in `Launch` (0.45 to 1 s, longer for far items).
