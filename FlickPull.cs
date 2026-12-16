// Flick Pull 1.0.0 by Rezic - a BepInEx 5 plugin for RETUBED (Hot Dogs, Horseshoes & Hand Grenades 2 on PC VR).
//
// Point an empty hand at a loose item, squeeze grip to lock on, then flick your wrist back toward yourself:
// the item flies to your hand along an arc and is caught if you keep holding grip.
//
// It only uses the game's own assemblies (Footlong*.dll) and Unity. It does not touch RETUBED's own code
// (PortTest.*), which is not a mod API. Settings: an in-game "Flick Pull" tab in the VendOS ConfiguR menu,
// and the same values under Settings on RETUBED's Mods page (BepInEx config).
//
// The game's own distance grab (hold B / Y, point, grip) is left alone: Flick Pull is idle while B / Y is held.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Footlong;
using Footlong.VendOS.UI;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using ConfiguRApp = Footlong.VendOS.ConfiguR.ConfiguR;

[assembly: System.Reflection.AssemblyCompany("Rezic")]
[assembly: System.Reflection.AssemblyTitle("Flick Pull")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyDescription("Point at an item, squeeze grip, flick your wrist: the item flies to your hand.")]

namespace FlickPull
{
    public enum Sensitivity { Low, Medium, High }

    [BepInPlugin(Guid, "Flick Pull", "1.0.0")]
    public sealed class FlickPullPlugin : BaseUnityPlugin
    {
        public const string Guid = "flickpull.retubed";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<Sensitivity> FlickSensitivity;
        internal static ConfigEntry<bool> AutoCatch;
        internal static ConfigEntry<bool> ShowBeam;
        internal static ConfigEntry<bool> Sound;
        internal static ConfigEntry<float> MaxMass;
        internal static ConfigEntry<bool> DebugLog;

        void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Point, squeeze grip, flick your wrist back: the item flies to your hand.");
            Range = Config.Bind("General", "Pull Range", 8f,
                new ConfigDescription("How far away items can be pulled from, in meters.", new AcceptableValueRange<float>(2f, 15f)));
            FlickSensitivity = Config.Bind("General", "Flick Sensitivity", Sensitivity.Medium,
                "How small a flick launches the item. High = the smallest flick.");
            AutoCatch = Config.Bind("General", "Auto-Catch", true,
                "Catch the item when it reaches your hand if grip is still held. Off: squeeze again to catch it yourself.");
            ShowBeam = Config.Bind("General", "Show Beam", true, "Draw a thin line from your hand to the item you are pointing at.");
            Sound = Config.Bind("General", "Sound", true, "Play the game's distance-grab sound when an item is pulled.");
            MaxMass = Config.Bind("Advanced", "Max Mass", 30f,
                new ConfigDescription("Heavier items (kg) cannot be pulled.", new AcceptableValueRange<float>(1f, 200f)));
            DebugLog = Config.Bind("Advanced", "Debug Log", false,
                "Write to LogOutput.log why items you point at cannot be pulled (once per item).");

            // its own object: some games hide or destroy the BepInEx manager object
            var go = new GameObject("FlickPull");
            DontDestroyOnLoad(go);
            go.AddComponent<FlickPullBehaviour>();
            go.AddComponent<FlickPullPage>();
            Log.LogInfo("Flick Pull loaded.");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // The mechanic
    // ------------------------------------------------------------------------------------------------------------
    public sealed class FlickPullBehaviour : MonoBehaviour
    {
        const float ConeDegrees = 11f;          // how far off the pointing line an item can be picked
        const float NearTolerance = 0.2f;       // or this close (m) to the line, for items near the hand
        const float LoseLockDegrees = 40f;      // pointing this far away from a locked item lets it go
        const float MinRange = 0.45f;           // nearer items are left to the game's own grab
        const float CatchDistance = 0.14f;      // from the hand to the item's bounds
        const float PassCatchDistance = 0.35f;  // an item this close that starts moving away is caught there
        const float MaxLaunchSpeed = 25f;
        const float TouchDistance = 0.04f;      // a surface this close to the item is what it rests on
        const float MaxSwing = 7f;              // m/s of flick-shaped sideways or upward launch

        // flick thresholds per sensitivity: hand speed toward the player (m/s), wrist turn (rad/s)
        static readonly float[] FlickSpeed = { 1.5f, 1.0f, 0.7f };
        static readonly float[] FlickTurn = { 9f, 6.5f, 4.5f };

        enum Phase { Idle, Locked, TakingOut, Pulling }

        sealed class Hand
        {
            public Footlong.Input.XRHand side;
            public InteractionHand hand;
            public Transform controller;          // tracked controller (HandTrackingDriver), for velocity
            public Phase phase;
            public Interactable target;
            public Rigidbody body;
            public Collider[] colliders;
            public float lockedAt, launchedAt, flightTime;
            public Vector3 gravity;
            public Vector3 bend;                  // extra pull that turns the flick-shaped launch back into the hand
            public bool hasLast;
            public Vector3 lastPos;
            public Quaternion lastRot;
            public Vector3 velocity;              // world m/s, tracking space only (locomotion does not count)
            public float turn;                    // rad/s
            public LineRenderer beam;
            public bool caught;
            public Storable stored;               // the target is in a GridStorage (a shelf, a bag): taken out on the flick
            public Vector3 slot;                  // where it is stored
            public float lastCatchDist, catchCheckAt;
            public bool reportedMiss;
            public Vector3 flick;                 // the hand's velocity at the flick, which shapes the flight
            public float takeOutAt;

