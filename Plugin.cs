// Flick Pull 1.0.0 by Rezic - a BepInEx 5 plugin for RETUBED (Hot Dogs, Horseshoes & Hand Grenades 2 on PC VR).
//
// Point an empty hand at an item, squeeze grip to lock on, wait for the ready signal, then flick your wrist back:
// the item flies to your hand along an arc shaped by the flick and is caught if you keep holding grip.
//
// It only uses the game's own assemblies (Footlong*.dll) and Unity, never RETUBED's own code (PortTest.*). What
// can be pulled, and from how far, follows the game's own distance grab where the mod can read it (GameApi.cs).
//
// Files: Plugin.cs (settings), GameApi.cs (the game's rules, found by reflection), FlickPull.cs (the per-hand
// state machine), Targeting.cs (what the hand points at), Flight.cs (the flick, the flight, the catch),
// Feedback.cs (beam, reticle, haptics, sound), SettingsPage.cs (the in-game tab).

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

[assembly: System.Reflection.AssemblyCompany("Rezic")]
[assembly: System.Reflection.AssemblyTitle("Flick Pull")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyDescription("Point at an item, squeeze grip, flick your wrist: the item flies to your hand.")]

namespace FlickPull
{
    public enum Sensitivity { Low, Medium, High }

    [BepInPlugin(Guid, "Flick Pull", "1.0.0")]
    public sealed class FlickPullPlugin : BaseUnityPlugin
    {
        public const string Guid = "flickpull.retubed";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<Sensitivity> FlickSensitivity;
        internal static ConfigEntry<bool> AutoCatch;
        internal static ConfigEntry<bool> ShowBeam;
        internal static ConfigEntry<bool> Sound;
        internal static ConfigEntry<float> MaxMass;
        internal static ConfigEntry<bool> DebugLog;

        void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Point, squeeze grip, flick your wrist back: the item flies to your hand.");
            Range = Config.Bind("General", "Pull Range", 8f,
                new ConfigDescription("Fallback only: Flick Pull uses the game's own distance-grab range. This value is used if that cannot be read.",
                    new AcceptableValueRange<float>(2f, 15f)));
            FlickSensitivity = Config.Bind("General", "Flick Sensitivity", Sensitivity.Medium,
                "How small a flick launches the item. High = the smallest flick.");
            AutoCatch = Config.Bind("General", "Auto-Catch", true,
                "Catch the item when it reaches your hand if grip is still held. Off: squeeze again to catch it yourself.");
            ShowBeam = Config.Bind("General", "Show Beam", true, "Draw a line to the item you are pointing at, and a ring around it when it is ready to pull.");
            Sound = Config.Bind("General", "Sound", true, "Play the game's distance-grab sound when an item is pulled.");
            MaxMass = Config.Bind("Advanced", "Max Mass", 30f,
                new ConfigDescription("Heavier items (kg) cannot be pulled.", new AcceptableValueRange<float>(1f, 200f)));
            DebugLog = Config.Bind("Advanced", "Debug Log", false,
                "Write to LogOutput.log why items you point at cannot be pulled, and what you point at when nothing locks on.");

            // its own object: some games hide or destroy the BepInEx manager object
            var go = new GameObject("FlickPull");
            DontDestroyOnLoad(go);
            go.AddComponent<FlickPullBehaviour>();
            go.AddComponent<FlickPullPage>();
            Log.LogInfo("Flick Pull loaded.");
        }
    }
}
