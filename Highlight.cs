// The highlight on the item the hand points at, in the beam's colours: faint white while aiming, orange to green
// while locking, a flash when ready, then green.
//
// It is a tinted, see-through copy of the item's meshes, drawn over it. The copy is not attached to the item (so
// it is never stored, saved or measured with it): it lives in its own object and follows the item's parts every
// frame (LateUpdate). It is built when the target changes, hidden when there is none, and rebuilt for a new target.

using System.Collections.Generic;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        const int MaxHighlightParts = 24;
        const float HighlightAlpha = 0.3f;      // how strongly the item is tinted
        const float HighlightFlashAlpha = 0.55f;

        sealed class Highlight
        {
            public Interactable target;
            public readonly List<(Transform source, Transform copy, MeshRenderer renderer)> parts = new List<(Transform, Transform, MeshRenderer)>();
            public bool shown;
        }

        readonly Highlight leftHighlight = new Highlight(), rightHighlight = new Highlight();
        Highlight HighlightOf(Hand h) => h == left ? leftHighlight : rightHighlight;
        Transform highlightRoot;

        Material hlAim, hlFlash;
        Material[] hlFade;

        void ShowHighlight(Hand h, Material m)
        {
            var hl = HighlightOf(h);
            if (!FlickPullPlugin.Highlight.Value || h.target == null || m == null) { HideHighlight(h); return; }
            if (hl.target != h.target) Build(hl, h);
            foreach (var p in hl.parts)
            {
                if (p.copy == null) continue;
                if (p.renderer.sharedMaterial != m)
                {
                    var mats = p.renderer.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++) mats[i] = m;
                    p.renderer.sharedMaterials = mats;
                }
                p.copy.gameObject.SetActive(p.source != null && p.source.gameObject.activeInHierarchy);
            }
            hl.shown = true;
        }

        void HideHighlight(Hand h)
        {
            var hl = HighlightOf(h);
            if (!hl.shown) return;
            foreach (var p in hl.parts) if (p.copy != null) p.copy.gameObject.SetActive(false);
            hl.shown = false;
        }

        void Build(Highlight hl, Hand h)
        {
            foreach (var p in hl.parts) if (p.copy != null) Destroy(p.copy.gameObject);
            hl.parts.Clear();
            hl.target = h.target;
            if (highlightRoot == null)
            {
                var go = new GameObject("FlickPull.Highlights");
                DontDestroyOnLoad(go);
                highlightRoot = go.transform;
            }
            Transform item = h.body != null ? h.body.transform : h.target.transform;
            foreach (var mr in item.GetComponentsInChildren<MeshRenderer>())
            {
                if (hl.parts.Count >= MaxHighlightParts) break;
                if (mr == null || !mr.enabled || mr.transform.IsChildOf(highlightRoot)) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var go = new GameObject("FlickPull.Highlight");
                go.layer = mr.gameObject.layer;
                go.transform.SetParent(highlightRoot, false);
                go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterials = new Material[Mathf.Max(1, mf.sharedMesh.subMeshCount)];
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                go.SetActive(false);
                hl.parts.Add((mr.transform, go.transform, r));
            }
        }

        // the copies follow the item's parts, after everything else has moved this frame
        void LateUpdate()
        {
            try { Follow(leftHighlight); Follow(rightHighlight); }
            catch (System.Exception e) { Report(e, "LateUpdate"); }
        }

        static void Follow(Highlight hl)
        {
            if (!hl.shown) return;
            foreach (var p in hl.parts)
            {
                if (p.copy == null || p.source == null) continue;
                p.copy.SetPositionAndRotation(p.source.position, p.source.rotation);
                p.copy.localScale = p.source.lossyScale;
            }
        }

        static Material Tinted(Material baseMat, Color c, float alpha) => Tinted(baseMat, new Color(c.r, c.g, c.b, alpha));
    }
}