            public void Release()
            {
                phase = Phase.Idle;
                target = null;
                body = null;
                colliders = null;
                caught = false;
                stored = null;
            }
        }

        readonly Hand left = new Hand { side = Footlong.Input.XRHand.Left };
        readonly Hand right = new Hand { side = Footlong.Input.XRHand.Right };

        // what a collider belongs to; null entry = not pullable (part of the player, an enemy, no item)
        sealed class Candidate
        {
            public Interactable main;
            public Rigidbody body;
            public Storable stored;
            public GridStorage grid;
            public Vector3 slot;
            Collider[] solids;

            // the item's solid (non-trigger) colliders, for its outline
            public bool Bounds(out Bounds b)
            {
                if (solids == null) solids = body.GetComponentsInChildren<Collider>();
                b = default;
                bool any = false;
                foreach (var c in solids)
                {
                    if (c == null || !c.enabled || c.isTrigger) continue;
                    if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
                }
                return any;
            }
        }
        readonly Dictionary<int, Candidate> cache = new Dictionary<int, Candidate>();
        float cacheClearAt;

        readonly Collider[] overlap = new Collider[512];
        readonly RaycastHit[] rayHits = new RaycastHit[32];
        readonly HashSet<Rigidbody> seen = new HashSet<Rigidbody>();
        readonly List<(float score, Candidate c, Vector3 center)> ranked = new List<(float, Candidate, Vector3)>();

