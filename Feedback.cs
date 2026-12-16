// What the player sees, feels and hears: a faint line while aiming, an amber line while locked, and a bright
// green line with a ring around the item once it is ready to pull (with a stronger controller pulse). The
// pull plays the game's own distance-grab sound.
//
// The lines use their own copies of the game's distance-grab line material, tinted per state, so they are
// drawn by a shader the build has and still show their own colours.

using System;
using System.Collections.Generic;
using System.Linq;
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
        static readonly Color LockedColor = new Color(1f, 0.7f, 0.25f, 0.85f);
        static readonly Color ReadyColor = new Color(0.35f, 1f, 0.55f, 1f);
        const int RingPoints = 24;

        Material aimMat, lockedMat, readyMat;
        bool materialsTried;

        void DrawFeedback(Hand h, Vector3 from, Vector3 to, FeedbackState state)
        {
            if (!FlickPullPlugin.ShowBeam.Value) { HideFeedback(h); return; }
            if (!Materials(h.hand)) return;
            if (h.beam == null) h.beam = MakeLine("FlickPull.Beam", 2, loop: false);
            if (h.ring == null) h.ring = MakeLine("FlickPull.Ring", RingPoints, loop: true);

            Color c = state == FeedbackState.Ready ? ReadyColor : state == FeedbackState.Locked ? LockedColor : AimColor;
            Material m = state == FeedbackState.Ready ? readyMat : state == FeedbackState.Locked ? lockedMat : aimMat;

            h.beam.enabled = true;
            h.beam.sharedMaterial = m;
            h.beam.SetPosition(0, from);
            h.beam.SetPosition(1, to);
            float w = state == FeedbackState.Aim ? 0.0025f : 0.005f;
            h.beam.startWidth = w;
            h.beam.endWidth = w * 0.5f;
            h.beam.startColor = c;
            h.beam.endColor = new Color(c.r, c.g, c.b, c.a * 0.4f);

            if (state != FeedbackState.Ready) { h.ring.enabled = false; return; }
            // the ring: around the item, facing the player, closing in as it becomes ready
            float size = 0.1f;
            if (h.cand != null && h.cand.Bounds(out Bounds b)) size = Mathf.Clamp(b.extents.magnitude, 0.05f, 0.5f);
            float since = Time.unscaledTime - h.readyAt;
            float r = size * (since < 0.2f ? Mathf.Lerp(1.8f, 1.15f, since / 0.2f) : 1.15f);
            Vector3 toHead = (headPos - to).normalized;
            Vector3 x = Vector3.Cross(toHead, Mathf.Abs(toHead.y) > 0.95f ? Vector3.forward : Vector3.up).normalized;
            Vector3 y = Vector3.Cross(x, toHead);
            for (int i = 0; i < RingPoints; i++)
            {
                float a = i * Mathf.PI * 2f / RingPoints;
                h.ring.SetPosition(i, to + (x * Mathf.Cos(a) + y * Mathf.Sin(a)) * r);
            }
            h.ring.enabled = true;
            h.ring.sharedMaterial = readyMat;
            h.ring.startWidth = h.ring.endWidth = 0.004f;
            h.ring.startColor = h.ring.endColor = ReadyColor;
        }

        void HideFeedback(Hand h)
        {
            if (h.beam != null) h.beam.enabled = false;
            if (h.ring != null) h.ring.enabled = false;
            Sounds.StopWindUp(h.side);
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
            lockedMat = Tinted(baseMat, LockedColor);
            readyMat = Tinted(baseMat, ReadyColor);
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
