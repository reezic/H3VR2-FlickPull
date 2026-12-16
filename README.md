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
2. Squeeze and hold **grip** to lock on. The beam turns orange. You can also hold grip first and sweep your hand:
   it locks on to the first item that comes into line, and moves to another item if you sweep onto it.
3. A moment later the item is **ready**: the beam turns green, a ring appears around the item, and the controller
   pulses. Flicks before that do not count, so ordinary arm movement does not pull things by accident.
4. **Flick your wrist** toward yourself: a quick snap back or up (twisting the wrist does not count). The flick
   shapes the flight: pull straight back and the item comes straight at you; flick up and it lofts up and over into
   your hand; flick to the side and it swings that way.
5. Keep holding grip and you catch it (Auto-Catch). With Auto-Catch off, squeeze again as it arrives.

The game's own distance grab (hold **B / Y**, point, grip) still works. Flick Pull stays idle while B / Y is held, and
while your hand is close enough to grab something normally. Items can also be pulled out of storage, such as
bags and supply pods. Held items, items on your body or in your own storage, enemies and their gear, parts hinged
to something else (lids, doors, levers) and items over the mass limit are never pulled.

What can be pulled, and from how far, follows the game's own distance grab wherever Flick Pull can read its rules:
it is meant to be as strong as the game's own grab, not stronger. Items the game allows but that cannot fly (frozen
in place) go straight to your hand, as with the game's own grab. Two hands cannot pull the same item.

## Settings

The settings are on a **Flick Pull** tab in the VendOS **ConfiguR** menu, after RETUBED's own tabs. They are also
under **Settings** on RETUBED's **Mods** page.

| Setting | Default | What it does |
|---|---|---|
| Flick Pull | On | Turns the mechanic on or off. |
| Pull Range | the game's | The game's own distance-grab range. The setting (8 m, 2 to 15 m) is used only if the game's cannot be read. |
| Flick Sensitivity | Medium | How small a flick launches the item. High = the smallest flick. |
| Auto-Catch | On | Catch the item automatically if grip is still held when it arrives. |
| Show Beam | On | The line from your hand to the targeted item, and the ring when it is ready. |
| Sound | On | Plays the game's own distance-grab sound when an item is pulled. |
| Max Mass (Mods page only) | 30 kg | Heavier items cannot be pulled. |
| Debug Log (Mods page only) | Off | Writes to `LogOutput.log` why an item you point at cannot be pulled, and what you are pointing at when you squeeze grip and nothing locks on. |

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
