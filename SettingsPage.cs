// The in-game settings tab (VendOS > ConfiguR), built with the game's own row prefabs through RETUBED's
// ConfiguR.PortPagesRequested hook. If a RETUBED version lacks the hook, the settings stay on the Mods page.

using System;
using System.Collections;
using System.Collections.Generic;
using Footlong.VendOS.UI;
using UnityEngine;
using ConfiguRApp = Footlong.VendOS.ConfiguR.ConfiguR;

namespace FlickPull
{
    public sealed class FlickPullPage : MonoBehaviour
    {
        const string Key = "flickpull";
        const string Title = "Flick Pull";
        static readonly string[] SensitivityLabels = { "Low", "Medium", "High" };
        static readonly float[] LockTimes = { 0.05f, 0.1f, 0.15f, 0.2f, 0.3f };
        static readonly string[] LockTimeLabels = { "0.05 s", "0.1 s", "0.15 s", "0.2 s", "0.3 s" };
        // left = locked arc, right = free throw, as on the slider
        static readonly float[] Guidances = { 1f, 0.7f, 0.4f, 0.2f, 0f };
        static readonly string[] GuidanceLabels = { "Locked", "Firm", "Guided", "Loose", "Free" };
        static readonly float[] MinDistances = { 0.15f, 0.25f, 0.35f, 0.45f, 0.6f };
        static readonly string[] MinDistanceLabels = { "0.15 m", "0.25 m", "0.35 m", "0.45 m", "0.6 m" };
        const float DisabledAlpha = 0.35f;

        readonly List<Component> dependents = new List<Component>();

        IEnumerator Start()
        {
            // subscribe after RETUBED's own pages have subscribed, so this tab comes after theirs
            yield return null;
            yield return null;
            try
            {
                ConfiguRApp.PortPagesRequested += Build;
            }
            catch (Exception e)
            {
                FlickPullPlugin.Log.LogInfo("no in-game settings tab (settings are on the Mods page): " + e.Message);
            }
        }

        void Build(ConfiguRApp c)
        {
            dependents.RemoveAll(x => x == null);
            GameApi.Init();
            c.PortAddPage(Key, Title);

            var on = c.PortAddRow(Key, c.PortTogglePrefab);
            on.SetValues("Flick Pull", "Off", "On", () => FlickPullPlugin.Enabled.Value ? 1f : 0f);
            on.OnChange.AddListener(v =>
            {
                if (FlickPullPlugin.Enabled.Value == v) return;
                FlickPullPlugin.Enabled.Value = v;
                UpdateStates();
            });

            var sens = c.PortAddRow(Key, c.PortFixedSliderPrefab);
            sens.SetOptions("Flick Sensitivity", SensitivityLabels, () => (int)FlickPullPlugin.FlickSensitivity.Value);
            sens.OnChange.AddListener(i =>
            {
                var s = (Sensitivity)Mathf.Clamp(i, 0, 2);
                if (FlickPullPlugin.FlickSensitivity.Value != s) FlickPullPlugin.FlickSensitivity.Value = s;
            });

            var lockTime = c.PortAddRow(Key, c.PortFixedSliderPrefab);
            lockTime.SetOptions("Lock Time", LockTimeLabels, () => Nearest(LockTimes, FlickPullPlugin.LockTime.Value));
            lockTime.OnChange.AddListener(i =>
            {
                float v = LockTimes[Mathf.Clamp(i, 0, LockTimes.Length - 1)];
                if (!Mathf.Approximately(FlickPullPlugin.LockTime.Value, v)) FlickPullPlugin.LockTime.Value = v;
            });

            var minDistance = c.PortAddRow(Key, c.PortFixedSliderPrefab);
            minDistance.SetOptions("Min Distance", MinDistanceLabels, () => Nearest(MinDistances, FlickPullPlugin.MinDistance.Value));
            minDistance.OnChange.AddListener(i =>
            {
                float v = MinDistances[Mathf.Clamp(i, 0, MinDistances.Length - 1)];
                if (!Mathf.Approximately(FlickPullPlugin.MinDistance.Value, v)) FlickPullPlugin.MinDistance.Value = v;
            });

            var guidance = c.PortAddRow(Key, c.PortFixedSliderPrefab);
            guidance.SetOptions("Flight Guidance", GuidanceLabels, () => Nearest(Guidances, FlickPullPlugin.FlightGuidance.Value));
            guidance.OnChange.AddListener(i =>
            {
                float v = Guidances[Mathf.Clamp(i, 0, Guidances.Length - 1)];
                if (!Mathf.Approximately(FlickPullPlugin.FlightGuidance.Value, v)) FlickPullPlugin.FlightGuidance.Value = v;
            });

            var autoCatch = c.PortAddRow(Key, c.PortTogglePrefab);
            autoCatch.SetValues("Auto-Catch", "Off", "On", () => FlickPullPlugin.AutoCatch.Value ? 1f : 0f);
            autoCatch.OnChange.AddListener(v => { if (FlickPullPlugin.AutoCatch.Value != v) FlickPullPlugin.AutoCatch.Value = v; });

            var stacks = c.PortAddRow(Key, c.PortTogglePrefab);
            stacks.SetValues("Pull Stacks", "Off", "On", () => FlickPullPlugin.PullStacks.Value ? 1f : 0f);
            stacks.OnChange.AddListener(v => { if (FlickPullPlugin.PullStacks.Value != v) FlickPullPlugin.PullStacks.Value = v; });

            var beam = c.PortAddRow(Key, c.PortTogglePrefab);
            beam.SetValues("Show Beam", "Off", "On", () => FlickPullPlugin.ShowBeam.Value ? 1f : 0f);
            beam.OnChange.AddListener(v => { if (FlickPullPlugin.ShowBeam.Value != v) FlickPullPlugin.ShowBeam.Value = v; });

            var highlight = c.PortAddRow(Key, c.PortTogglePrefab);
            highlight.SetValues("Highlight", "Off", "On", () => FlickPullPlugin.Highlight.Value ? 1f : 0f);
            highlight.OnChange.AddListener(v => { if (FlickPullPlugin.Highlight.Value != v) FlickPullPlugin.Highlight.Value = v; });

            var sound = c.PortAddRow(Key, c.PortTogglePrefab);
            sound.SetValues("Sound", "Off", "On", () => FlickPullPlugin.Sound.Value ? 1f : 0f);
            sound.OnChange.AddListener(v => { if (FlickPullPlugin.Sound.Value != v) FlickPullPlugin.Sound.Value = v; });

            dependents.Add(sens);
            dependents.Add(lockTime);
            dependents.Add(minDistance);
            dependents.Add(guidance);
            dependents.Add(autoCatch);
            dependents.Add(stacks);
            dependents.Add(beam);
            dependents.Add(highlight);
            dependents.Add(sound);
            UpdateStates();
        }

        static int Nearest(float[] options, float v)
        {
            int best = 0;
            for (int i = 1; i < options.Length; i++)
                if (Mathf.Abs(options[i] - v) < Mathf.Abs(options[best] - v)) best = i;
            return best;
        }

        void UpdateStates()
        {
            bool on = FlickPullPlugin.Enabled.Value;
            foreach (var row in dependents)
            {
                if (row == null) continue;
                var g = row.GetComponent<CanvasGroup>();
                if (g == null) g = row.gameObject.AddComponent<CanvasGroup>();
                g.interactable = on;
                g.blocksRaycasts = on;
                g.alpha = on ? 1f : DisabledAlpha;
            }
        }
    }
}
