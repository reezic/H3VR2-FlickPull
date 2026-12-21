// The flick (hand motion in tracking space, so walking and turning never count), the flight (a ballistic arc
// shaped by the flick, steered toward the moving hand at a rate that does not depend on the physics rate, with
// the item's drag cancelled while it flies), the catch, and the game's own way for items that cannot fly.

using System;
using System.Collections.Generic;
using System.Linq;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        const float MaxLaunchSpeed = 25f;
        const float MaxSwing = 7f;              // m/s of flick-shaped sideways or upward launch
        const float MaxSteerRate = 10f;         // 1/s of correction toward the hand at full guidance (Locked)
        const float SteerCutoff = 0.05f;        // the last part of the flight is not steered
        // Flight Guidance (0 = free throw, 1 = locked on the arc): see Launch and Steer
        static float Guidance => Mathf.Clamp01(FlickPullPlugin.FlightGuidance.Value);

        // flick thresholds per sensitivity: hand speed toward the player (m/s), wrist pitch speed (rad/s)
        static readonly float[] FlickSpeed = { 1.5f, 1.0f, 0.7f };
        static readonly float[] FlickPitch = { 9f, 6.5f, 4.5f };

        // ---------------------------------------------------------------------------------------------------------
        // the hand's motion

        void TrackMotion(Hand h)
        {
            if (h.controller == null && driver != null)
            {
                try { h.controller = (h.side == Footlong.Input.XRHand.Left ? GameApi.LeftController : GameApi.RightController)?.GetValue(driver) as Transform; }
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
                // wrist pitch only: the turn about the controller's own sideways axis. Twisting the wrist or
                // waving it side to side does not count.
                Quaternion delta = rot * Quaternion.Inverse(h.lastRot);
                delta.ToAngleAxis(out float deg, out Vector3 axis);
                if (deg > 180f) { deg = 360f - deg; axis = -axis; }
                float up = 0f;
                if (deg > 0.01f && !float.IsNaN(axis.x))
                {
                    Vector3 w = axis * (deg * Mathf.Deg2Rad / dt);
                    Vector3 side = rot * Vector3.right;
                    up = Mathf.Abs(Vector3.Dot(w, side));   // the wrist snapping about its sideways axis, either way
                }
                h.pitch = Mathf.Lerp(h.pitch, up, 0.6f);
            }
            else
            {
                h.velocity = Vector3.zero;
                h.pitch = 0f;
            }
            h.lastPos = pos;
            h.lastRot = rot;
            h.hasLast = true;
        }

        bool Flicked(Hand h, Vector3 itemPos)
        {
            int s = Mathf.Clamp((int)FlickPullPlugin.FlickSensitivity.Value, 0, 2);
            Vector3 toward = headPos - itemPos;
            toward.y = 0f;
            toward = toward.sqrMagnitude > 1e-4f ? toward.normalized : Vector3.zero;
            float back = Mathf.Max(0f, Vector3.Dot(h.velocity, toward));
            float up = Mathf.Max(0f, h.velocity.y);
            float score = back + up * 0.6f;
            return score > FlickSpeed[s] || (h.pitch > FlickPitch[s] && score > 0.3f);
        }

        // ---------------------------------------------------------------------------------------------------------
        // the flight

        void Launch(Hand h)
        {
            Rigidbody b = h.body;
            Vector3 from = b.worldCenterOfMass;
            Vector3 to = h.hand.transform.position + Vector3.up * 0.05f;
            float dist = Vector3.Distance(from, to);
            Vector3 line = dist > 1e-3f ? (to - from) / dist : Vector3.up;

            // a throw: launched once on an arc that ends in your hand, then real physics (gravity, drag, collisions)
            // with a light correction toward the hand (Steer). The flick shapes it: the part of the hand's motion
            // straight back toward you makes it quicker, the rest (up, or to the side) sends it out that way a little
            // first, and the correction brings it round.
            Vector3 flick = h.flick;
            float back = Mathf.Max(0f, Vector3.Dot(flick, line));
            Vector3 across = flick - Vector3.Dot(flick, line) * line;
            float t = Mathf.Clamp(0.4f + dist * 0.05f, 0.45f, 1.0f) / (1f + 0.15f * back);
            h.flightTime = Mathf.Max(0.35f, t);
            Vector3 swing = Vector3.ClampMagnitude(across * Mathf.Clamp(dist * 0.35f, 0.4f, 2f), MaxSwing);

            // Flight Guidance blends a set arc and a free throw. The launch takes part of the flick's swing (35% when
            // free, all of it when locked); a share of that (the guidance) is curved back by a steady bend, so the
            // flight sweeps out and comes round on a set curve; the rest is only nudged back by the correction in
            // Steer (none when free, strong when locked). Locked is the old fixed arc: always reaches the hand.
            float guide = Guidance;
            h.guide = guide;
            float keep = Mathf.Lerp(0.35f, 1f, guide);
            h.gravity = b.useGravity ? Physics.gravity : Vector3.zero;
            h.bend = -2f * swing * guide / h.flightTime;
            h.blocked = false;
            b.WakeUp();
            b.linearVelocity = Ballistic(from, to, h.flightTime, h.gravity + h.bend) + swing * (keep - guide);
            swing *= keep;
            b.angularVelocity *= 0.1f;
            h.launchedAt = Time.time;
            h.phase = Phase.Pulling;
            h.caught = false;
            h.reportedMiss = false;
            h.lastCatchDist = float.MaxValue;
            if (h.colliders == null) h.colliders = b.GetComponentsInChildren<Collider>();
            h.contact = b.gameObject.GetComponent<FlightContact>();
            if (h.contact == null) h.contact = b.gameObject.AddComponent<FlightContact>();
            h.contact.Begin(h.hand, h.target.name);
            Haptic(h.side, 0.6f, 0.06f);
            if (FlickPullPlugin.Sound.Value) GameSound.PullSound(h.hand);
            FlickPullPlugin.Log.LogInfo($"{h.side} hand pulls {h.target.name} from {dist:F1} m ({h.flightTime:F2} s, swing {swing.magnitude:F1} m/s)");
        }

        static Vector3 Ballistic(Vector3 from, Vector3 to, float t, Vector3 g)
        {
            Vector3 v = (to - from) / t - 0.5f * g * t;
            return Vector3.ClampMagnitude(v, MaxLaunchSpeed);
        }

        // every physics step of a flight: the bend of the set curve and a correction toward where the hand is now,
        // both as strong as Flight Guidance says, until the item hits something (a wall, a shelf, another item) or
        // the flight time is up; then it is left to physics. Locked ignores hits and cancels drag (the old arc).
        void Steer(Hand h)
        {
            if (h.phase != Phase.Pulling || h.body == null || h.hand == null || h.caught) return;
            if (h.blocked) return;
            bool locked = h.guide >= 0.999f;
            if (!locked && h.contact != null && h.contact.hit != null)
            {
                h.blocked = true;
                FlickPullPlugin.Log.LogInfo($"{h.side} hand: {h.target.name} hit {h.contact.hit} and stopped");
                if (h.bundle != null) { GameApi.Dissolve(h.bundle); h.bundle = null; }
                return;
            }
            float dt = Time.fixedDeltaTime;
            float remaining = h.flightTime - (Time.time - h.launchedAt);
            if (remaining < -0.2f) return;
            Rigidbody b = h.body;
            Vector3 v = b.linearVelocity;
            if (locked) v *= 1f + b.linearDamping * dt;
            if (remaining > 0f) v += h.bend * dt;
            float rate = MaxSteerRate * h.guide;
            if (remaining >= SteerCutoff && rate > 0f)
            {
                Vector3 to = h.hand.transform.position + Vector3.up * 0.05f;
                Vector3 want = Ballistic(b.worldCenterOfMass, to, remaining, h.gravity + h.bend);
                v = Vector3.Lerp(v, want, 1f - Mathf.Exp(-rate * dt));
            }
            b.linearVelocity = v;
        }

        float DistanceToItem(Hand h, Vector3 p)
        {
            float best = Vector3.Distance(p, h.body.worldCenterOfMass);
            if (h.colliders != null)
                foreach (var c in h.colliders)
                    if (c != null && c.enabled) best = Mathf.Min(best, Vector3.Distance(p, c.bounds.ClosestPoint(p)));
            return best;
        }

        // ---------------------------------------------------------------------------------------------------------
        // into the hand

        GrabPoint NearestGrabPoint(Hand h)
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
            return best;
        }

        void Catch(Hand h)
        {
            h.caught = true;
            h.catchCheckAt = Time.unscaledTime + 0.15f;
            try
            {
                h.body.linearVelocity = h.velocity;
                h.body.angularVelocity = Vector3.zero;
                h.hand.ForceGrab(h.target, NearestGrabPoint(h), InteractionHand.GrabInput.Grip);
                Haptic(h.side, 0.5f, 0.04f);
            }
            catch (Exception e)
            {
                // leave it in the air: the player can still grab it the normal way
                FlickPullPlugin.Log.LogWarning($"catch failed ({e.GetType().Name}: {e.Message}); grab it by hand");
            }
        }

        // the game's own way for items it allows but that cannot fly (frozen, or no physics body): straight to
        // the hand, as the game's own distance grab does
        void Snap(Hand h)
        {
            try
            {
                if (FlickPullPlugin.Sound.Value) GameSound.PullSound(h.hand);
                Haptic(h.side, 0.6f, 0.06f);
                h.hand.ForceGrab(h.target, NearestGrabPoint(h), InteractionHand.GrabInput.Grip);
                FlickPullPlugin.Log.LogInfo($"{h.side} hand took {h.target.name} straight to the hand (it cannot fly)");
                Trace(h, $"after ForceGrab: held {h.target.IsBeingHeld}, hand holding {(h.hand.HoldingInteractable != null ? h.hand.HoldingInteractable.name : "nothing")}");
            }
            catch (Exception e)
            {
                FlickPullPlugin.Log.LogWarning($"could not take {h.target.name} ({e.GetType().Name}: {e.Message}); grab it by hand");
            }
            h.Release();
        }

        // ---------------------------------------------------------------------------------------------------------
        // out of storage, the game's own way: GridStorage.TryDistantGrab(slot) takes the stored item at that spot
        // and gives back its Throwable, as for the game's own distance grab. (Only if that cannot be asked, the
        // storage's Remove.) A stored gun has no physics body; the game builds it as the item leaves storage, so
        // the launch waits for it. Nothing is unfrozen by force: an item that stays frozen goes straight to the
        // hand instead (Snap), as the game's own distance grab would.

        void StartTakeOut(Hand h)
        {
            Storable st = h.stored;
            h.stored = null;
            h.phase = Phase.TakingOut;
            h.takeOutAt = Time.unscaledTime;
            try
            {
                h.takenFrom = st;
                if (FlickPullPlugin.DebugLog.Value && h.grid != null)
                    FlickPullPlugin.Log.LogInfo($"[storage] {h.side}: taking {h.target.name} out of {PathOf(h.grid.transform)} " +
                        $"[{string.Join(", ", h.grid.GetComponents<Component>().Select(c => c.GetType().Name))}]" +
                        $"{(h.grid.transform.parent != null ? " under [" + string.Join(", ", h.grid.transform.parent.GetComponents<Component>().Select(c => c.GetType().Name)) + "]" : "")}");
                Trace(h, "before");
                if (GameApi.CanTryDistantGrab && h.grid != null)
                {
                    Component given = GameApi.TryDistantGrab(h.grid, h.slot);
                    Trace(h, $"TryDistantGrab gave {(given != null ? given.name + " (" + given.GetType().Name + ")" : "nothing")}");
                    if (given == null)
                    {
                        FlickPullPlugin.Log.LogInfo($"the game gave nothing from {h.grid.name} there; grab it by hand");
                        h.Release();
                        return;
                    }
                    // the game picks the stored item at that spot: use the one it gave
                    var it = given.GetComponent<Interactable>();
                    if (it == null) it = given.GetComponentInParent<Interactable>();
                    if (it != null)
                    {
                        Interactable main = MainInteractable(it, it.GetComponentInParent<Rigidbody>());
                        h.target = main != null ? main : it;
                    }
                    st = given.GetComponentInParent<Storable>() ?? st;
                }
                if (st != null && st.inStorage != null) { st.inStorage.Remove(st); Trace(h, "after Remove"); }
                h.takenFrom = st;
                if (h.grid != null) h.storageColliders = OwnerColliders(h.grid);
            }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                FlickPullPlugin.Log.LogWarning($"could not take {h.target.name} out of storage: {inner.GetType().Name}: {inner.Message}");
                h.Release();
                return;
            }
            if (FinishTakeOut(h)) Launch(h);
        }

        // The InVentO machine takes some loose items back in (in a test: meat, mustard and ornaments, while
        // attachments flew out fine), and catches them again mid-flight. Such an item is taken out once more, the
        // game's way, and put straight in the hand, as the game's own distance grab would hold it.
        void Retake(Hand h)
        {
            Storable st = h.takenFrom;
            Component storage = st.inStorage as Component;
            string where = storage != null ? storage.name : "storage";
            GameApi.LogStorageMembers(storage);
            if (h.retaken)
            {
                FlickPullPlugin.Log.LogInfo($"{h.target.name} went back into {where} again; grab it by hand");
                h.Release();
                return;
            }
            h.retaken = true;
            try
            {
                Interactable item = h.target;
                if (st.inStorage != null) st.inStorage.Remove(st);
                Trace(h, "taken out again (Remove), into the hand");
                if (!item.isActiveAndEnabled)
                {
                    FlickPullPlugin.Log.LogInfo($"{item.name} is out of {where} but not active; grab it by hand");
                    h.Release();
                    return;
                }
                h.hand.ForceGrab(item, NearestGrabPoint(h), InteractionHand.GrabInput.Grip);
                FlickPullPlugin.Log.LogInfo($"{h.side} hand: {item.name} went back into {where}; took it straight to the hand");
            }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                FlickPullPlugin.Log.LogWarning($"could not take {h.target.name} out of {where} again: {inner.GetType().Name}: {inner.Message}");
            }
            h.Release();
        }

        // The storage and whatever it belongs to: every collider under the owner (the InVentO machine is the grid's
        // parent), plus those of sensors the owner points to (InVentO.objectSensor). InVentO catches items thrown
        // into it (ThrowTriggerEnter), and a flick-pulled item starts inside it, so it was caught mid-flight.
        static Collider[] OwnerColliders(GridStorage grid)
        {
            var all = new System.Collections.Generic.HashSet<Collider>();
            Transform root = grid.transform.parent != null ? grid.transform.parent : grid.transform;
            foreach (Collider c in root.GetComponentsInChildren<Collider>(true)) all.Add(c);
            foreach (Component owner in root.GetComponents<Component>())
            {
                if (owner == null || owner.GetType().Namespace != "Footlong") continue;
                foreach (var f in owner.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    if (!typeof(Component).IsAssignableFrom(f.FieldType)) continue;
                    if (f.Name.IndexOf("sensor", StringComparison.OrdinalIgnoreCase) < 0 && f.Name.IndexOf("trigger", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        if (f.GetValue(owner) is Component s && s != null)
                            foreach (Collider c in s.GetComponentsInChildren<Collider>(true)) all.Add(c);
                    }
                    catch (Exception) { }
                }
            }
            all.RemoveWhere(c => c == null);
            return all.ToArray();
        }

        // Debug Log only: one line about the item taken out of storage, to see what a storage does with it
        static void Trace(Hand h, string what)
        {
            if (!FlickPullPlugin.DebugLog.Value || h.target == null) return;
            try
            {
                Storable st = h.takenFrom;
                Rigidbody rb = h.target.GetComponentInParent<Rigidbody>();
                string where = st == null ? "?" : st.inStorage == null ? "out" : PathOf((st.inStorage as Component)?.transform);
                FlickPullPlugin.Log.LogInfo($"[storage] {h.side} {h.target.name}: {what} | in storage: {where}, " +
                    $"body {(rb == null ? "none" : rb.isKinematic ? "frozen" : "free")}, active {h.target.isActiveAndEnabled}, " +
                    $"held {h.target.IsBeingHeld}, parent {PathOf(h.target.transform.parent)}, at {h.target.transform.position:F2}");
            }
            catch (Exception e) { FlickPullPlugin.Log.LogInfo($"[storage] trace failed: {e.Message}"); }
        }

        static string PathOf(Transform t)
        {
            if (t == null) return "none";
            string s = t.name;
            for (int i = 0; i < 3 && t.parent != null; i++) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }

        bool FinishTakeOut(Hand h)
        {
            Rigidbody body = h.target.GetComponentInParent<Rigidbody>();
            if (body == null || !body.gameObject.activeInHierarchy || body.isKinematic) return false;
            if (body.GetComponent<GridStorage>() != null) return false;     // still parked in something
            h.body = body;
            // where the player saw it: if Remove left it somewhere else, it starts from its slot
            Vector3 off = h.slot - body.worldCenterOfMass;
            if (off.sqrMagnitude > 0.3f * 0.3f)
            {
                body.transform.position += off;
                Physics.SyncTransforms();
            }
            h.colliders = body.GetComponentsInChildren<Collider>();
            h.IgnoreStorage(true);
            if (h.storageColliders != null)
                Trace(h, $"its {h.colliders.Length} collider(s) ignore the storage's {h.storageColliders.Length} for the flight");
            return true;
        }
    }

    // Put on a pulled item for its flight: notes the first real hit (not the player's body, not a light touch, not in
    // the first moment while it leaves what it lay on). Flick Pull stops steering then. The item you pull still
    // bounces off your palm (tricks); the rest of a stack (passThrough) passes through the player and the hands
    // instead, so a round does not bounce away before it joins the stack, and the palm is no hit for it. Undone
    // when the pull ends.
    public sealed class FlightContact : MonoBehaviour
    {
        public string hit;
        float since;
        Transform player;
        Collider[] mine, theirs;

        bool passThrough;

        public void Begin(InteractionHand hand, string item, bool passThrough = false)
        {
            this.passThrough = passThrough;
            hit = null;
            since = Time.time;
            enabled = true;
            Player p = null;
            try { p = Singleton<Player>.I; } catch (Exception) { }
            player = p != null ? p.transform : hand != null ? hand.transform.root : null;
            Ignore(false);
            if (passThrough)
            {
                mine = GetComponentsInChildren<Collider>();
                theirs = PlayerColliders(p);
                Ignore(true);
            }
        }

        public void End() { Ignore(false); hit = null; enabled = false; }

        void OnDestroy() => Ignore(false);

        void Ignore(bool on)
        {
            if (mine == null || theirs == null) return;
            foreach (Collider a in mine)
                if (a != null)
                    foreach (Collider b in theirs)
                        if (b != null && !b.isTrigger) Physics.IgnoreCollision(a, b, on);
            if (!on) { mine = null; theirs = null; }
        }

        // the player's own colliders, both hands and what they hold: refreshed at most every half second
        static Collider[] cached;
        static float cachedAt = -1f;
        static Collider[] PlayerColliders(Player p)
        {
            if (cached != null && Time.unscaledTime - cachedAt < 0.5f) return cached;
            var all = new HashSet<Collider>();
            if (p != null)
            {
                foreach (Collider c in p.transform.GetComponentsInChildren<Collider>(true)) all.Add(c);
                foreach (InteractionHand h in new[] { p.LeftInteractionHand, p.RightInteractionHand })
                    if (h != null) foreach (Collider c in h.transform.GetComponentsInChildren<Collider>(true)) all.Add(c);
            }
            all.Remove(null);
            cached = new Collider[all.Count];
            all.CopyTo(cached);
            cachedAt = Time.unscaledTime;
            return cached;
        }

        void OnCollisionEnter(Collision c)
        {
            if (!enabled || hit != null || c == null || c.collider == null) return;
            if (Time.time - since < HitGraceTime) return;
            if (player != null && c.collider.transform.IsChildOf(player)) return;
            if (passThrough && c.collider.GetComponentInParent<InteractionHand>() != null) return;
            Rigidbody body = GetComponent<Rigidbody>();
            float taken = body != null && body.mass > 0f ? c.impulse.magnitude / body.mass : c.relativeVelocity.magnitude;
            if (taken < HitSpeedMin) return;
            hit = c.collider.name;
        }

        const float HitGraceTime = 0.1f, HitSpeedMin = 0.8f;
    }
}
