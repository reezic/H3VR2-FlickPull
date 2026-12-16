// The in-game settings tab (VendOS > ConfiguR), built with the game's own row prefabs through RETUBED's
// ConfiguR.PortPagesRequested hook. If a RETUBED version lacks the hook, the settings stay on the Mods page.

using System;
using System.Collections;
using System.Collections.Generic;
using Footlong.VendOS.UI;
using UnityEngine;
using UnityEngine.UI;
using ConfiguRApp = Footlong.VendOS.ConfiguR.ConfiguR;

namespace FlickPull
{
    public sealed class FlickPullPage : MonoBehaviour
    {
        const string Key = "flickpull";
        const string Title = "Flick Pull";
        static readonly string[] SensitivityLabels = { "Low", "Medium", "High" };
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

            // the range is the game's own; the setting is only shown when the game's cannot be read
            if (!GameApi.HasGameRange)
            {
                var range = c.PortAddRow(Key, c.PortFreeSliderPrefab);
                range.RoundToInt = true;
                range.SetOptions("Pull Range (m)", 2f, 15f, () => Mathf.Round(FlickPullPlugin.Range.Value));
                NudgeValueText(range);
                range.OnChange.AddListener(v =>
                {
                    float x = Mathf.Round(v);
                    if (!Mathf.Approximately(FlickPullPlugin.Range.Value, x)) FlickPullPlugin.Range.Value = x;
                });
                dependents.Add(range);
            }

            var sens = c.PortAddRow(Key, c.PortFixedSliderPrefab);
            sens.SetOptions("Flick Sensitivity", SensitivityLabels, () => (int)FlickPullPlugin.FlickSensitivity.Value);
            sens.OnChange.AddListener(i =>
            {
                var s = (Sensitivity)Mathf.Clamp(i, 0, 2);
                if (FlickPullPlugin.FlickSensitivity.Value != s) FlickPullPlugin.FlickSensitivity.Value = s;
            });

            var autoCatch = c.PortAddRow(Key, c.PortTogglePrefab);
            autoCatch.SetValues("Auto-Catch", "Off", "On", () => FlickPullPlugin.AutoCatch.Value ? 1f : 0f);
            autoCatch.OnChange.AddListener(v => { if (FlickPullPlugin.AutoCatch.Value != v) FlickPullPlugin.AutoCatch.Value = v; });

            var beam = c.PortAddRow(Key, c.PortTogglePrefab);
            beam.SetValues("Show Beam", "Off", "On", () => FlickPullPlugin.ShowBeam.Value ? 1f : 0f);
            beam.OnChange.AddListener(v => { if (FlickPullPlugin.ShowBeam.Value != v) FlickPullPlugin.ShowBeam.Value = v; });

            var sound = c.PortAddRow(Key, c.PortTogglePrefab);
            sound.SetValues("Sound", "Off", "On", () => FlickPullPlugin.Sound.Value ? 1f : 0f);
            sound.OnChange.AddListener(v => { if (FlickPullPlugin.Sound.Value != v) FlickPullPlugin.Sound.Value = v; });

            dependents.Add(sens);
            dependents.Add(autoCatch);
            dependents.Add(beam);
            dependents.Add(sound);
            UpdateStates();
        }

        // FreeVendOSSlider writes its number only on a value change: make one so the row shows the setting
        static void NudgeValueText(FreeVendOSSlider r)
        {
            var slider = r.GetComponentInChildren<Slider>(true);
            if (slider == null) return;
            float v = slider.value;
            slider.SetValueWithoutNotify(v >= slider.maxValue ? v - 1f : v + 1f);
            slider.value = v;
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
