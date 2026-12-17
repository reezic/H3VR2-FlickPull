// The highlight on the item the hand points at, in the beam's colours: faint white while aiming, orange to green
// while locking, a flash when ready, then green.
//
// With URP's own Unlit shader (in the game's build), each part of the item gets four copies of its mesh:
//   tint     the item itself, lightly lit up (additive)
//   outline  a slightly larger copy showing only its back faces: a crisp line around the silhouette
//   halo 1/2 larger, fainter back-face copies: a soft glow around the silhouette
// All additive, so they glow rather than paint over the item. The halo breathes while aiming and when ready, and
// blooms out on the ready flash. Colours update every frame, so the orange-to-green fade is smooth.
//
// Without that shader, it falls back to a see-through tint with the beam's material.
//
// The copies are not attached to the item (so they are never stored, saved or measured with it): they live in their
// own object and follow the item's parts every frame (LateUpdate). Built when the target changes, hidden when there
// is none.

using System;
using System.Collections.Generic;
using System.Linq;
using Footlong;
using UnityEngine;
using UnityEngine.Rendering;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        const int MaxHighlightParts = 16;
        const float FallbackAlpha = 0.3f;

        // the layers: how far each copy reaches past the item (m), and how bright it is
        static readonly float[] LayerReach = { 0f, 0.004f, 0.015f, 0.035f };
        static readonly float[] LayerGlow = { 0.12f, 0.9f, 0.32f, 0.14f };
        static readonly CullMode[] LayerCull = { CullMode.Back, CullMode.Front, CullMode.Front, CullMode.Front };
        const int LayerCount = 4;

        sealed class Part
        {
            public Transform source;
            public Vector3 center;                 // the mesh's centre, in the source's space
            public float size;                     // its average half-size, in the source's space
            public Transform[] copies;
            public MeshRenderer[] renderers;
        }

        sealed class Highlight
        {
            public Interactable target;
            public readonly List<Part> parts = new List<Part>();
            public bool shown;
            public Material[] mats;                // one per layer, per hand (colours change every frame)
            public float bloom;                    // 0..1: the ready flash, pushing the halo out
        }

        readonly Highlight leftHighlight = new Highlight(), rightHighlight = new Highlight();
        Highlight HighlightOf(Hand h) => h == left ? leftHighlight : rightHighlight;
        Transform highlightRoot;

        Material hlAim, hlFlash;                   // the fallback tint (made with the beam's material, Feedback.cs)
        Material[] hlFade;

        static Shader unlit;
        static bool unlitTried, fancy;

        // c: the beam's colour now; strength: 0..1 (aiming is fainter); flash: 1 at the ready flash, fading to 0
        void ShowHighlight(Hand h, Color c, float strength, float flash, Material fallback)
        {
            var hl = HighlightOf(h);
            if (!FlickPullPlugin.Highlight.Value || h.target == null) { HideHighlight(h); return; }
            if (!unlitTried) FindShader();
            if (hl.target != h.target) Build(hl, h);

            float breathe = 1f + 0.18f * Mathf.Sin(Time.unscaledTime * 4.5f);
            hl.bloom = flash;
            foreach (var p in hl.parts)
            {
                bool on = p.source != null && p.source.gameObject.activeInHierarchy;
                for (int i = 0; i < p.copies.Length; i++)
                    if (p.copies[i] != null && p.copies[i].gameObject.activeSelf != on) p.copies[i].gameObject.SetActive(on);
            }
            if (fancy)
            {
                for (int i = 0; i < LayerCount; i++)
                {
                    float glow = LayerGlow[i] * strength * (i >= 2 ? breathe : 1f) * (1f + 1.2f * flash);
                    // additive (One, One): the colour is the light added, so brightness is set by scaling it
                    hl.mats[i].SetColor("_BaseColor", new Color(c.r * glow, c.g * glow, c.b * glow, 1f));
                }
            }
            else if (fallback != null)
            {
                foreach (var p in hl.parts)
                    if (p.renderers[0] != null && p.renderers[0].sharedMaterial != fallback) SetAll(p.renderers[0], fallback);
            }
            hl.shown = true;
        }

        void HideHighlight(Hand h)
        {
            var hl = HighlightOf(h);
            if (!hl.shown) return;
            foreach (var p in hl.parts)
                foreach (var t in p.copies) if (t != null) t.gameObject.SetActive(false);
            hl.shown = false;
        }

        static void SetAll(MeshRenderer r, Material m)
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++) mats[i] = m;
            r.sharedMaterials = mats;
        }

        // ---------------------------------------------------------------------------------------------------------

        static void FindShader()
        {
            unlitTried = true;
            unlit = Shader.Find("Universal Render Pipeline/Unlit");
            fancy = unlit != null && unlit.isSupported;
            string others = "";
            try
            {
                var words = new[] { "outline", "fresnel", "rim", "glow", "highlight", "hologram", "xray", "x-ray" };
                var found = Resources.FindObjectsOfTypeAll<Shader>()
                    .Select(s => s.name).Where(n => words.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Distinct().Take(20).ToList();
                if (found.Count > 0) others = " (the game's own effect shaders: " + string.Join(", ", found) + ")";
            }
            catch (Exception) { }
            FlickPullPlugin.Log.LogInfo((fancy ? "highlight: glow and outline (URP Unlit)" : "highlight: URP Unlit not in this build, using a plain tint") + others);
        }

        Material[] MakeLayerMaterials()
        {
            var mats = new Material[LayerCount];
            for (int i = 0; i < LayerCount; i++)
            {
                var m = new Material(unlit) { name = "FlickPull.Highlight." + i };
                // transparent, additive, no depth writes; the shells cull their front faces so only the part outside
                // the item's silhouette shows
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 2f);
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", (float)BlendMode.One);
                m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_ZWrite", 0f);
                m.SetFloat("_Cull", (float)LayerCull[i]);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)RenderQueue.Transparent + 10 + i;
                m.SetColor("_BaseColor", Color.black);
                mats[i] = m;
            }
            return mats;
        }

        void Build(Highlight hl, Hand h)
        {
            foreach (var p in hl.parts)
                foreach (var t in p.copies) if (t != null) Destroy(t.gameObject);
            hl.parts.Clear();
            hl.target = h.target;
            if (highlightRoot == null)
            {
                var go = new GameObject("FlickPull.Highlights");
                DontDestroyOnLoad(go);
                highlightRoot = go.transform;
            }
            if (fancy && hl.mats == null) hl.mats = MakeLayerMaterials();
            int layers = fancy ? LayerCount : 1;

            Transform item = h.body != null ? h.body.transform : h.target.transform;
            foreach (var mr in item.GetComponentsInChildren<MeshRenderer>())
            {
                if (hl.parts.Count >= MaxHighlightParts) break;
                if (mr == null || !mr.enabled || mr.transform.IsChildOf(highlightRoot)) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                var part = new Part
                {
                    source = mr.transform,
                    center = mb.center,
                    size = Mathf.Max(0.005f, (mb.extents.x + mb.extents.y + mb.extents.z) / 3f),
                    copies = new Transform[layers],
                    renderers = new MeshRenderer[layers],
                };
                for (int i = 0; i < layers; i++)
                {
                    var go = new GameObject("FlickPull.Highlight." + i);
                    go.layer = mr.gameObject.layer;
                    go.transform.SetParent(highlightRoot, false);
                    go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    var r = go.AddComponent<MeshRenderer>();
                    r.sharedMaterials = new Material[Mathf.Max(1, mf.sharedMesh.subMeshCount)];
                    if (fancy) SetAll(r, hl.mats[i]);
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    go.SetActive(false);
                    part.copies[i] = go.transform;
                    part.renderers[i] = r;
                }
                hl.parts.Add(part);
            }
        }

        // the copies follow the item's parts, after everything else has moved this frame; each shell is grown about
        // the part's own centre by its reach (pushed further out by the ready flash)
        void LateUpdate()
        {
            try { Follow(leftHighlight); Follow(rightHighlight); }
            catch (Exception e) { Report(e, "LateUpdate"); }
        }

        static void Follow(Highlight hl)
        {
            if (!hl.shown) return;
            foreach (var p in hl.parts)
            {
                if (p.source == null) continue;
                Vector3 scale = p.source.lossyScale;
                float worldSize = p.size * (Mathf.Abs(scale.x) + Mathf.Abs(scale.y) + Mathf.Abs(scale.z)) / 3f;
                for (int i = 0; i < p.copies.Length; i++)
                {
                    var t = p.copies[i];
                    if (t == null) continue;
                    float reach = LayerReach[Mathf.Min(i, LayerReach.Length - 1)] * (i >= 2 ? 1f + 1.5f * hl.bloom : 1f);
                    float k = Mathf.Min(1f + reach / Mathf.Max(worldSize, 0.01f), 1.8f);
                    // grow about the mesh's centre, not the part's pivot
                    Vector3 c = Vector3.Scale(p.center, scale);
                    t.SetPositionAndRotation(p.source.position + p.source.rotation * (c * (1f - k)), p.source.rotation);
                    t.localScale = scale * k;
                }
            }
        }

        static Material Tinted(Material baseMat, Color c, float alpha) => Tinted(baseMat, new Color(c.r, c.g, c.b, alpha));
    }
}
