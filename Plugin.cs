// Flick Pull by Rezic - a BepInEx 5 plugin for RETUBED (Hot Dogs, Horseshoes & Hand Grenades 2 on PC VR).
//
// Point an empty hand at an item, squeeze grip to lock on, wait for the ready signal, then flick your wrist back:
// the item flies to your hand along an arc shaped by the flick and is caught if you keep holding grip.
//
// It only uses the game's own assemblies (Footlong*.dll) and Unity, never RETUBED's own code (PortTest.*). What
// can be pulled, and from how far, follows the game's own distance grab where the mod can read it (GameApi.cs).
//
// Files: Plugin.cs (settings), GameApi.cs (the game's rules, found by reflection), FlickPull.cs (the per-hand
// state machine), Targeting.cs (what the hand points at), Flight.cs (the flick, the flight, the catch),
// Feedback.cs (beam, haptics, sound), Highlight.cs (the item highlight), SettingsPage.cs (the in-game tab).

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

[assembly: System.Reflection.AssemblyCompany("Rezic")]
[assembly: System.Reflection.AssemblyTitle("Flick Pull")]
[assembly: System.Reflection.AssemblyVersion(FlickPull.FlickPullPlugin.Version + ".0")]
[assembly: System.Reflection.AssemblyDescription("Point at an item, squeeze grip, flick your wrist: the item flies to your hand.")]

namespace FlickPull
{
    public enum Sensitivity { Low, Medium, High }

    [BepInPlugin(Guid, "Flick Pull", Version)]
    public sealed class FlickPullPlugin : BaseUnityPlugin
    {
        public const string Guid = "flickpull.retubed";
        public const string Version = "1.3.0"; // keep in step with manifest.json

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<Sensitivity> FlickSensitivity;
        internal static ConfigEntry<float> LockTime;
        internal static ConfigEntry<float> MinDistance;
        internal static ConfigEntry<bool> AutoCatch;
        internal static ConfigEntry<bool> PullStacks;
        internal static ConfigEntry<float> FlightGuidance;
        internal static ConfigEntry<bool> ShowBeam;
        internal static ConfigEntry<bool> Highlight;
        internal static ConfigEntry<bool> Sound;
        internal static ConfigEntry<float> MaxMass;
        internal static ConfigEntry<bool> DebugLog;

        void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Point, squeeze grip, flick your wrist back: the item flies to your hand.");
            FlickSensitivity = Config.Bind("General", "Flick Sensitivity", Sensitivity.Medium,
                "How small a flick launches the item. High = the smallest flick.");
            LockTime = Config.Bind("General", "Lock Time", 0.15f,
                new ConfigDescription("Seconds an item must stay locked before a flick pulls it (the beam turns from orange to green meanwhile).",
                    new AcceptableValueRange<float>(0.05f, 0.5f)));
            MinDistance = Config.Bind("General", "Min Distance", 0.45f,
                new ConfigDescription("Items nearer than this (metres from your hand) are not targeted; grab those normally.",
                    new AcceptableValueRange<float>(0.1f, 1f)));
            AutoCatch = Config.Bind("General", "Auto-Catch", true,
                "Catch the item when it reaches your hand if grip is still held. Off: squeeze again to catch it yourself.");
            FlightGuidance = Config.Bind("General", "Flight Guidance", 0.4f,
                new ConfigDescription("How set the flight is. 1 = locked: a fixed arc that always reaches your hand, whatever is in the way. " +
                    "0 = free: a real throw that goes where the flick sends it. In between: thrown, then curved back and guided to your hand.",
                    new AcceptableValueRange<float>(0f, 1f)));
            PullStacks = Config.Bind("General", "Pull Stacks", true,
                "Pull nearby items of the same kind (loose rounds, for example) along with the one you point at, picked the way the game's own distance grab picks them.");
            ShowBeam = Config.Bind("General", "Show Beam", true, "Draw a line to the item you are pointing at: orange to green while locking, green when ready to pull.");
            Highlight = Config.Bind("General", "Highlight", true, "Tint the item you are pointing at, in the beam's colours.");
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
