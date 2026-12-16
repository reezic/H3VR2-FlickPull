// The lock sounds, made in code (the game has no wind-up sound of its own): a rising hum at the hand from the
// lock until the item is ready, and a short click when it is ready. The pull itself plays the game's own
// distance-grab sound (GameSound in Feedback.cs).
//
// These play through Unity's own audio. The game plays its sounds through FMOD; if this build has Unity's audio
// switched off, they are silent (the log says so once).

using System;
using UnityEngine;

namespace FlickPull
{
    static class Sounds
    {
        const int Rate = 44100;
        const float WindUpSeconds = 0.35f;
        const float WindUpVolume = 0.25f;
        const float ReadyVolume = 0.3f;

        static AudioClip windUp, ready;
        static AudioSource left, right;
        static bool tried, ok;

        static bool On => FlickPullPlugin.Sound.Value && Init();

        static bool Init()
        {
            if (tried) return ok;
            tried = true;
            try
            {
                int rate = AudioSettings.outputSampleRate;
                windUp = Make("FlickPull.WindUp", WindUpSeconds, WindUpSample);
                ready = Make("FlickPull.Ready", 0.05f, ReadySample);
                ok = true;
                FlickPullPlugin.Log.LogInfo(rate > 0 ? $"lock sounds: Unity audio is on ({rate} Hz)"
                    : "lock sounds: Unity audio seems to be off in this build, so the wind-up and ready sounds may be silent");
            }
            catch (Exception e) { FlickPullPlugin.Log.LogInfo("lock sounds off: " + e.Message); }
            return ok;
        }

        static AudioClip Make(string name, float seconds, Func<float, float, float> sample)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                data[i] = sample(t, phase);
                phase += Freq(name, t / seconds) * 2f * Mathf.PI / Rate;
            }
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // the wind-up sweeps from 180 to 620 Hz; the click is a short high blip
        static float Freq(string name, float u) => name.EndsWith("WindUp") ? Mathf.Lerp(180f, 620f, u * u) : 1400f;

        static float WindUpSample(float t, float phase)
        {
            float u = t / WindUpSeconds;
            float env = Mathf.Clamp01(u * 4f) * (0.35f + 0.65f * u);                 // swells as it winds up
            float wobble = 1f + 0.15f * Mathf.Sin(t * 2f * Mathf.PI * 24f);          // a faint flutter
            return env * wobble * (0.7f * Mathf.Sin(phase) + 0.3f * Mathf.Sin(2f * phase)) * 0.8f;
        }

        static float ReadySample(float t, float phase) => Mathf.Exp(-t * 90f) * Mathf.Sin(phase) * 0.9f;

        static AudioSource Source(Footlong.Input.XRHand side, Transform hand)
        {
            ref AudioSource s = ref (side == Footlong.Input.XRHand.Left ? ref left : ref right);
            if (s == null)
            {
                var go = new GameObject("FlickPull.WindUp." + side);
                UnityEngine.Object.DontDestroyOnLoad(go);
                s = go.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.spatialBlend = 1f;
                s.minDistance = 0.3f;
                s.maxDistance = 5f;
                s.volume = WindUpVolume;
            }
            s.transform.position = hand.position;
            return s;
        }

        public static void WindUp(Footlong.Input.XRHand side, Transform hand)
        {
            if (!On || hand == null) return;
            try
            {
                var s = Source(side, hand);
                s.clip = windUp;
                s.Play();
            }
            catch (Exception) { }
        }

        public static void StopWindUp(Footlong.Input.XRHand side)
        {
            var s = side == Footlong.Input.XRHand.Left ? left : right;
            if (s != null && s.isPlaying) s.Stop();
        }

        public static void Ready(Vector3 at)
        {
            if (!On) return;
            try { AudioSource.PlayClipAtPoint(ready, at, ReadyVolume); }
            catch (Exception) { }
        }
    }
}
