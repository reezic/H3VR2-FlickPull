// What the player sees and feels: a faint white line while aiming; once locked, a line that turns from orange to
// green over exactly the lock time, flashes when the item is ready, then stays green. The item itself is
// highlighted in the same colours (Highlight.cs). Controller pulses on aim,
// lock and ready. The pull plays the game's own distance-grab sound.
//
// The line uses its own copies of the game's distance-grab line material, tinted (the shader takes no per-line
// colour), so it is drawn by a shader the build has: one copy per step of the orange-to-green fade.

using System;
using System.Collections.Generic;
using System.Reflection;
using Footlong;
using UnityEngine;
using UnityEngine.XR;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        enum FeedbackState { Aim, Locked, Ready }

        static readonly Color AimColor = new Color(1f, 1f, 1f, 0.35f);
        static readonly Color LockColor = new Color(1f, 0.6f, 0.15f, 0.9f);     // orange, as the lock starts
        static readonly Color ReadyColor = new Color(0.3f, 1f, 0.45f, 1f);      // green, ready to pull
        static readonly Color FlashColor = new Color(0.85f, 1f, 0.9f, 1f);      // the flash when it becomes ready
        const int FadeSteps = 8;
        const float FlashTime = 0.12f;

        Material aimMat, flashMat;
        Material[] fadeMats;                   // orange (0) to green (FadeSteps - 1)
        bool materialsTried;

        void DrawFeedback(Hand h, Vector3 from, Vector3 to, FeedbackState state)
        {
            if (!Materials(h.hand)) return;

            Color c;
            Material m, hm;
            float w = 0.005f;
            if (state == FeedbackState.Aim) { c = AimColor; m = aimMat; hm = hlAim; w = 0.0025f; }
            else if (state == FeedbackState.Locked)
            {
                // orange to green over exactly the lock time
                float u = Mathf.Clamp01((Time.unscaledTime - h.lockedAt) / ReadyDelay);
                int step = Mathf.Clamp(Mathf.RoundToInt(u * (FadeSteps - 1)), 0, FadeSteps - 1);
                c = Color.Lerp(LockColor, ReadyColor, u);
                m = fadeMats[step];
                hm = hlFade[step];
            }
            else if (Time.unscaledTime - h.readyAt < FlashTime) { c = FlashColor; m = flashMat; hm = hlFlash; w = 0.009f; }
            else { c = ReadyColor; m = fadeMats[FadeSteps - 1]; hm = hlFade[FadeSteps - 1]; }

            // the item: the same colour; fainter while only aiming; the flash fading out over its time
            float strength = state == FeedbackState.Aim ? 0.45f : 1f;
            float flash = state == FeedbackState.Ready ? Mathf.Clamp01(1f - (Time.unscaledTime - h.readyAt) / (FlashTime * 2.5f)) : 0f;
            ShowHighlight(h, c, strength, flash, hm);
            if (!FlickPullPlugin.ShowBeam.Value) { if (h.beam != null) h.beam.enabled = false; return; }
            if (h.beam == null) h.beam = MakeLine("FlickPull.Beam", 2, loop: false);
            h.beam.enabled = true;
            h.beam.sharedMaterial = m;
            h.beam.SetPosition(0, from);
            h.beam.SetPosition(1, to);
            h.beam.startWidth = w;
            h.beam.endWidth = w * 0.5f;
            h.beam.startColor = c;
            h.beam.endColor = new Color(c.r, c.g, c.b, c.a * 0.4f);
        }

        void HideFeedback(Hand h)
        {
            if (h.beam != null) h.beam.enabled = false;
            HideHighlight(h);
        }

        bool Materials(InteractionHand hand)
        {
            if (aimMat != null) return true;
            if (materialsTried) return false;
            materialsTried = true;
            Material baseMat = null;
            try
            {
                if (GameApi.DistanceLine?.GetValue(hand) is LineRenderer line && line != null) baseMat = line.sharedMaterial;
            }
            catch (Exception) { }
            if (baseMat == null)
            {
                var sh = Shader.Find("Sprites/Default");
                if (sh == null) sh = Shader.Find("Unlit/Color");
                if (sh != null) baseMat = new Material(sh);
            }
            if (baseMat == null) { FlickPullPlugin.Log.LogInfo("no line material found: no beam"); return false; }
            aimMat = Tinted(baseMat, AimColor);
            flashMat = Tinted(baseMat, FlashColor);
            fadeMats = new Material[FadeSteps];
            for (int i = 0; i < FadeSteps; i++) fadeMats[i] = Tinted(baseMat, Color.Lerp(LockColor, ReadyColor, i / (float)(FadeSteps - 1)));
            // the highlight: the same colours, see-through
            hlAim = Tinted(baseMat, AimColor, 0.12f);
            hlFlash = Tinted(baseMat, FlashColor, 0.55f);
            hlFade = new Material[FadeSteps];
            for (int i = 0; i < FadeSteps; i++) hlFade[i] = Tinted(baseMat, Color.Lerp(LockColor, ReadyColor, i / (float)(FadeSteps - 1)), FallbackAlpha);
            return true;
        }

        static readonly string[] ColorProps = { "_Color", "_BaseColor", "_TintColor", "_MainColor", "_UnlitColor", "_EmissionColor" };

        static Material Tinted(Material baseMat, Color c)
        {
            var m = new Material(baseMat);
            foreach (var p in ColorProps)
                if (m.HasProperty(p)) m.SetColor(p, c);
            return m;
        }

        LineRenderer MakeLine(string name, int points, bool loop)
        {
            var go = new GameObject(name);
            DontDestroyOnLoad(go);
            try
            {
                if (GameApi.DistanceLine?.GetValue(left.hand) is LineRenderer line && line != null) go.layer = line.gameObject.layer;
            }
            catch (Exception) { }
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = points;
            lr.loop = loop;
            lr.useWorldSpace = true;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.numCapVertices = 2;
            lr.enabled = false;
            return lr;
        }

        static void Haptic(Footlong.Input.XRHand side, float amplitude, float seconds)
        {
            try
            {
                var d = InputDevices.GetDeviceAtXRNode(side == Footlong.Input.XRHand.Left ? XRNode.LeftHand : XRNode.RightHand);
                if (d.isValid) d.SendHapticImpulse(0u, amplitude, seconds);
            }
            catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Sound: the game's own distance-grab sound (InteractionHand.distanceGrabSound), played through its FMOD
    // Audio singleton. Found by reflection, so a game update that renames it only silences the mod.
    // ------------------------------------------------------------------------------------------------------------
    static class GameSound
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static bool looked, failed;
        static FieldInfo soundField;
        static MethodInfo play;
        static Func<object> audio;

        public static void PullSound(InteractionHand hand)
        {
            if (failed) return;
            try
            {
                if (!looked) Look();
                if (failed) return;
                object evt = soundField.GetValue(hand);
                var isNull = evt?.GetType().GetProperty("IsNull", Any);
                if (evt == null || (isNull != null && (bool)isNull.GetValue(evt))) return;
                object a = audio();
                if (a != null) play.Invoke(a, new object[] { evt, hand.transform });
            }
            catch (Exception e)
            {
                failed = true;
                FlickPullPlugin.Log.LogWarning("pull sound off: " + (e.InnerException ?? e).Message);
            }
        }

        static void Look()
        {
            looked = true;
            failed = true;
            var sounds = new List<FieldInfo>();
            for (Type t = typeof(InteractionHand); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (f.FieldType.Name == "EventReference") sounds.Add(f);
            foreach (string word in new[] { "distan", "pull", "yank", "grab" })
            {
                soundField = sounds.Find(f => f.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
                if (soundField != null) break;
            }
            string names = string.Join(", ", sounds.ConvertAll(f => f.Name));
            if (soundField == null)
            {
                FlickPullPlugin.Log.LogInfo($"no distance-grab sound found on the hand (its sounds: {(names.Length > 0 ? names : "none")})");
                return;
            }
            Type audioType = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!asm.GetName().Name.StartsWith("Footlong", StringComparison.Ordinal)) continue;
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (var x in types)
                    if (x != null && x.Name == "Audio" && FindPlay(x) != null) { audioType = x; break; }
                if (audioType != null) break;
            }
            if (audioType == null) { FlickPullPlugin.Log.LogInfo("no Audio.PlaySound(EventReference, Transform) found: no pull sound"); return; }
            play = FindPlay(audioType);
            Type single = typeof(Singleton<>).MakeGenericType(audioType);
            var prop = single.GetProperty("I", Any);
            var field = single.GetField("I", Any);
            if (prop != null) audio = () => prop.GetValue(null);
            else if (field != null) audio = () => field.GetValue(null);
            else { FlickPullPlugin.Log.LogInfo("no Singleton<Audio>.I: no pull sound"); return; }
            failed = false;
            FlickPullPlugin.Log.LogInfo($"pull sound: InteractionHand.{soundField.Name}");
        }

        static MethodInfo FindPlay(Type t)
        {
            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "PlaySound") continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType.Name == "EventReference" && ps[1].ParameterType == typeof(Transform)) return m;
            }
            return null;
        }
    }
}
