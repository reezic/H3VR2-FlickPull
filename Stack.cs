// Flick Pull: stacks (to-do 7). When the item pulled is one the game grabs as a stack (loose rounds and the like),
// the rest of the stack, the game's own pick (Throwable.FindMultiGrabCandidates), flies too: each item on its own,
// a moment after the one before, on its own throw. The hand catches the first; the others wait at the hand as they
// come close, and join the stack in the hand together once the last is in: the game's MultiGrabInstance.AddChild
// when the hand holds a stack, or MultiGrabInstance.Create with the hand when it holds one item. Items that are not caught fly on and land, each on its own.

using System;
using System.Collections.Generic;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        const float StackDelay = 0.06f;         // s between one item's launch and the next
        const float StackSpread = 0.25f;        // m/s of sideways scatter per item, so they do not fly as one
        const float JoinDistance = 0.2f;        // from the hand to an item: it joins the stack in the hand
        const int MaxStack = 30;
        const float StackWaitMax = 0.8f;       // s the first item waits at the hand for the rest of its stack

        sealed class Follower
        {
            public Hand owner;
            public Component throwable;
            public Interactable item;
            public Rigidbody body;
            public Collider[] colliders;
            public FlightContact contact;
            public float launchAt, launchedAt, flightTime;
            public Vector3 gravity, spread;
            public bool launched, blocked, done, arrived;
            public float arrivedAt;
        }

        readonly List<Follower> followers = new List<Follower>();
        static readonly System.Random scatter = new System.Random();

        void LaunchStack(Hand h)
        {
            Component main = h.target != null ? (Component)h.target.throwable : null;
            if (main == null) return;
            if (!(GameApi.Call(main, "CanMultiGrab") is bool can) || !can) return;
            if (!(GameApi.Call(main, "FindMultiGrabCandidates") is System.Collections.IList found) || found.Count == 0) return;
            int n = 0;
            foreach (object o in found)
            {
                if (!(o is Component t) || t == null || ReferenceEquals(t, main) || n >= MaxStack) continue;
                Interactable it = GameApi.Get(t, "interactable") as Interactable;
                if (it == null) it = t.GetComponentInParent<Interactable>();
                Rigidbody body = t.GetComponentInParent<Rigidbody>();
                if (it == null || body == null || body.isKinematic || it.IsBeingHeld || body == h.body) continue;
                n++;
                var side = new Vector3((float)scatter.NextDouble() - 0.5f, (float)scatter.NextDouble() * 0.5f, (float)scatter.NextDouble() - 0.5f);
                followers.Add(new Follower
                {
                    owner = h, throwable = t, item = it, body = body,
                    colliders = body.GetComponentsInChildren<Collider>(),
                    launchAt = Time.time + StackDelay * n,
                    spread = side.normalized * StackSpread,
                });
            }
            if (n > 0) FlickPullPlugin.Log.LogInfo($"stack: {n} more {h.target.name} follow ({found.Count} picked by the game)");
        }

        void LaunchFollower(Follower f)
        {
            Rigidbody b = f.body;
            Vector3 from = b.worldCenterOfMass;
            Vector3 to = f.owner.hand.transform.position + Vector3.up * 0.05f;
            float dist = Vector3.Distance(from, to);
            f.flightTime = Mathf.Max(0.35f, Mathf.Clamp(0.4f + dist * 0.05f, 0.45f, 1.0f));
            f.gravity = b.useGravity ? Physics.gravity : Vector3.zero;
            b.WakeUp();
            b.linearVelocity = Ballistic(from, to, f.flightTime, f.gravity) + f.spread;
            b.angularVelocity *= 0.1f;
            f.launched = true;
            f.launchedAt = Time.time;
            f.contact = b.gameObject.GetComponent<FlightContact>();
            if (f.contact == null) f.contact = b.gameObject.AddComponent<FlightContact>();
            f.contact.Begin(f.owner.hand, f.item.name, passThrough: true);
        }

        // physics steps: launch each one when its moment comes, then the same light correction as the main item
        void SteerStack()
        {
            for (int i = 0; i < followers.Count; i++)
            {
                Follower f = followers[i];
                if (f.done || f.body == null || f.item == null || f.owner.hand == null) { f.done = true; continue; }
                if (!f.launched)
                {
                    if (Time.time >= f.launchAt)
                    {
                        if (f.item.IsBeingHeld || f.body.isKinematic) { f.done = true; continue; }
                        LaunchFollower(f);
                    }
                    continue;
                }
                if (f.arrived)
                {
                    // waiting at the hand for the rest: kept there, so they all join the stack in one go
                    Vector3 at = f.owner.hand.transform.position;
                    f.body.linearVelocity = Vector3.ClampMagnitude((at - f.body.worldCenterOfMass) / 0.06f, 10f);
                    f.body.angularVelocity *= 0.5f;
                    continue;
                }
                if (f.blocked) continue;
                if (f.contact != null && f.contact.hit != null) { f.blocked = true; continue; }
                float remaining = f.flightTime - (Time.time - f.launchedAt);
                if (remaining < SteerCutoff) continue;
                Vector3 to = f.owner.hand.transform.position + Vector3.up * 0.05f;
                Vector3 want = Ballistic(f.body.worldCenterOfMass, to, remaining, f.gravity);
                f.body.linearVelocity = Vector3.Lerp(f.body.linearVelocity, want, 1f - Mathf.Exp(-SteerRate * Time.fixedDeltaTime));
            }
        }

        // frames: the ones that reach the hand wait there; once none of a hand's stack is still on its way, they all
        // join the stack in the hand at once (each join moves the hand to the stack's new grip, so one join, not one
        // per round)
        void StepStack()
        {
            foreach (Follower f in followers)
            {
                if (f.done || !f.launched) continue;
                if (f.item == null || f.body == null || f.item.IsBeingHeld) { f.done = true; continue; }
                if (f.arrived)
                {
                    if (Time.time - f.arrivedAt > 1.2f) f.done = true;     // the hand never got the first one
                    continue;
                }
                if (Time.time - f.launchedAt > f.flightTime + 0.6f) { f.done = true; continue; }
                if (!f.blocked && Near(f)) Arrive(f);
            }
            JoinWaiting(left);
            JoinWaiting(right);
            for (int i = followers.Count - 1; i >= 0; i--)
                if (followers[i].done)
                {
                    if (followers[i].contact != null) followers[i].contact.End();
                    followers.RemoveAt(i);
                }
        }

        bool Near(Follower f)
        {
            Vector3 p = f.owner.hand.transform.position;
            float best = Vector3.Distance(p, f.body.worldCenterOfMass);
            if (f.colliders != null)
                foreach (var c in f.colliders)
                    if (c != null && c.enabled) best = Mathf.Min(best, Vector3.Distance(p, c.bounds.ClosestPoint(p)));
            return best < JoinDistance;
        }

        void Arrive(Follower f)
        {
            InteractionHand hand = f.owner.hand;
            // the main item was missed and the hand is empty: this one is caught like it, if grip is still held
            if (!hand.IsHoldingSomething && f.owner.phase == Phase.Idle)
            {
                if (GripHeld(f.owner) && FlickPullPlugin.AutoCatch.Value)
                {
                    try { hand.ForceGrab(f.item, NearestGrabPoint(f.item, hand), InteractionHand.GrabInput.Grip); }
                    catch (Exception e) { FlickPullPlugin.Log.LogInfo($"stack: could not catch {f.item.name} ({e.Message})"); }
                }
                f.done = true;
                return;
            }
            f.arrived = true;
            f.arrivedAt = Time.time;
        }

        // some of this hand's stack is still on its way (not yet launched, or flying and not stopped by a hit)
        bool StackPending(Hand h)
        {
            foreach (Follower f in followers)
                if (f.owner == h && !f.done && !f.arrived && (!f.launched || !f.blocked)) return true;
            return false;
        }

        void JoinWaiting(Hand h)
        {
            var waiting = new List<Follower>();
            foreach (Follower f in followers)
            {
                if (f.owner != h || f.done) continue;
                if (!f.arrived && (!f.launched || !f.blocked)) return;    // still on its way: wait for it
                if (f.arrived) waiting.Add(f);
            }
            if (waiting.Count == 0 || h.hand == null || !h.hand.IsHoldingSomething || h.phase != Phase.Idle) return;
            Interactable held = h.hand.HoldingInteractable;
            if (held == null) return;
            var adds = new List<Component>();
            foreach (Follower f in waiting) { adds.Add(f.throwable); f.done = true; }
            try
            {
                string how = GameApi.JoinStack(held, adds, h.hand);
                int joined = 0;
                foreach (Component t in adds) if (GameApi.Call(t, "IsMultiGrabChild") is bool j && j) joined++;
                if (joined < adds.Count || FlickPullPlugin.DebugLog.Value)
                    FlickPullPlugin.Log.LogInfo($"stack: {adds.Count} reached the {h.side.ToString().ToLower()} hand; {how}: {joined} joined");
            }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                FlickPullPlugin.Log.LogInfo($"stack: could not add {adds.Count} to the stack in the hand ({inner.GetType().Name}: {inner.Message})");
            }
        }

        static GrabPoint NearestGrabPoint(Interactable item, InteractionHand hand)
        {
            GrabPoint best = null;
            float bestDist = float.MaxValue;
            Vector3 p = hand.transform.position;
            if (item.GrabPoints != null)
                foreach (GrabPoint gp in item.GrabPoints)
                {
                    if (gp == null) continue;
                    float d = (gp.transform.position - p).sqrMagnitude;
                    if (d < bestDist) { bestDist = d; best = gp; }
                }
            return best;
        }

        void DropStack()
        {
            foreach (Follower f in followers) if (f.contact != null) f.contact.End();
            followers.Clear();
        }
    }
}
