// The highlight on the item the hand points at, in the beam's colours: faint white while aiming, orange to green
// while locking, a flash when ready, then green.
//
// A clean, two-layer highlight. Each part of the item gets two copies of its mesh:
//   glow     on the item itself: its edges light up (fresnel), the rest is untouched
//   outline  the whole item grown by a few millimetres about its own centre, showing only its back faces: a thin
//            line just outside the silhouette (grown as one piece, so all parts line up into a single edge)
// Both additive, so they glow rather than paint over the item. A very slight pulse while aiming and when ready; the
// ready flash briefly brightens it. Colours update every frame, so the orange-to-green fade is smooth.
//
// Drawn with whichever the game's build has: URP's own Unlit shader (reconfigured from code; the glow layer is then a
// faint even tint), or the game's own fresnel shader (Shader Graphs/Unlit_Fresnel, from the game's FresnelHighlight
// material, set to additive, with its rim tightened so only the edges glow).
//
// Without either, it falls back to a see-through tint with the beam's material.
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

        // the layers: glow (on the item) and outline (just outside it)
        const float OutlineReach = 0.003f;        // m past the item's surface
        const float GlowStrength = 0.55f;         // edge glow (fresnel); with URP Unlit an even tint, so much fainter:
        const float TintStrength = 0.1f;
        const float OutlineStrength = 0.75f;
        const float RimTightness = 4f;            // the fresnel rim power: higher = only the very edges glow
        static readonly CullMode[] LayerCull = { CullMode.Back, CullMode.Front };
        const int LayerCount = 2;

        sealed class Part
        {
            public Transform source;
            public Transform[] copies;
            public MeshRenderer[] renderers;
        }

        sealed class Highlight
        {
            public Interactable target;
            public readonly List<Part> parts = new List<Part>();
            public bool shown;
            public Material[] mats;                // one per layer, per hand (colours change every frame)
            public Transform root;                 // the item: the outline grows about its centre
            public Vector3 center;                 // the item's centre, in the root's space
            public float size;                     // the item's average half-size, in the root's space
        }

        readonly Highlight leftHighlight = new Highlight(), rightHighlight = new Highlight();
        Highlight HighlightOf(Hand h) => h == left ? leftHighlight : rightHighlight;
        Transform highlightRoot;

        Material hlAim, hlFlash;                   // the fallback tint (made with the beam's material, Feedback.cs)
        Material[] hlFade;

        enum Look { Tint, Unlit, Fresnel }
        static Look look = Look.Tint;
        static bool lookTried;
        static Shader unlit, fresnel;
        static Material fresnelBase;              // one of the game's own materials with the fresnel shader
        static readonly List<string> colorProps = new List<string>();
        static bool fancy => look != Look.Tint;

        // c: the beam's colour now; strength: 0..1 (aiming is fainter); flash: 1 at the ready flash, fading to 0
        void ShowHighlight(Hand h, Color c, float strength, float flash, Material fallback)
        {
            var hl = HighlightOf(h);
            if (!FlickPullPlugin.Highlight.Value || h.target == null) { HideHighlight(h); return; }
            if (!lookTried) FindShader();
            if (hl.target != h.target) Build(hl, h);

            float pulse = 1f + 0.08f * Mathf.Sin(Time.unscaledTime * 4f);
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
                    float layerGlow = i == 1 ? OutlineStrength : look == Look.Fresnel ? GlowStrength : TintStrength;
                    float glow = layerGlow * strength * pulse * (1f + 0.8f * flash);
                    SetGlow(hl.mats[i], c, glow, i);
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

        // additive: the colour is the light added, so brightness is set by scaling it.
        // The fresnel shader fills the object with _BaseColor and lights its edges with _RimColor: on the item itself
        // (layer 0) the fill adds nothing (black) and only the edges glow; the larger shells are filled (they only show
        // outside the item's silhouette, as the outline and halo).
        static void SetGlow(Material m, Color c, float glow, int layer)
        {
            var col = new Color(c.r * glow, c.g * glow, c.b * glow, 1f);
            if (look == Look.Unlit) { m.SetColor("_BaseColor", col); return; }
            m.SetColor("_BaseColor", layer == 0 ? new Color(0f, 0f, 0f, 0f) : col);
            m.SetColor("_RimColor", col);
        }

        static void FindShader()
        {
            lookTried = true;
            string others = "";
            try
            {
                unlit = Shader.Find("Universal Render Pipeline/Unlit");
                if (unlit != null && unlit.isSupported) look = Look.Unlit;
                var shaders = Resources.FindObjectsOfTypeAll<Shader>();
                var words = new[] { "outline", "fresnel", "rim", "glow", "highlight", "hologram", "xray", "x-ray" };
                var found = shaders.Select(x => x.name).Where(n => words.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Distinct().Take(20).ToList();
                if (found.Count > 0) others = " (the game's own effect shaders: " + string.Join(", ", found) + ")";
                if (look == Look.Tint)
                {
                    fresnel = shaders.FirstOrDefault(x => x.name == "Shader Graphs/Unlit_Fresnel" && x.isSupported)
                           ?? shaders.FirstOrDefault(x => x.name.IndexOf("fresnel", StringComparison.OrdinalIgnoreCase) >= 0 && x.isSupported);
                    if (fresnel != null)
                    {
                        look = Look.Fresnel;
                        fresnelBase = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m != null && m.shader == fresnel);
                        var props = new List<string>();
                        for (int i = 0; i < fresnel.GetPropertyCount(); i++)
                        {
                            string n = fresnel.GetPropertyName(i);
                            var t = fresnel.GetPropertyType(i);
                            props.Add(n + ":" + t);
                            if (t == ShaderPropertyType.Color) colorProps.Add(n);
                        }
                        // the colour-ish ones first; if any are named like a colour, only those are set
                        var named = colorProps.Where(n => new[] { "color", "colour", "tint", "fresnel", "rim", "emission", "glow" }
                            .Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                        if (named.Count > 0) { colorProps.Clear(); colorProps.AddRange(named); }
                        others += $" | {fresnel.name}" + (fresnelBase != null ? $" from the game's material {fresnelBase.name}" : " (no game material uses it; a new one)")
                            + $", colour set on: {(colorProps.Count > 0 ? string.Join(", ", colorProps) : "NOTHING (no colour property)")}"
                            + $", its properties: {string.Join(", ", props)}";
                    }
                }
            }
            catch (Exception e) { others += " | lookup failed: " + e.Message; }
            FlickPullPlugin.Log.LogInfo((look == Look.Unlit ? "highlight: glow and outline (URP Unlit)"
                : look == Look.Fresnel ? "highlight: rim glow and halo (the game's fresnel shader)"
                : "highlight: no glow shader found, using a plain tint") + others);
        }

        // transparent, additive (it adds light, never darkens), no depth writes, depth-tested against the item; the
        // shells cull their front faces so only the part outside the item's silhouette shows. Both shaders are URP
        // ones with these material overrides.
        static void Additive(Material m, CullMode cull)
        {
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 2f);
            m.SetFloat("_SrcBlend", (float)BlendMode.One);
            m.SetFloat("_DstBlend", (float)BlendMode.One);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_ZWrite", 0f);
            m.SetFloat("_ZWriteControl", 2f);                 // forced off
            m.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
            m.SetFloat("_AlphaClip", 0f);
            m.SetFloat("_CastShadows", 0f);
            m.SetFloat("_Cull", (float)cull);
            m.DisableKeyword("_ALPHATEST_ON");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.renderQueue = (int)RenderQueue.Transparent + 10;
        }

        Material[] MakeLayerMaterials()
        {
            var mats = new Material[LayerCount];
            for (int i = 0; i < LayerCount; i++)
            {
                if (look == Look.Fresnel)
                {
                    // the game's own fresnel material, as the game set it up; only its colour changes
                    var f = fresnelBase != null ? new Material(fresnelBase) : new Material(fresnel);
                    f.name = "FlickPull.Highlight." + i;
                    Additive(f, LayerCull[i]);
                    if (i == 0 && f.HasProperty("_RimPower")) f.SetFloat("_RimPower", RimTightness);
                    SetGlow(f, Color.black, 0f, i);
                    mats[i] = f;
                    continue;
                }
                var m = new Material(unlit) { name = "FlickPull.Highlight." + i };
                Additive(m, LayerCull[i]);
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
            Bounds itemBounds = default;
            bool any = false;
            foreach (var mr in item.GetComponentsInChildren<MeshRenderer>())
            {
                if (hl.parts.Count >= MaxHighlightParts) break;
                if (mr == null || !mr.enabled || mr.transform.IsChildOf(highlightRoot)) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                if (!any) { itemBounds = mr.bounds; any = true; } else itemBounds.Encapsulate(mr.bounds);
                var part = new Part
                {
                    source = mr.transform,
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
            // the item's centre and size, kept in its own space so they follow it
            hl.root = item;
            hl.center = item.InverseTransformPoint(itemBounds.center);
            Vector3 ls = item.lossyScale;
            float scale = Mathf.Max(1e-4f, (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f);
            hl.size = Mathf.Max(0.01f, (itemBounds.extents.x + itemBounds.extents.y + itemBounds.extents.z) / 3f) / scale;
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
            if (!hl.shown || hl.root == null) return;
            // the outline: the whole item grown by OutlineReach about its centre, as one piece
            Vector3 pivot = hl.root.TransformPoint(hl.center);
            Vector3 rs = hl.root.lossyScale;
            float worldSize = hl.size * (Mathf.Abs(rs.x) + Mathf.Abs(rs.y) + Mathf.Abs(rs.z)) / 3f;
            float k = Mathf.Min(1f + OutlineReach / Mathf.Max(worldSize, 0.01f), 1.25f);
            foreach (var p in hl.parts)
            {
                if (p.source == null) continue;
                for (int i = 0; i < p.copies.Length; i++)
                {
                    var t = p.copies[i];
                    if (t == null) continue;
                    if (i == 0)
                    {
                        t.SetPositionAndRotation(p.source.position, p.source.rotation);
                        t.localScale = p.source.lossyScale;
                    }
                    else
                    {
                        t.SetPositionAndRotation(pivot + (p.source.position - pivot) * k, p.source.rotation);
                        t.localScale = p.source.lossyScale * k;
                    }
                }
            }
        }

        static Material Tinted(Material baseMat, Color c, float alpha) => Tinted(baseMat, new Color(c.r, c.g, c.b, alpha));
    }
}
