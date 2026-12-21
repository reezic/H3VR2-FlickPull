// What the hand points at: a cone search for items (loose ones, and stored ones in a GridStorage), filtered by the
// game's own distance-grab rules (GameApi: only what the game's own grab could take), and line of sight with the
// game's own blocking layers.
//
// Kept cheap: an idle hand searches 30 times a second, not every frame; colliders without a rigidbody (walls,
// floors, shelves) are dropped before anything else; what a collider belongs to is cached for a second; a
// storage's contents are read at most 4 times a second.

using System;
using System.Collections;
using System.Collections.Generic;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        const float TouchDistance = 0.04f;      // a surface this close to the item is what it rests on
        const float CacheTime = 1f;             // what a collider belongs to is looked up again after this long
        const float StorageCacheTime = 0.25f;
        const int Checked = 6;                  // best-scoring candidates checked for the game's rules and sight

        sealed class Candidate
        {
            public Interactable main;
            public Rigidbody body;                // null for a stored item without a physics body
            public Storable stored;
            public GridStorage grid;
            public Vector3 slot;
            public bool snap;                     // frozen but allowed by the game: goes straight to the hand
            Collider[] solids;

            // the item's solid (non-trigger) colliders, for its outline
            public bool Bounds(out Bounds b)
            {
                b = default;
                if (body == null) return false;
                if (solids == null) solids = body.GetComponentsInChildren<Collider>();
                bool any = false;
                foreach (var c in solids)
                {
                    if (c == null || !c.enabled || c.isTrigger) continue;
                    if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
                }
                return any;
            }
        }

        readonly Collider[] overlap = new Collider[512];
        readonly RaycastHit[] rayHits = new RaycastHit[32];
        readonly HashSet<Rigidbody> seen = new HashSet<Rigidbody>();
        readonly HashSet<GridStorage> grids = new HashSet<GridStorage>();
        readonly List<(float score, Candidate c)> ranked = new List<(float, Candidate)>();
        struct Cached<T> { public T value; public float at; public Cached(T v, float t) { value = v; at = t; } }
        readonly Dictionary<int, Cached<Candidate>> cache = new Dictionary<int, Cached<Candidate>>();
        readonly Dictionary<int, Cached<GridStorage>> gridCache = new Dictionary<int, Cached<GridStorage>>();
        readonly Dictionary<GridStorage, Cached<List<Candidate>>> storageCache = new Dictionary<GridStorage, Cached<List<Candidate>>>();
        bool warnedOverflow;

        static Vector3 CenterOf(Candidate c) => c.stored != null || c.body == null ? c.slot : c.body.worldCenterOfMass;

        // ---------------------------------------------------------------------------------------------------------

        Candidate FindTarget(Hand h, Vector3 origin, Vector3 dir)
        {
            float range = RangeFor(h.hand);
            float radius = Mathf.Min(range * Mathf.Tan(ConeDegrees * Mathf.Deg2Rad), 1.5f);
            int n = Physics.OverlapCapsuleNonAlloc(origin + dir * MinRange, origin + dir * range, radius, overlap,
                SearchMask(h.hand), QueryTriggerInteraction.Collide);
            if (n == overlap.Length && !warnedOverflow && FlickPullPlugin.DebugLog.Value)
            {
                warnedOverflow = true;
                FlickPullPlugin.Log.LogInfo($"the search found more than {overlap.Length} colliders here; some items may be missed");
            }
            float now = Time.unscaledTime;
            if (cache.Count > 4000) cache.Clear();
            Hand other = Other(h);
            Interactable othersTarget = other.phase != Phase.Idle ? other.target : null;   // one hand per item

            ranked.Clear();
            seen.Clear();
            grids.Clear();
            for (int i = 0; i < n; i++)
            {
                Collider col = overlap[i];
                if (col == null || col.attachedRigidbody == null) continue;   // walls, floors, shelves: not items
                GridStorage g = GridOf(col, now);
                if (g != null) grids.Add(g);
                Candidate c = Resolve(col, now);
                if (c == null || !seen.Add(c.body) || c.main == othersTarget) continue;
                if (StoredIn(c.main) != null) continue;          // handled below with its storage
                string why = WhyNot(c.main, c.body, allowFrozen: true);
                if (why != null) { if (why != "being held") Skip(c.main, why); continue; }
                Rank(h, c, c.body.worldCenterOfMass, origin, dir, range);
            }
            foreach (var g in grids)
                foreach (var c in StoredItems(g, now))
                    if (c.main != othersTarget && !c.main.IsBeingHeld) Rank(h, c, c.slot, origin, dir, range);

            ranked.Sort((a, b) => a.score.CompareTo(b.score));
            for (int i = 0; i < ranked.Count && i < Checked; i++)
            {
                Candidate c = ranked[i].c;
                if (!Allowed(h, c, out string why)) { Skip(c.main, why); continue; }
                if (!InSight(origin, c, SightMaskFor(h.hand), out string blocker)) { Skip(c.main, "out of sight, blocked by " + blocker); continue; }
                return c;
            }
            return null;
        }

        void Rank(Hand h, Candidate c, Vector3 center, Vector3 origin, Vector3 dir, float range)
        {
            Vector3 to = center - origin;
            float dist = to.magnitude;
            if (dist < MinRange || dist > range) return;
            float angle = Vector3.Angle(dir, to);
            if (angle > ConeDegrees && Vector3.Cross(dir, to).magnitude > NearTolerance) return;
            float score = angle + dist * 0.8f;
            if (c.main == h.target) score -= 3f;      // keep the current target unless another is clearly better
            ranked.Add((score, c));
        }

        // the game's own distance-grab rules: what its own grab could take, aimed at the same point
        bool Allowed(Hand h, Candidate c, out string why)
        {
            why = null;
            if (c.stored != null)
            {
                if (GameApi.PlayerCanRemove(c.grid) == false) { why = "its storage does not let the player take items out"; return false; }
                if (GameApi.CanDistantGrab(c.grid, c.slot) == false) { why = "the game's distance grab cannot take it out of its storage"; return false; }
                return true;
            }
            Component t = GameApi.Grabbable(c.main);
            if (GameApi.DistantGrabbable(t) == false) { why = "not distance-grabbable in the game"; return false; }
            if (GameApi.CanDistantGrab(t, c.body.worldCenterOfMass) == false) { why = "the game's distance grab does not allow it"; return false; }
            // frozen in place: only if the game's own grab takes it while frozen, and then straight to the hand
            c.snap = c.body.isKinematic;
            if (c.snap && GameApi.WhileKinematic(t) != true) { why = "kinematic (mounted or frozen)"; return false; }
            return true;
        }

        bool StillValid(Candidate c)
        {
            if (c.main == null || c.main.IsBeingHeld || !c.main.isActiveAndEnabled && c.stored == null) return false;
            if (c.stored != null) return c.stored != null && c.stored.inStorage != null;
            return WhyNot(c.main, c.body, allowFrozen: c.snap) == null;
        }

        string WhyNot(Interactable it, Rigidbody body, bool allowFrozen)
        {
            if (it == null || body == null) return "gone";
            if (!it.isActiveAndEnabled) return "disabled";
            if (it.IsBeingHeld) return "being held";
            if (body.isKinematic && !allowFrozen) return "kinematic (mounted or frozen)";
            if (body.mass > FlickPullPlugin.MaxMass.Value) return $"too heavy ({body.mass:F1} kg)";
            return null;
        }

        // ---------------------------------------------------------------------------------------------------------
        // layers: the search skips the game's walls and invisible barriers; sight ignores the invisible ones only

        static int searchSkip = -1, sightMask;

        static int Layers(params string[] names)
        {
            int m = 0;
            foreach (var n in names) { int l = LayerMask.NameToLayer(n); if (l >= 0) m |= 1 << l; }
            return m;
        }

        static int SearchMask(InteractionHand hand)
        {
            if (searchSkip < 0)
                searchSkip = Layers("Environment", "PlayerBarrier", "PlayerBarrierWalkable", "TeleportBlocker",
                    "CharacterController", "ProjectileBlocker", "DistantGrabBlocker", "Ignore Raycast");
            return (GameApi.RealHoverMask(hand) | Physics.DefaultRaycastLayers) & ~searchSkip;
        }

        // what blocks the view: everything except the game's invisible walls for the player and its trigger layers
        // (the same set RETUBED ignores for camera focus). DistantGrabBlocker still blocks, as it does for the
        // game's own distance grab.
        static int SightMask
        {
            get
            {
                if (sightMask == 0)
                    sightMask = Physics.DefaultRaycastLayers & ~Layers("Ignore Raycast", "CharacterController", "InteractionTrigger",
                        "TriggerPin", "TriggerSocket", "PlayerBarrier", "TeleportBlocker", "PlayerBarrierWalkable", "ProjectileBlocker");
                return sightMask;
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // what a collider belongs to

        Candidate Resolve(Collider col, float now)
        {
            int id = col.GetInstanceID();
            if (cache.TryGetValue(id, out var known) && now - known.at < CacheTime) return known.value;
            Candidate c = null;
            string why = null;
            Rigidbody body = col.attachedRigidbody;
            Interactable it = col.GetComponentInParent<Interactable>();
            if (it == null) { cache[id] = new Cached<Candidate>(null, now); return null; }   // not an item at all: say nothing
            if (body == null) why = "no rigidbody";
            else if (OnPlayerOrEnemy(col.transform)) why = "on the player or an enemy";
            else if (Hinged(body)) why = "hinged to something else (a lid, door or lever)";
            else
            {
                Interactable main = MainInteractable(it, body);
                if (main == null) why = GridOf(col, now) != null ? null : "no grab points";
                else if (GameApi.Grabbable(main) == null) why = "the game's distance grab cannot take it (no Throwable)";
                else c = new Candidate { main = main, body = body };
            }
            if (why != null) Skip(it, why);
            cache[id] = new Cached<Candidate>(c, now);
            return c;
        }

        // the item to grab: the outermost item the collider belongs to (a gun, not its slide), preferring the
        // part with a Throwable (what the game's own distance grab uses), else any part with grab points
        static Interactable MainInteractable(Interactable it, Rigidbody body)
        {
            Interactable root = (object)it.Root as Interactable;
            if (root == null) root = it;
            for (Transform p = root.transform.parent; p != null; p = p.parent)
            {
                var up = p.GetComponent<Interactable>();
                if (up != null && up.GetComponentInParent<Rigidbody>() == body) root = up;
            }
            if (Grabbable(root) && root.throwable != null) return root;
            foreach (var x in root.GetComponentsInChildren<Interactable>(true))
                if (x.throwable != null && Grabbable(x)) return x;
            if (Grabbable(root)) return root;
            if (Grabbable(it)) return it;
            foreach (var x in root.GetComponentsInChildren<Interactable>(true))
                if (Grabbable(x)) return x;
            return null;
        }

        static bool Grabbable(Interactable x) => x != null && x.GrabPoints != null && x.GrabPoints.Count > 0;

        // a joint that ties the item to the world, to something frozen, or to a different item (a lid on its box);
        // joints between an item's own parts are fine
        static bool Hinged(Rigidbody body)
        {
            foreach (var j in body.GetComponents<Joint>())
            {
                if (j == null) continue;
                Rigidbody other = j.connectedBody;
                if (other == null || other.isKinematic) return true;
                Interactable mine = body.GetComponentInParent<Interactable>(), theirs = other.GetComponentInParent<Interactable>();
                Interactable a = mine != null ? MainInteractable(mine, body) : null;
                Interactable b = theirs != null ? MainInteractable(theirs, other) : null;
                if (a != b && !other.transform.IsChildOf(body.transform) && !body.transform.IsChildOf(other.transform)) return true;
            }
            return false;
        }

        // the player's own things, and a live enemy's body with what it wears and holds. Loose Sosig gear (a
        // dropped or shelved hard hat) has none of these above it and can be pulled.
        static bool OnPlayerOrEnemy(Transform t)
        {
            if (t.GetComponentInParent<Player>() != null || t.GetComponentInParent<InteractionHand>() != null) return true;
            foreach (var type in GameApi.EnemyBody)
                if (t.GetComponentInParent(type) != null) return true;
            return false;
        }

        // ---------------------------------------------------------------------------------------------------------
        // storage (GridStorage: supply pods, bags, containers)

        // the storage a collider belongs to, unless it is the player's own (pockets, backpack, harness) or switched off
        GridStorage GridOf(Collider col, float now)
        {
            int id = col.GetInstanceID();
            if (gridCache.TryGetValue(id, out var known) && now - known.at < CacheTime) return known.value;
            GridStorage g = col.GetComponentInParent<GridStorage>();
            if (g != null && (OnPlayerOrEnemy(g.transform) || !g.isActiveAndEnabled)) g = null;
            gridCache[id] = new Cached<GridStorage>(g, now);
            return g;
        }

        static Storable StoredIn(Interactable it)
        {
            if (it == null) return null;
            var st = it.GetComponentInParent<Storable>();
            return st != null && st.inStorage != null ? st : null;
        }

        // what a GridStorage holds (GridStorage.allStored: one entry per item or stack) and where each one sits:
        // its proxy if it has one, else the middle of its cells, as the game's own distance grab measures it
        List<Candidate> StoredItems(GridStorage g, float now)
        {
            if (storageCache.TryGetValue(g, out var known) && now - known.at < StorageCacheTime) return known.value;
            if (storageCache.Count > 64) storageCache.Clear();
            var list = new List<Candidate>();
            storageCache[g] = new Cached<List<Candidate>>(list, now);
            if (!(GameApi.AllStored?.GetValue(g) is IEnumerable entries)) return list;
            foreach (object e in entries)
            {
                try
                {
                    object storage = GameApi.Get(e, "storage");
                    var st = GameApi.Get(storage, "storable") as Storable;
                    if (st == null && GameApi.Get(GameApi.Get(storage, "multiGrab"), "children") is IEnumerable kids)
                        foreach (object k in kids) { st = GameApi.Get(k, "Storable") as Storable; if (st != null) break; }
                    if (st == null) continue;
                    // a stored item may have no physics body (guns build theirs when they leave storage)
                    Interactable it = st.GetComponent<Interactable>();
                    if (it == null) it = st.GetComponentInParent<Interactable>();
                    if (it == null) it = st.GetComponentInChildren<Interactable>(true);
                    Rigidbody body = it != null ? it.GetComponentInParent<Rigidbody>() : null;
                    if (body == null) body = st.GetComponentInChildren<Rigidbody>(true);
                    if (body != null && body.GetComponent<GridStorage>() != null) body = null;   // the storage's own body
                    Interactable main = it != null ? MainInteractable(it, body) : null;
                    if (main == null)
                        foreach (var x in st.GetComponentsInChildren<Interactable>(true))
                            if (Grabbable(x) && (main == null || x.throwable != null)) { main = x; if (x.throwable != null) break; }
                    if (main == null) { Skip(it, "stored, but no grab points"); continue; }
                    if (body != null && body.mass > FlickPullPlugin.MaxMass.Value) { Skip(main, $"too heavy ({body.mass:F1} kg)"); continue; }
                    Vector3 slot = st.transform.position;
                    if (GameApi.Get(e, "proxy") is GameObject proxy && proxy != null) slot = proxy.transform.position;
                    else if (GameApi.Get(e, "min") is Vector2Int min && GameApi.Get(e, "max") is Vector2Int max)
                        slot = g.GridToWorld(new Vector2((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f));
                    list.Add(new Candidate { main = main, body = body, stored = st, grid = g, slot = slot });
                }
                catch (Exception ex) { Skip(g.GetComponent<Interactable>(), "storage read failed: " + ex.Message); }
            }
            return list;
        }

        // ---------------------------------------------------------------------------------------------------------
        // line of sight: a line reaches the item's centre, top or middle (a stored item: its slot); anything
        // touching the item (the shelf or table it rests on, the floor of its storage) is not in the way

        bool InSight(Vector3 origin, Candidate c, int mask, out string blocker)
        {
            blocker = null;
            if (c.stored != null || c.body == null)
                return Clear(origin, c.slot, c.body, new Bounds(c.slot, Vector3.one * 0.15f), mask, ref blocker);
            Vector3 com = c.body.worldCenterOfMass;
            if (!c.Bounds(out Bounds b)) b = new Bounds(com, Vector3.zero);
            Vector3 top = b.center + Vector3.up * (b.extents.y * 0.8f);
            return Clear(origin, com, c.body, b, mask, ref blocker)
                || Clear(origin, top, c.body, b, mask, ref blocker)
                || Clear(origin, b.center, c.body, b, mask, ref blocker);
        }

        // the game's own distance-grab blocking layers; Flick Pull's guess if they cannot be read
        static int SightMaskFor(InteractionHand hand) => GameApi.BlockingMask(hand) ?? SightMask;

        bool Clear(Vector3 origin, Vector3 point, Rigidbody body, Bounds b, int mask, ref string blocker)
        {
            Vector3 d = point - origin;
            float len = d.magnitude;
            if (len < 0.01f) return true;
            int n = Physics.RaycastNonAlloc(origin, d / len, rayHits, len, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var col = rayHits[i].collider;
                if (col == null || (body != null && col.attachedRigidbody == body)) continue;
                if (b.SqrDistance(rayHits[i].point) < TouchDistance * TouchDistance) continue;
                if (col.GetComponentInParent<Player>() != null || col.GetComponentInParent<InteractionHand>() != null
                    || col.GetComponentInParent<HandCollider>() != null) continue;
                blocker = col.name;
                return false;
            }
            return true;
        }

        // ---------------------------------------------------------------------------------------------------------
        // Debug Log

        readonly HashSet<int> debugged = new HashSet<int>();
        float probedAt;

        void Skip(Interactable it, string why)
        {
            if (!FlickPullPlugin.DebugLog.Value || it == null || !debugged.Add(it.GetInstanceID())) return;
            FlickPullPlugin.Log.LogInfo($"cannot pull {it.name}: {why}");
        }

        // grip squeezed with nothing locked on: what the pointing line hits, on every layer, and why each thing
        // cannot be pulled
        void Probe(Hand h, Vector3 origin, Vector3 dir)
        {
            if (Time.unscaledTime - probedAt < 0.5f) return;
            probedAt = Time.unscaledTime;
            float range = RangeFor(h.hand);
            var hits = Physics.SphereCastAll(origin, 0.05f, dir, range, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            var lines = new List<string>();
            int searchMask = SearchMask(h.hand);
            foreach (var hit in hits)
            {
                var col = hit.collider;
                if (col == null || col.GetComponentInParent<Player>() != null || col.GetComponentInParent<InteractionHand>() != null) continue;
                var body = col.attachedRigidbody;
                var it = col.GetComponentInParent<Interactable>();
                string what = $"{col.name} at {hit.distance:F1} m, layer {LayerMask.LayerToName(col.gameObject.layer)}"
                    + (col.isTrigger ? ", trigger" : "")
                    + ((searchMask & (1 << col.gameObject.layer)) == 0 ? ", NOT on a searched layer" : "")
                    + (body == null ? ", no rigidbody" : $", rigidbody {body.name}{(body.isKinematic ? " (kinematic)" : "")} {body.mass:F1} kg");
                if (it == null) what += ", not an item";
                else
                {
                    var main = MainInteractable(it, body);
                    what += $", item {it.name}"
                        + (main == null ? ", no grab points" : (main != it ? $" (grabs as {main.name})" : ""))
                        + (OnPlayerOrEnemy(col.transform) ? ", on the player or an enemy" : "");
                    string why = main != null && body != null ? WhyNot(main, body, allowFrozen: false) : null;
                    if (why != null) what += ", " + why;
                    var t = GameApi.Grabbable(main);
                    if (t == null) what += ", not distance-grabbable (no Throwable)";
                    else
                    {
                        if (GameApi.DistantGrabbable(t) == false) what += ", distantGrabbable off";
                        bool? game = GameApi.CanDistantGrab(t, hit.point);
                        if (game != null) what += game.Value ? ", the game's distance grab allows it" : ", the game's distance grab does not allow it";
                    }
                }
                lines.Add(what);
                if (lines.Count >= 6) break;
            }
            FlickPullPlugin.Log.LogInfo($"{h.side} hand points at (nothing locked on, range {range:F1} m): "
                + (lines.Count > 0 ? "\n  " + string.Join("\n  ", lines) : "nothing within " + range.ToString("F0") + " m"));
        }
    }
}
