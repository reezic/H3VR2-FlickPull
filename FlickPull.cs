// The per-hand state machine: Idle (pointing) -> Locked (grip held on a target; Ready once held there briefly)
// -> TakingOut (a stored item leaving its storage) -> Pulling (in flight, caught at the hand).

using System;
using System.Collections.Generic;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour : MonoBehaviour
    {
        // tuning
        const float ConeDegrees = 11f;          // how far off the pointing line an item can be picked
        const float NearTolerance = 0.2f;       // or this close (m) to the line, for items near the hand
        const float LoseLockDegrees = 40f;      // pointing this far away from a locked item lets it go
        static float MinRange => Mathf.Clamp(FlickPullPlugin.MinDistance.Value, 0.1f, 1f);   // nearer items are left to the game's own grab
        // held on a target this long before a flick counts (no accidental pulls): the Lock Time setting
        static float ReadyDelay => Mathf.Clamp(FlickPullPlugin.LockTime.Value, 0.05f, 0.5f);
        const float EarlyFlick = 0.15f;         // a flick this soon before ready still counts, the moment it is ready
        const float SteadySpeed = 0.6f;         // m/s: a hand moving faster than this is flicking, not re-aiming
        const float SteadyPitch = 3f;           // rad/s, likewise for the wrist
        const float SearchInterval = 1f / 30f;  // how often an idle hand looks for a target
        const float CatchDistance = 0.14f;      // from the hand to the item's bounds
        const float PassCatchDistance = 0.35f;  // an item this close that starts moving away is caught there
        const float TakeOutWait = 0.3f;         // how long a stored item may take to get its physics body back
        const float FallbackRange = 5f;         // only if the game's own distance-grab range cannot be read

        enum Phase { Idle, Locked, TakingOut, Pulling }

        sealed class Hand
        {
            public Footlong.Input.XRHand side;
            public InteractionHand hand;
            public Transform controller;          // tracked controller (HandTrackingDriver), for velocity
            public Phase phase;

            // the target
            public Candidate cand;                // the last search result, reused between searches
            public float nextSearch;
            public Interactable target;
            public Rigidbody body;                // null for a stored gun (it has no physics body in storage)
            public Collider[] colliders;
            public Storable stored;               // in a storage: taken out on the flick
            public GridStorage grid;              // that storage
            public Vector3 slot;                  // where it is stored
            public Collider[] storageColliders;   // the storage it came out of, kept from catching it again in flight
            public Collider[] ignoring;           // the item's colliders that ignore storageColliders right now
            public bool hoverHeld;                // the game hand's hover mask is set to nothing (HoldHover)
            public Storable takenFrom;            // Debug Log: the item taken out for this pull, watched for the trace
            public bool retaken;                  // it went back into storage once and was taken to the hand
            public bool snap;                     // the game allows it but it cannot fly (frozen): it goes straight to the hand
            public float lockedAt;
            public bool ready;
            public float readyAt;
            public float earlyFlickAt = -1f;      // a flick seen just before ready
            public Vector3 earlyFlick;

            // the motion
            public bool hasLast;
            public Vector3 lastPos;
            public Quaternion lastRot;
            public Vector3 velocity;              // world m/s, tracking space only (locomotion does not count)
            public float pitch;                   // rad/s of the wrist snapping up / back (pitch only)

            // the flight
            public Vector3 flick;                 // the hand's velocity at the flick, which shapes the flight
            public float launchedAt, flightTime, takeOutAt;
            public Vector3 gravity;
            public bool blocked;                  // the item hit something: no more steering
            public float parkedSince = -1f;       // a stack's first item, held at the hand until the rest is in
            public FlightContact contact;         // notes that hit; switched off when the pull ends
            public bool caught, reportedMiss;
            public float lastCatchDist, catchCheckAt;

            // feedback
            public LineRenderer beam;

            // A storage takes a loose item back when the item is inside its box (the InVentO machine's item starts
            // its flight in there). For the flight only, the item and that storage's colliders ignore each other.
            public void IgnoreStorage(bool on)
            {
                Collider[] mine = on ? colliders : ignoring;
                if (storageColliders == null || mine == null) return;
                foreach (Collider a in mine)
                {
                    if (a == null) continue;
                    foreach (Collider b in storageColliders)
                        if (b != null) Physics.IgnoreCollision(a, b, on);
                }
                ignoring = on ? mine : null;
            }

            public void Release()
            {
                if (contact != null) contact.End();
                contact = null; blocked = false; parkedSince = -1f;
                IgnoreStorage(false);
                storageColliders = null;
                phase = Phase.Idle;
                target = null; body = null; colliders = null; stored = null; grid = null; snap = false;
                takenFrom = null; retaken = false;
                ready = false; caught = false; reportedMiss = false; earlyFlickAt = -1f;
                cand = null; nextSearch = 0f;
            }

            public void Take(Candidate c)
            {
                cand = c;
                target = c?.main;
                body = c?.body;
                stored = c?.stored;
                grid = c?.grid;
                slot = c != null ? c.slot : default;
                snap = c != null && c.snap;
            }
        }

        readonly Hand left = new Hand { side = Footlong.Input.XRHand.Left };
        readonly Hand right = new Hand { side = Footlong.Input.XRHand.Right };
        Hand Other(Hand h) => h == left ? right : left;

        HandTrackingDriver driver;
        Vector3 headPos;

        // ---------------------------------------------------------------------------------------------------------
        // errors: each different one is logged once, with where it happened

        readonly HashSet<string> reported = new HashSet<string>();

        void Report(Exception e, string where)
        {
            string first = e.StackTrace?.Split('\n')[0].Trim() ?? "";
            if (!reported.Add(where + "|" + e.GetType().Name + "|" + first)) return;
            FlickPullPlugin.Log.LogWarning($"Flick Pull error in {where} (reset; logged once): {e}");
        }

        void Update()
        {
            try { Step(); }
            catch (Exception e) { Report(e, "Update"); ResetAll(); }
        }

        void FixedUpdate()
        {
            try { Steer(left); Steer(right); SteerStack(); }
            catch (Exception e) { Report(e, "FixedUpdate"); left.Release(); right.Release(); }
        }

        void ResetAll()
        {
            DropStack();
            foreach (Hand h in new[] { left, right })
                if (h.hoverHeld) { GameApi.HoldHover(h.hand, false); h.hoverHeld = false; }
            left.Release(); right.Release();
            left.hasLast = right.hasLast = false;
            HideFeedback(left); HideFeedback(right);
        }

        // ---------------------------------------------------------------------------------------------------------

        void Step()
        {
            Player player = null;
            try { player = Singleton<Player>.I; } catch (Exception) { }
            if (!FlickPullPlugin.Enabled.Value || player == null)
            {
                ResetAll();
                return;
            }
            GameApi.Init();
            if (GameApi.Paused()) { ResetAll(); return; }
            if (driver == null) driver = FindFirstObjectByType<HandTrackingDriver>();

            Transform head = player.Head != null ? player.Head : player.transform;
            headPos = head.position;
            left.hand = player.LeftInteractionHand;
            right.hand = player.RightInteractionHand;
            StepHand(left);
            StepHand(right);
            StepStack();
            HoldHover(left);
            HoldHover(right);
        }

        // While grip is held through a lock and a pull, the game's own hand must not pick up what it passes through
        // (a vest or belt slot during the flick): its hover mask is set to nothing until grip is let go (or the hand
        // holds something), then put back as it was. A new squeeze during the pull is Flick Pull's catch (below).
        void HoldHover(Hand h)
        {
            if (h.hand == null) return;
            bool keep = GripHeld(h) && (h.phase != Phase.Idle || (h.hoverHeld && !h.hand.IsHoldingSomething));
            if (keep == h.hoverHeld) return;
            h.hoverHeld = GameApi.HoldHover(h.hand, keep) && keep;
        }

        static bool GripHeld(Hand h)
        {
            var input = Singleton<Footlong.Input>.I;
            return input != null && input.GetButton(Footlong.Input.XRKeyCode.Grip, h.side);
        }

        // the game's own distance-grab range: Flick Pull never reaches farther than the game's grab
        float RangeFor(InteractionHand hand) => GameApi.GameRange(hand) ?? FallbackRange;

        void StepHand(Hand h)
        {
            if (h.hand == null) { h.Release(); HideFeedback(h); return; }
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
                    bool inStack = h.target.throwable != null && GameApi.Call(h.target.throwable, "IsMultiGrabChild") is bool st && st;
                    FlickPullPlugin.Log.LogInfo(held == h.target ? $"{h.side} hand caught {h.target.name}"
                        : inStack ? $"{h.side} hand caught {h.target.name} in a stack ({(held != null ? held.name : "?")})"
                        : $"{h.side} hand grabbed {(held != null ? held.name : "something")} instead of {h.target.name} (hover held: {h.hoverHeld})");
                }
                else if (h.phase != Phase.Idle && h.target != null)
                {
                    var held = h.hand.HoldingInteractable;
                    FlickPullPlugin.Log.LogInfo($"{h.side} hand grabbed {(held != null ? held.name : "something")} while locked on {h.target.name} (hover held: {h.hoverHeld})");
                }
                h.Release();
                HideFeedback(h);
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
                        h.Release();
                        HideFeedback(h);
                        return;
                    }
                    var before = h.target;
                    Candidate c = h.cand;
                    if (Time.unscaledTime >= h.nextSearch || (c != null && !StillValid(c)))
                    {
                        h.nextSearch = Time.unscaledTime + SearchInterval;
                        c = FindTarget(h, origin, dir);
                    }
                    h.Take(c);
                    if (c == null)
                    {
                        HideFeedback(h);
                        if (gripDown && FlickPullPlugin.DebugLog.Value) Probe(h, origin, dir);
                        return;
                    }
                    // grip already held (or squeezed now) locks on as soon as an item is in line
                    if (grip || gripDown)
                    {
                        Lock(h);
                        DrawFeedback(h, origin, CenterOf(c), FeedbackState.Locked);
                        return;
                    }
                    if (h.target != before) Haptic(h.side, 0.12f, 0.015f);
                    DrawFeedback(h, origin, CenterOf(c), FeedbackState.Aim);
                    break;
                }
                case Phase.Locked:
                {
                    if (!grip || h.cand == null || !StillValid(h.cand)) { h.Release(); HideFeedback(h); return; }
                    Vector3 center = CenterOf(h.cand);
                    Vector3 to = center - origin;
                    float angle = Vector3.Angle(dir, to);
                    // a flick tips the hand off the item: only a steady hand re-aims (moves or drops the lock)
                    bool steady = h.velocity.magnitude < SteadySpeed && h.pitch < SteadyPitch;
                    // sweeping onto another item with a steady hand moves the lock to it
                    if (steady && angle > ConeDegrees * 1.6f && Time.unscaledTime - h.lockedAt > 0.1f && Time.unscaledTime >= h.nextSearch)
                    {
                        h.nextSearch = Time.unscaledTime + SearchInterval;
                        Candidate c = FindTarget(h, origin, dir);
                        if (c != null && c.main != h.target)
                        {
                            h.Take(c);
                            Lock(h);
                            DrawFeedback(h, origin, CenterOf(c), FeedbackState.Locked);
                            return;
                        }
                    }
                    float range = RangeFor(h.hand);
                    if (to.magnitude > range * 1.1f || (steady && angle > LoseLockDegrees))
                    {
                        h.Release(); HideFeedback(h); return;
                    }
                    // ready: held on the target long enough that a flick is on purpose
                    if (!h.ready && Time.unscaledTime - h.lockedAt >= ReadyDelay)
                    {
                        h.ready = true;
                        h.readyAt = Time.unscaledTime;
                        Haptic(h.side, 0.45f, 0.04f);
                    }
                    DrawFeedback(h, origin, center, h.ready ? FeedbackState.Ready : FeedbackState.Locked);
                    bool flicked = Flicked(h, center);
                    // a flick just before ready is kept and fires the moment it is ready
                    if (!h.ready && flicked) { h.earlyFlickAt = Time.unscaledTime; h.earlyFlick = h.velocity; }
                    bool early = h.ready && h.earlyFlickAt >= 0f && Time.unscaledTime - h.earlyFlickAt <= EarlyFlick;
                    // never farther than the game's own distance grab reaches: the lock may hold a little past the range
                    // (so it does not flicker at the edge), but a flick only pulls from within it
                    if (h.ready && to.magnitude <= range && (flicked || early))
                    {
                        h.flick = flicked ? h.velocity : h.earlyFlick;
                        HideFeedback(h);
                        if (h.stored != null) StartTakeOut(h);
                        else if (h.snap) Snap(h);
                        else { Launch(h); if (FlickPullPlugin.PullStacks.Value) LaunchStack(h); }
                    }
                    break;
                }
                case Phase.TakingOut:
                {
                    if (h.target == null || h.target.IsBeingHeld) { Trace(h, "is held now"); h.Release(); return; }
                    if (FinishTakeOut(h)) { Trace(h, "can fly: launching"); Launch(h); }
                    else if (Time.unscaledTime - h.takeOutAt > TakeOutWait)
                    {
                        Trace(h, $"still cannot fly after {TakeOutWait} s");
                        // it left storage but cannot fly (no physics body yet, or frozen): the game's own way
                        if (h.target.isActiveAndEnabled) Snap(h);
                        else
                        {
                            FlickPullPlugin.Log.LogInfo($"{h.target.name} left storage but is not active yet; grab it by hand");
                            h.Release();
                        }
                    }
                    break;
                }
                case Phase.Pulling:
                {
                    if (h.takenFrom != null && h.takenFrom.inStorage != null)
                    {
                        Trace(h, "went back into storage during the pull");
                        Retake(h);
                        return;
                    }
                    if (h.body == null || h.target == null || h.target.IsBeingHeld
                        || (h.parkedSince < 0f && Time.time - h.launchedAt > h.flightTime + 0.4f))
                    {
                        if (h.takenFrom != null) Trace(h, "pull over");
                        h.Release();
                        return;
                    }
                    float d = DistanceToItem(h, h.hand.transform.position);
                    // catch when close, or at its closest pass if it is about to fly by (small items are fast)
                    bool passing = d < PassCatchDistance && d > h.lastCatchDist + 0.002f;
                    h.lastCatchDist = Mathf.Min(h.lastCatchDist, d);
                    // a stack: the first item waits at the hand until the rest is in, then one catch takes them all,
                    // the game's own way (a grab takes the stack's items near the hand), so the hand moves once
                    if (h.parkedSince >= 0f)
                    {
                        if (!grip) { h.Release(); return; }
                        if (!StackPending(h) || Time.time - h.parkedSince > StackWaitMax) Catch(h);
                    }
                    else if (grip && FlickPullPlugin.AutoCatch.Value && !h.caught && (d < CatchDistance || passing))
                    {
                        if (StackPending(h)) h.parkedSince = Time.time;
                        else Catch(h);
                    }
                    // Auto-Catch off: squeezing again near the item catches it (the game's hand does not see it then)
                    else if (gripDown && !FlickPullPlugin.AutoCatch.Value && !h.caught && d < PassCatchDistance)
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
            h.ready = false;
            h.earlyFlickAt = -1f;
            h.colliders = h.body != null ? h.body.GetComponentsInChildren<Collider>() : null;   // a stored gun has no body yet
            Haptic(h.side, 0.2f, 0.02f);
        }

        static Transform AimTransform(InteractionHand hand)
        {
            // the game's own distance-grab line points the way the hand points; else the hand itself
            try
            {
                if (GameApi.DistanceLine?.GetValue(hand) is LineRenderer line && line != null) return line.transform;
            }
            catch (Exception) { }
            return hand.transform;
        }
    }
}
