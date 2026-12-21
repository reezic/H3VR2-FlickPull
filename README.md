# Flick Pull

This is an unofficial fan mod for the [RETUBED](https://github.com/TimBuckrue/RETUBED) port of the Quest version of H3VR2.

&nbsp;

## What it does

Flick Pull lets you point at items and pull them toward you, similar to the gravity gloves in *Half-Life: Alyx*.

1. **Point** an empty hand at an item.
2. **Hold grip** to lock on.
3. **Flick your wrist** toward you. The item flies to your hand.
4. If **Auto-Catch** is on, keep holding grip and you catch it. If it's off, squeeze grip again as it arrives.

Flick straight back for a direct pull, or flick up to lob it in an arc.

&nbsp;

## Installing

First, you need to build the dll (or download the [latest release](https://github.com/reezic/H3VR2-FlickPull/releases), in which case just skip to the installation):

1. In RETUBED, turn mods on to install BepInEx.
2. Open PowerShell in the mod's source folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1 "<your RETUBED folder>"
   ```

This makes `FlickPull.dll` and a release zip (`Rezic-Flick_Pull-<version>.zip`).

&nbsp;

You can now install the mod:

1. In RETUBED, open the **Mods** menu.
2. Drop the `Rezic-Flick_Pull-<version>.zip` on the Mods page, or press **Install...**.
3. Make sure Flick Pull is checked and press **Play**.

Updates install by themselves if **Check for updates automatically** and **Update mods automatically** are on in
RETUBED (0.2.17 or newer). Otherwise new versions show up on the Mods page. Installed version 1.1.0 or older? Remove
it on the Mods page and install the latest release once by hand; updates work from then on.

&nbsp;

## Settings

The settings are on a **Flick Pull** tab in the VendOS **ConfiguR** menu, after RETUBED's own tabs. They are also
under **Settings** on RETUBED's **Mods** page.

| Setting | Default | What it does |
|---|---|---|
| Flick Pull | On | Turns the mechanic on or off. |
| Flick Sensitivity | Medium | How small a flick launches the item. High = the smallest flick. |
| Lock Time | 0.15 s | How long an item must stay locked before a flick pulls it. The beam fades from orange to green meanwhile. In-game: 0.05 to 0.3 s; on the Mods page any value from 0.05 to 0.5 s. |
| Min Distance | 0.45 m | Items nearer to your hand than this aren't targeted, so you grab them normally. In-game: 0.15 to 0.6 m; on the Mods page any value from 0.1 to 1 m. |
| Flight Guidance | Guided | How set the flight is. Locked: a fixed arc that always reaches your hand. Free: a real throw that goes where your flick sends it. Guided (default): thrown, then curved back to your hand. On the Mods page any value from 0 (free) to 1 (locked). |
| Auto-Catch | On | Catch the item automatically if grip is still held when it arrives. |
| Pull Stacks | On | Nearby items of the same kind, such as loose rounds, come along with the one you pull, the same ones the game's own distance grab would take. |
| Show Beam | On | The line from your hand to the targeted item. |
| Highlight | On | Lights up the targeted item with an outline and a soft glow, in the beam's colours. |
| Sound | On | Plays the game's own distance-grab sound when an item is pulled. |
| Max Mass (Mods page only) | 30 kg | Heavier items cannot be pulled. |
| Debug Log (Mods page only) | Off | Writes to `LogOutput.log` why an item you point at cannot be pulled, and what you are pointing at when you squeeze grip and nothing locks on. |
