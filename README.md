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

You need RETUBED with mods turned on once (the Mods page installs BepInEx). No SDK is needed: RETUBED ships a C#
compiler and a .NET runtime. Open PowerShell in this folder, put your RETUBED folder in the first line, and paste the
whole script. This is the build script from RETUBED's `docs/MODDING.md`.

```powershell
$R = '<your RETUBED folder>'
$managed = "$R\recompdata\game\RETUBED_Data\Managed"
$core = "$R\recompdata\mods\BepInEx\core"
$refs = @(Get-ChildItem "$managed\*.dll") + @(Get-Item "$core\BepInEx.dll", "$core\0Harmony.dll") |
    ForEach-Object { '-r:"' + $_.FullName + '"' }
@('-nologo', '-nostdlib+', '-target:library', '-optimize+', '-langversion:9.0',
  '-nowarn:CS1701,CS1702', '-out:FlickPull.dll') + $refs + 'FlickPull.cs' | Set-Content FlickPull.rsp
$env:DOTNET_ROOT = "$R\app\dotnet"; $env:DOTNET_MULTILEVEL_LOOKUP = '0'; $env:DOTNET_ROLL_FORWARD = 'Major'
& "$R\app\dotnet\dotnet.exe" "$R\app\tools\roslyn\tasks\net6.0\bincore\csc.dll" -noconfig '@FlickPull.rsp'
```

This writes `FlickPull.dll`. Rebuild after each RETUBED update.

To make the release zip from the same folder:

```powershell
Compress-Archive -Force -Path FlickPull.dll, manifest.json, README.md -DestinationPath Rezic-Flick_Pull-1.0.0.zip
```

## Problems

Check `recompdata\mods\BepInEx\LogOutput.log` for `Flick Pull loaded.` Each pull and catch is logged there too.
When you report a problem, attach that file and say which RETUBED version you have.

## Tuning

The feel is set by constants at the top of `FlickPullBehaviour` in `FlickPull.cs`:

- `ConeDegrees`: how forgiving the aim is.
- `FlickSpeed` / `FlickTurn`: the flick thresholds for each sensitivity.
- `CatchDistance`: how close the item must get to your hand to be caught.
- The flight time in `Launch` (0.45 to 1 s, longer for far items).

## How it works

- **Aiming.** Flick Pull aims along the game's own distance-grab line. It looks for items in a cone on the game's
  hover layers and needs a clear line of sight.
- **Velocity.** Hand speed is measured in tracking space, so walking, snap-turning and teleporting are never read as
  a flick.
- **Flight.** The launch is a ballistic arc to your hand. The item is steered gently during the flight in case your
  hand moves.
- **Catching.** The catch uses the game's own `InteractionHand.ForceGrab` at the item's grab point nearest your hand.
- **Code it uses.** Only the game's own assemblies and Unity, never RETUBED's `PortTest` code. The in-game tab comes
  from RETUBED's `ConfiguR.PortPagesRequested` hook, which is part of the rebuilt game assembly. Without that hook the
  settings stay on the Mods page.