        static readonly FieldInfo FDistanceLine = typeof(InteractionHand).GetField("distanceGrabLine", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly FieldInfo FLeftCtrl = typeof(HandTrackingDriver).GetField("leftController", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly FieldInfo FRightCtrl = typeof(HandTrackingDriver).GetField("rightController", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static Func<bool> isPaused;
        HandTrackingDriver driver;
        bool warned;

        void Update()
        {
            try { Step(); }
            catch (Exception e)
            {
                ResetAll();
                if (!warned) { warned = true; FlickPullPlugin.Log.LogWarning("Flick Pull: " + e); }
            }
        }

        void FixedUpdate()
        {
            try
            {
                Steer(left);
                Steer(right);
            }
            catch (Exception) { }
        }

        void ResetAll()
        {
            left.Release(); right.Release();
            left.hasLast = right.hasLast = false;
            HideBeam(left); HideBeam(right);
        }

        void Step()
        {
            Player player = null;
            try { player = Singleton<Player>.I; } catch (Exception) { }
            if (!FlickPullPlugin.Enabled.Value || player == null || Paused())
            {
                ResetAll();
                return;
            }
            if (Time.unscaledTime > cacheClearAt) { cache.Clear(); gridCache.Clear(); cacheClearAt = Time.unscaledTime + 5f; }
            if (driver == null) driver = FindFirstObjectByType<HandTrackingDriver>();

            Transform head = player.Head != null ? player.Head : player.transform;
            left.hand = player.LeftInteractionHand;
            right.hand = player.RightInteractionHand;
            StepHand(left, head);
            StepHand(right, head);
        }

        void StepHand(Hand h, Transform head)
        {
            if (h.hand == null) { h.Release(); HideBeam(h); return; }
            TrackMotion(h);

            var input = Singleton<Footlong.Input>.I;
            bool grip = input != null && input.GetButton(Footlong.Input.XRKeyCode.Grip, h.side);
            bool gripDown = input != null && input.GetButtonDown(Footlong.Input.XRKeyCode.Grip, h.side);
            bool gameDistanceGrab = input != null && input.GetButton(Footlong.Input.XRKeyCode.Secondary, h.side);

            if (h.hand.IsHoldingSomething)
            {
                if (h.phase == Phase.Pulling && h.target != null)
                {
                    var held = h.hand.HoldingInteractable;
                    FlickPullPlugin.Log.LogInfo(held == h.target ? $"{h.side} hand caught {h.target.name}"
                        : $"{h.side} hand caught {h.target.name} (holding {(held != null ? held.name : "something")})");
                }
                h.Release();
                HideBeam(h);
                return;
            }

            Transform aim = AimTransform(h.hand);
            Vector3 origin = aim.position, dir = aim.forward;

            switch (h.phase)
            {
                case Phase.Idle:
                {
                    // the game's own near grab and its B / Y distance grab come first
                    if (gameDistanceGrab || h.hand.HoveringInteractable != null)
                    {
                        h.target = null;
                        HideBeam(h);
                        return;
                    }
                    var before = h.target;
                    Candidate c = FindTarget(h, origin, dir, out Vector3 center);
                    h.target = c?.main;
                    h.body = c?.body;
                    h.stored = c?.stored;
                    h.slot = c != null ? c.slot : default;
                    if (h.target == null)
                    {
                        HideBeam(h);
                        if (gripDown && FlickPullPlugin.DebugLog.Value) Probe(h, origin, dir);
                        return;
                    }
                    // grip already held (or squeezed now) locks on as soon as an item is in line
                    if (grip || gripDown)
                    {
                        Lock(h);
                        DrawBeam(h, origin, center, locked: true);
                        return;
                    }
                    if (h.target != before) Haptic(h.side, 0.12f, 0.015f);
                    DrawBeam(h, origin, center, locked: false);
                    break;
                }
                case Phase.Locked:
                {
                    if (!grip || !StillValid(h)) { h.Release(); HideBeam(h); return; }
                    Vector3 center = h.stored != null ? h.slot : h.body.worldCenterOfMass;
                    Vector3 to = center - origin;
                    float angle = Vector3.Angle(dir, to);
                    // before the flick, sweeping onto another item moves the lock to it
                    if (angle > ConeDegrees * 1.6f && Time.unscaledTime - h.lockedAt > 0.1f)
                    {
                        Candidate c = FindTarget(h, origin, dir, out Vector3 other);
                        if (c != null && c.main != h.target)
                        {
                            h.target = c.main;
                            h.body = c.body;
                            h.stored = c.stored;
                            h.slot = c.slot;
                            Lock(h);
                            DrawBeam(h, origin, other, locked: true);
                            return;
                        }
                    }
                    if (to.magnitude > FlickPullPlugin.Range.Value * 1.25f || angle > LoseLockDegrees)
                    {
                        h.Release(); HideBeam(h); return;
                    }
                    DrawBeam(h, origin, center, locked: true);
                    if (Time.unscaledTime - h.lockedAt > 0.05f && Flicked(h, head.position, center))
                    {
                        h.flick = h.velocity;
                        if (h.stored != null) StartTakeOut(h);
                        else Launch(h);
                    }
                    break;
                }
                case Phase.TakingOut:
                {
                    HideBeam(h);
                    if (h.target == null || h.target.IsBeingHeld) { h.Release(); return; }
                    if (FinishTakeOut(h)) Launch(h);
                    else if (Time.unscaledTime - h.takeOutAt > 0.3f)
                    {
                        FlickPullPlugin.Log.LogInfo($"{h.target.name} left storage but has no physics body yet; grab it by hand");
                        h.Release();
                    }
                    break;
                }
                case Phase.Pulling:
                {
                    HideBeam(h);
                    if (h.body == null || h.target == null || h.target.IsBeingHeld
                        || Time.time - h.launchedAt > h.flightTime + 0.4f)
                    {
                        h.Release();
                        return;
                    }
                    float d = DistanceToItem(h, h.hand.transform.position);
                    // catch when close, or at its closest pass if it is about to fly by (small items are fast)
                    bool passing = d < PassCatchDistance && d > h.lastCatchDist + 0.002f;
                    h.lastCatchDist = Mathf.Min(h.lastCatchDist, d);
                    if (grip && FlickPullPlugin.AutoCatch.Value && !h.caught && (d < CatchDistance || passing))
                        Catch(h);
                    else if (h.caught && !h.reportedMiss && Time.unscaledTime > h.catchCheckAt)
                    {
                        h.reportedMiss = true;
                        FlickPullPlugin.Log.LogInfo($"{h.side} hand: catching {h.target.name} did not take (the game did not put it in the hand)");
                    }
                    break;
                }
            }
        }

        void Lock(Hand h)
        {
            h.phase = Phase.Locked;
            h.lockedAt = Time.unscaledTime;
            h.colliders = h.body != null ? h.body.GetComponentsInChildren<Collider>() : null;   // a stored gun has no body yet
            Haptic(h.side, 0.35f, 0.03f);
        }

        // ---- aiming and targets

        static Transform AimTransform(InteractionHand hand)
        {
            // the game's own distance-grab line points the way the hand points; else the hand itself
            try
            {
                if (FDistanceLine?.GetValue(hand) is LineRenderer line && line != null) return line.transform;
            }
            catch (Exception) { }
            return hand.transform;
        }

        Candidate FindTarget(Hand h, Vector3 origin, Vector3 dir, out Vector3 bestCenter)
        {
            bestCenter = default;
            float range = FlickPullPlugin.Range.Value;
            int mask = h.hand.HoverMask.value | Physics.DefaultRaycastLayers;
            float radius = Mathf.Min(range * Mathf.Tan(ConeDegrees * Mathf.Deg2Rad), 1.5f);
            int n = Physics.OverlapCapsuleNonAlloc(origin + dir * MinRange, origin + dir * range, radius, overlap, mask, QueryTriggerInteraction.Collide);

            ranked.Clear();
            seen.Clear();
            grids.Clear();
            for (int i = 0; i < n; i++)
            {
                GridStorage g = GridOf(overlap[i]);
                if (g != null) grids.Add(g);
                Candidate c = Resolve(overlap[i]);
                if (c == null || !seen.Add(c.body)) continue;
                if (StoredIn(c.main) != null) continue;        // handled below with its storage
                if (!StillPullable(c.main, c.body))
                {
                    string why = WhyNot(c.main, c.body);
                    if (why != null && why != "being held") Skip(c.main, why);
                    continue;
                }
                Vector3 center = c.body.worldCenterOfMass;
                Vector3 to = center - origin;
                float dist = to.magnitude;
                if (dist < MinRange || dist > range) continue;
                float angle = Vector3.Angle(dir, to);
                float offLine = Vector3.Cross(dir, to).magnitude;
                if (angle > ConeDegrees && offLine > NearTolerance) continue;
                float score = angle + dist * 0.8f;
                if (c.main == h.target) score -= 3f;      // keep the current target unless another is clearly better
                ranked.Add((score, c, center));
            }
            foreach (var g in grids)
                foreach (var c in StoredItems(g))
                {
                    Vector3 to = c.slot - origin;
                    float dist = to.magnitude;
                    if (dist < MinRange || dist > range) continue;
                    float angle = Vector3.Angle(dir, to);
                    if (angle > ConeDegrees && Vector3.Cross(dir, to).magnitude > NearTolerance) continue;
                    float score = angle + dist * 0.8f;
                    if (c.main == h.target) score -= 3f;
                    ranked.Add((score, c, c.slot));
                }
            ranked.Sort((a, b) => a.score.CompareTo(b.score));
            for (int i = 0; i < ranked.Count && i < 4; i++)
            {
                if (!InSight(origin, ranked[i].c, out string blocker))
                {
                    Skip(ranked[i].c.main, "out of sight, blocked by " + blocker);
                    continue;
                }
                bestCenter = ranked[i].center;
                return ranked[i].c;
            }
            return null;
        }

        Candidate Resolve(Collider col)
        {
            if (col == null) return null;
            int id = col.GetInstanceID();
            if (cache.TryGetValue(id, out Candidate known)) return known;
            Candidate c = null;
            string why = null;
            Rigidbody body = col.attachedRigidbody;
            Interactable it = col.GetComponentInParent<Interactable>();
            if (it == null) { cache[id] = null; return null; }   // not an item at all: say nothing
            if (body == null) why = "no rigidbody";
            else if (OnPlayerOrEnemy(col.transform)) why = "on the player or an enemy";
            else if (Hinged(body)) why = "hinged to something else (a lid, door or lever)";
            else
            {
                Interactable main = MainInteractable(it, body);
                if (main == null) why = GridOf(col) != null ? null : "no grab points";
                else c = new Candidate { main = main, body = body };
            }
            if (why != null) Skip(it, why);
            cache[id] = c;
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

        static bool Grabbable(Interactable x) => x != null && x.GrabPoints != null && x.GrabPoints.Count > 0;

        readonly HashSet<int> debugged = new HashSet<int>();

        void Skip(Interactable it, string why)
        {
            if (!FlickPullPlugin.DebugLog.Value || it == null || !debugged.Add(it.GetInstanceID())) return;
            FlickPullPlugin.Log.LogInfo($"cannot pull {it.name}: {why}");
        }

        readonly HashSet<GridStorage> grids = new HashSet<GridStorage>();
        readonly Dictionary<int, GridStorage> gridCache = new Dictionary<int, GridStorage>();
        const BindingFlags AnyField = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly FieldInfo FAllStored = typeof(GridStorage).GetField("allStored", AnyField);

        // the storage a collider belongs to, unless it is the player's own (pockets, backpack, harness)
        GridStorage GridOf(Collider col)
        {
            int id = col.GetInstanceID();
            if (gridCache.TryGetValue(id, out GridStorage g)) return g;
            g = col.GetComponentInParent<GridStorage>();
            if (g != null && OnPlayerOrEnemy(g.transform)) g = null;
            if (g != null && !g.isActiveAndEnabled) { gridCache.Remove(id); return null; }
            gridCache[id] = g;
            return g;
        }

        static Storable StoredIn(Interactable it)
        {
            if (it == null) return null;
            var st = it.GetComponentInParent<Storable>();
            return st != null && st.inStorage != null ? st : null;
        }

        static object Get(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            var f = t.GetField(name, AnyField);
            if (f != null) return f.GetValue(o);
            var p = t.GetProperty(name, AnyField);
            return p?.GetValue(o);
        }

        // what a GridStorage holds (GridStorage.allStored: one entry per item or stack) and where each one sits:
        // its proxy if it has one, else the middle of its cells, as the game's own distance grab measures it
        List<Candidate> StoredItems(GridStorage g)
        {
            var list = new List<Candidate>();
            if (!(FAllStored?.GetValue(g) is IEnumerable entries)) return list;
            foreach (object e in entries)
            {
                try
                {
                    object storage = Get(e, "storage");
                    var st = Get(storage, "storable") as Storable;
                    if (st == null && Get(Get(storage, "multiGrab"), "children") is IEnumerable kids)
                        foreach (object k in kids) { st = Get(k, "Storable") as Storable; if (st != null) break; }
                    if (st == null) continue;
                    // a stored item may have no physics body (guns build theirs when they leave storage)
                    Interactable it = st.GetComponent<Interactable>() ?? st.GetComponentInParent<Interactable>() ?? st.GetComponentInChildren<Interactable>(true);
                    Rigidbody body = it != null ? (it.GetComponentInParent<Rigidbody>() ?? st.GetComponentInChildren<Rigidbody>(true)) : null;
                    if (body != null && body.GetComponent<GridStorage>() != null) body = null;   // the storage's own body
                    Interactable main = it != null ? MainInteractable(it, body) : null;
                    if (main == null)
                        foreach (var x in st.GetComponentsInChildren<Interactable>(true))
                            if (Grabbable(x) && (main == null || x.throwable != null)) { main = x; if (x.throwable != null) break; }
                    if (main == null) { Skip(it, "stored, but no grab points"); continue; }
                    if (body != null && body.mass > FlickPullPlugin.MaxMass.Value) { Skip(main, $"too heavy ({body.mass:F1} kg)"); continue; }
                    Vector3 slot = st.transform.position;
                    if (Get(e, "proxy") is GameObject proxy && proxy != null) slot = proxy.transform.position;
                    else if (Get(e, "min") is Vector2Int min && Get(e, "max") is Vector2Int max)
                        slot = g.GridToWorld(new Vector2((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f));
                    list.Add(new Candidate { main = main, body = body, stored = st, grid = g, slot = slot });
                }
                catch (Exception ex) { Skip(g.GetComponent<Interactable>(), "storage read failed: " + ex.Message); }
            }
            return list;
        }

        bool StillValid(Hand h)
        {
            if (h.stored != null) return h.target != null && h.stored != null && h.stored.inStorage != null && !h.target.IsBeingHeld;
            return StillPullable(h.target, h.body);
        }

        // takes a stored item out of its storage with the game's own Remove. A stored gun has no physics body;
        // the game builds it as the item leaves storage, so the launch waits for it (FinishTakeOut, a few frames)
        void StartTakeOut(Hand h)
        {
            Storable st = h.stored;
            h.stored = null;
            h.phase = Phase.TakingOut;
            h.takeOutAt = Time.unscaledTime;
            try { st.inStorage.Remove(st); }
            catch (Exception e)
            {
                FlickPullPlugin.Log.LogWarning($"could not take {h.target.name} out of storage: {e.GetType().Name}: {e.Message}");
                h.Release();
                return;
            }
            if (FinishTakeOut(h)) Launch(h);
        }

        bool FinishTakeOut(Hand h)
        {
            Rigidbody body = h.target.GetComponentInParent<Rigidbody>();
            if (body == null || !body.gameObject.activeInHierarchy) return false;
            // the item, not something it was parked in
            if (body.GetComponentInParent<GridStorage>() != null && h.target.GetComponentInParent<Storable>()?.inStorage != null) return false;
            h.body = body;
            // where the player saw it: if Remove left it somewhere else, it starts from its slot
            Vector3 off = h.slot - body.worldCenterOfMass;
            if (off.sqrMagnitude > 0.3f * 0.3f)
            {
                body.transform.position += off;
                Physics.SyncTransforms();
            }
            if (body.isKinematic)
            {
                body.isKinematic = false;
                FlickPullPlugin.Log.LogInfo($"{h.target.name} was still kinematic after leaving storage; made it physical");
            }
            h.colliders = body.GetComponentsInChildren<Collider>();
            return true;
        }

        float probedAt;

        // Debug Log: grip squeezed with nothing locked on. Logs what the pointing line hits, on every layer,
        // and why each of those things cannot be pulled
        void Probe(Hand h, Vector3 origin, Vector3 dir)
        {
            if (Time.unscaledTime - probedAt < 0.5f) return;
            probedAt = Time.unscaledTime;
            float range = FlickPullPlugin.Range.Value;
            var hits = Physics.SphereCastAll(origin, 0.05f, dir, range, Physics.AllLayers, QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            var lines = new List<string>();
            int searchMask = h.hand.HoverMask.value | Physics.DefaultRaycastLayers;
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
                    string why = main != null && body != null ? WhyNot(main, body) : null;
                    if (why != null) what += ", " + why;
                }
                lines.Add(what);
                if (lines.Count >= 6) break;
            }
            FlickPullPlugin.Log.LogInfo($"{h.side} hand points at (nothing locked on): "
                + (lines.Count > 0 ? "\n  " + string.Join("\n  ", lines) : "nothing within " + range.ToString("F0") + " m"));
        }

        string WhyNot(Interactable it, Rigidbody body)
        {
            if (it == null || body == null) return "gone";
            if (!it.isActiveAndEnabled) return "disabled";
            if (it.IsBeingHeld) return "being held";
            if (body.isKinematic) return "kinematic (in storage, mounted or frozen)";
            if (body.mass > FlickPullPlugin.MaxMass.Value) return $"too heavy ({body.mass:F1} kg)";
            return null;
        }

        // parts of a live enemy's body: their worn and held gear sits under these. Loose Sosig gear (a dropped or
        // shelved hard hat) has only its own Sosig wearable / weapon part and can be pulled.
        static readonly HashSet<string> EnemyBody = new HashSet<string> { "Sosig", "SosigLink", "SosigBody", "SosigHand", "SosigInventory" };

        static bool OnPlayerOrEnemy(Transform t)
        {
            if (t.GetComponentInParent<Player>() != null || t.GetComponentInParent<InteractionHand>() != null) return true;
            for (Transform p = t; p != null; p = p.parent)
                foreach (var comp in p.GetComponents<Component>())
                    if (comp != null && EnemyBody.Contains(comp.GetType().Name)) return true;
            return false;
        }

        static bool StillPullable(Interactable it, Rigidbody body)
        {
            return it != null && body != null && it.isActiveAndEnabled && !it.IsBeingHeld
                && !body.isKinematic && body.mass <= FlickPullPlugin.MaxMass.Value;
        }

        // visible if a line reaches its centre, its top or its middle; anything touching the item (the shelf or
        // table it rests on) does not count as in the way
        bool InSight(Vector3 origin, Candidate c, out string blocker)
        {
            blocker = null;
            if (c.stored != null)
                return ClearTo(origin, c.slot, new Bounds(c.slot, Vector3.one * 0.15f), c.body, ref blocker);
            Vector3 com = c.body.worldCenterOfMass;
            if (!c.Bounds(out Bounds b)) return Clear(origin, com, c.body, default, false, ref blocker);
            Vector3 top = b.center + Vector3.up * (b.extents.y * 0.8f);
            return Clear(origin, com, c.body, b, true, ref blocker)
                || Clear(origin, top, c.body, b, true, ref blocker)
                || Clear(origin, b.center, c.body, b, true, ref blocker);
        }

        // what blocks the view: everything except the game's invisible walls for the player and its trigger layers
        // (the same set RETUBED ignores for camera focus). DistantGrabBlocker still blocks, as it does for the
        // game's own distance grab.
        static int sightMask;
        static int SightMask
        {
            get
            {
                if (sightMask != 0) return sightMask;
                int m = Physics.DefaultRaycastLayers;
                foreach (string name in new[] { "Ignore Raycast", "CharacterController", "InteractionTrigger", "TriggerPin",
                    "TriggerSocket", "PlayerBarrier", "TeleportBlocker", "PlayerBarrierWalkable", "ProjectileBlocker" })
                {
                    int l = LayerMask.NameToLayer(name);
                    if (l >= 0) m &= ~(1 << l);
                }
                return sightMask = m;
            }
        }

        bool ClearTo(Vector3 origin, Vector3 point, Bounds b, Rigidbody body, ref string blocker)
        {
            Vector3 d = point - origin;
            float len = d.magnitude;
            if (len < 0.01f) return true;
            int n = Physics.RaycastNonAlloc(origin, d / len, rayHits, len, SightMask, QueryTriggerInteraction.Ignore);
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

        bool Clear(Vector3 origin, Vector3 point, Rigidbody body, Bounds b, bool hasBounds, ref string blocker)
        {
            Vector3 d = point - origin;
            float len = d.magnitude;
            if (len < 0.01f) return true;
            int n = Physics.RaycastNonAlloc(origin, d / len, rayHits, len, SightMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var col = rayHits[i].collider;
                if (col == null || col.attachedRigidbody == body) continue;
                if (hasBounds && b.SqrDistance(rayHits[i].point) < TouchDistance * TouchDistance) continue;
                if (col.GetComponentInParent<Player>() != null || col.GetComponentInParent<InteractionHand>() != null
                    || col.GetComponentInParent<HandCollider>() != null) continue;
                blocker = col.name;
                return false;
            }
            return true;
        }

        // ---- the flick

        void TrackMotion(Hand h)
        {
            if (h.controller == null && driver != null)
            {
                try { h.controller = (h.side == Footlong.Input.XRHand.Left ? FLeftCtrl : FRightCtrl)?.GetValue(driver) as Transform; }
                catch (Exception) { }
            }
            Transform t = h.controller != null ? h.controller : h.hand.transform;
            // positions in the tracking space (the controller's parent), so walking, turning and teleporting do not count
            Transform space = t.parent;
            Vector3 pos = space != null ? space.InverseTransformPoint(t.position) : t.position;
            Quaternion rot = space != null ? Quaternion.Inverse(space.rotation) * t.rotation : t.rotation;
            float dt = Time.unscaledDeltaTime;
            if (h.hasLast && dt > 1e-4f && dt < 0.1f)
            {
                Vector3 v = (pos - h.lastPos) / dt;
                if (v.magnitude < 12f)
                {
                    Vector3 world = space != null ? space.TransformVector(v) : v;
                    h.velocity = Vector3.Lerp(h.velocity, world, 0.6f);
                }
                Quaternion delta = rot * Quaternion.Inverse(h.lastRot);
                delta.ToAngleAxis(out float deg, out _);
                if (deg > 180f) deg = 360f - deg;
                h.turn = Mathf.Lerp(h.turn, deg * Mathf.Deg2Rad / dt, 0.6f);
            }
            else
            {
                h.velocity = Vector3.zero;
                h.turn = 0f;
            }
            h.lastPos = pos;
            h.lastRot = rot;
            h.hasLast = true;
        }

        static bool Flicked(Hand h, Vector3 headPos, Vector3 itemPos)
        {
            int s = Mathf.Clamp((int)FlickPullPlugin.FlickSensitivity.Value, 0, 2);
            Vector3 toward = headPos - itemPos;
            toward.y = 0f;
            toward = toward.sqrMagnitude > 1e-4f ? toward.normalized : Vector3.zero;
            float back = Mathf.Max(0f, Vector3.Dot(h.velocity, toward));
            float up = Mathf.Max(0f, h.velocity.y);
            float score = back + up * 0.6f;
            return score > FlickSpeed[s] || (h.turn > FlickTurn[s] && score > 0.3f);
        }

        // ---- the flight

        void Launch(Hand h)
        {
            Rigidbody b = h.body;
            Vector3 from = b.worldCenterOfMass;
            Vector3 to = h.hand.transform.position + Vector3.up * 0.05f;
            float dist = Vector3.Distance(from, to);
            Vector3 line = dist > 1e-3f ? (to - from) / dist : Vector3.up;

            // the flick shapes the flight: the part of the hand's motion straight back toward you makes it
            // quicker and more direct, the rest (up, or to the side) sends it out that way first, in an arc
            // that still ends in your hand
            Vector3 flick = h.flick;
            float back = Mathf.Max(0f, Vector3.Dot(flick, line));
            Vector3 across = flick - Vector3.Dot(flick, line) * line;
            float t = Mathf.Clamp(0.4f + dist * 0.05f, 0.45f, 1.0f) / (1f + 0.15f * back);
            h.flightTime = Mathf.Max(0.35f, t);
            Vector3 swing = Vector3.ClampMagnitude(across * Mathf.Clamp(dist * 0.35f, 0.4f, 2f), MaxSwing);

            h.gravity = b.useGravity ? Physics.gravity : Vector3.zero;
            h.bend = -2f * swing / h.flightTime;   // undoes the swing exactly by the end of the flight
            Vector3 v = Ballistic(from, to, h.flightTime, h.gravity + h.bend);
            b.WakeUp();
            b.linearVelocity = v;
            b.angularVelocity *= 0.1f;
            h.launchedAt = Time.time;
            h.phase = Phase.Pulling;
            h.caught = false;
            h.reportedMiss = false;
            h.lastCatchDist = float.MaxValue;
            Haptic(h.side, 0.6f, 0.06f);
            if (FlickPullPlugin.Sound.Value) GameSound.PullSound(h.hand);
            FlickPullPlugin.Log.LogInfo($"{h.side} hand pulls {h.target.name} from {dist:F1} m ({h.flightTime:F2} s, swing {swing.magnitude:F1} m/s)");
        }

        static Vector3 Ballistic(Vector3 from, Vector3 to, float t, Vector3 g)
        {
            Vector3 v = (to - from) / t - 0.5f * g * t;
            return Vector3.ClampMagnitude(v, MaxLaunchSpeed);
        }

        // applies the bend of the flick-shaped arc and keeps the item on course as the hand moves;
        // the last bit of the flight is left alone
        void Steer(Hand h)
        {
            if (h.phase != Phase.Pulling || h.body == null || h.hand == null || h.caught) return;
            float remaining = h.flightTime - (Time.time - h.launchedAt);
            if (remaining < 0.08f) return;
            Vector3 v = h.body.linearVelocity + h.bend * Time.fixedDeltaTime;
            Vector3 to = h.hand.transform.position + Vector3.up * 0.05f;
            Vector3 want = Ballistic(h.body.worldCenterOfMass, to, remaining, h.gravity + h.bend);
            h.body.linearVelocity = Vector3.Lerp(v, want, 0.15f);
        }

        float DistanceToItem(Hand h, Vector3 p)
        {
            float best = Vector3.Distance(p, h.body.worldCenterOfMass);
            if (h.colliders != null)
                foreach (var c in h.colliders)
                    if (c != null && c.enabled) best = Mathf.Min(best, Vector3.Distance(p, c.bounds.ClosestPoint(p)));
            return best;
        }

        void Catch(Hand h)
        {
            GrabPoint best = null;
            float bestDist = float.MaxValue;
            Vector3 p = h.hand.transform.position;
            foreach (GrabPoint gp in h.target.GrabPoints)
            {
                if (gp == null) continue;
                float d = (gp.transform.position - p).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = gp; }
            }
            h.caught = true;
            h.catchCheckAt = Time.unscaledTime + 0.15f;
            try
            {
                h.body.linearVelocity = h.velocity;
                h.body.angularVelocity = Vector3.zero;
                h.hand.ForceGrab(h.target, best, InteractionHand.GrabInput.Grip);
                Haptic(h.side, 0.5f, 0.04f);
            }
            catch (Exception e)
            {
                // leave it in the air: the player can still grab it the normal way
                FlickPullPlugin.Log.LogWarning($"catch failed ({e.GetType().Name}: {e.Message}); grab it by hand");
            }
        }

        // ---- feedback

        void DrawBeam(Hand h, Vector3 from, Vector3 to, bool locked)
        {
            if (!FlickPullPlugin.ShowBeam.Value) { HideBeam(h); return; }
            if (h.beam == null)
            {
                h.beam = MakeBeam(h.hand);
                if (h.beam == null) return;
            }
            h.beam.enabled = true;
            h.beam.SetPosition(0, from);
            h.beam.SetPosition(1, to);
            float w = locked ? 0.006f : 0.0025f;
            h.beam.startWidth = w;
            h.beam.endWidth = w * 0.5f;
            var c = locked ? new Color(1f, 0.75f, 0.3f, 0.9f) : new Color(1f, 1f, 1f, 0.35f);
            h.beam.startColor = c;
            h.beam.endColor = new Color(c.r, c.g, c.b, c.a * 0.4f);
        }

        static void HideBeam(Hand h)
        {
            if (h.beam != null) h.beam.enabled = false;
        }

        LineRenderer MakeBeam(InteractionHand hand)
        {
            // the game's own distance-grab line material, so it is drawn by a shader the build has
            Material mat = null;
            int layer = 0;
            try
            {
                if (FDistanceLine?.GetValue(hand) is LineRenderer line && line != null)
                {
                    mat = line.sharedMaterial;
                    layer = line.gameObject.layer;
                }
            }
            catch (Exception) { }
            if (mat == null)
            {
                var sh = Shader.Find("Sprites/Default");
                if (sh != null) mat = new Material(sh);
            }
            if (mat == null) return null;
            var go = new GameObject("FlickPull.Beam");
            go.layer = layer;
            DontDestroyOnLoad(go);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = mat;
            lr.positionCount = 2;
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

        static bool Paused()
        {
            if (isPaused == null)
            {
                isPaused = () => false;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!asm.GetName().Name.StartsWith("Footlong", StringComparison.Ordinal)) continue;
                    Type t = null;
                    try { foreach (var x in asm.GetTypes()) if (x.Name == "Pause") { t = x; break; } }
                    catch (ReflectionTypeLoadException e) { foreach (var x in e.Types) if (x != null && x.Name == "Pause") { t = x; break; } }
                    if (t == null) continue;
                    var prop = t.GetProperty("IsPaused", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    var field = t.GetField("IsPaused", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (prop != null) isPaused = () => (bool)prop.GetValue(null);
                    else if (field != null) isPaused = () => (bool)field.GetValue(null);
                    break;
                }
            }
            try { return isPaused(); } catch (Exception) { return false; }
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Sound: the game's own distance-grab sound, played through its FMOD Audio singleton. Found by reflection
    // (the sound fields on the hand by name, Audio.PlaySound(EventReference, Transform)), so a game update that
    // renames them only silences the mod instead of breaking it.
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
            // the hand's sound fields; the distance-grab one by its name
            var sounds = new List<FieldInfo>();
            for (Type t = typeof(InteractionHand); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(Any & ~BindingFlags.Static | BindingFlags.DeclaredOnly))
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
            // Audio.PlaySound(EventReference, Transform) and Singleton<Audio>.I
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
            FlickPullPlugin.Log.LogInfo($"pull sound: InteractionHand.{soundField.Name} (hand sounds: {names})");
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

    // ------------------------------------------------------------------------------------------------------------
    // The in-game settings tab (VendOS > ConfiguR), built with the game's own row prefabs through RETUBED's
    // ConfiguR.PortPagesRequested hook. If a RETUBED version lacks the hook, the settings stay on the Mods page.
    // ------------------------------------------------------------------------------------------------------------
    public sealed class FlickPullPage : MonoBehaviour
    {
        const string Key = "flickpull";
        const string Title = "Flick Pull";
        static readonly string[] SensitivityLabels = { "Low", "Medium", "High" };
        const float DisabledAlpha = 0.35f;
        static readonly FieldInfo ValueText = typeof(FreeVendOSSlider).GetField("_valueText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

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
            c.PortAddPage(Key, Title);

            var on = c.PortAddRow(Key, c.PortTogglePrefab);
            on.SetValues("Flick Pull", "Off", "On", () => FlickPullPlugin.Enabled.Value ? 1f : 0f);
            on.OnChange.AddListener(v =>
            {
                if (FlickPullPlugin.Enabled.Value == v) return;
                FlickPullPlugin.Enabled.Value = v;
                UpdateStates();
            });

            var range = c.PortAddRow(Key, c.PortFreeSliderPrefab);
            range.RoundToInt = true;
            range.SetOptions("Pull Range (m)", 2f, 15f, () => Mathf.Round(FlickPullPlugin.Range.Value));
            NudgeValueText(range);
            range.OnChange.AddListener(v =>
            {
                float x = Mathf.Round(v);
                if (!Mathf.Approximately(FlickPullPlugin.Range.Value, x)) FlickPullPlugin.Range.Value = x;
            });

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

            dependents.Add(sound);
            dependents.Add(range);
            dependents.Add(sens);
            dependents.Add(autoCatch);
            dependents.Add(beam);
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
