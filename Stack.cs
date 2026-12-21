// Flick Pull: stacks. When the item pulled is one the game grabs as a stack (loose rounds and the like), the rest
// of the stack is the game's own pick (Throwable.FindMultiGrabCandidates), bundled with the game's
// MultiGrabInstance.Create (no hand), as a grab of a stack bundles them. The bundle flies as one and is caught in
// one grab, so the hand takes its grip once. If it hits something on the way, or is not caught, the game breaks
// it up (MultiGrabInstance.Dissolve) and the rounds scatter.

using System;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    public sealed partial class FlickPullBehaviour
    {
        void GatherStack(Hand h)
        {
            Component thr = h.target != null ? (Component)h.target.throwable : null;
            if (thr == null) return;
            if (!(GameApi.Call(thr, "CanMultiGrab") is bool can) || !can) return;
            if (!(GameApi.Call(thr, "FindMultiGrabCandidates") is System.Collections.IList found) || found.Count == 0) return;
            try
            {
                Component bundle = GameApi.MakeStack(thr, found, out Component instance, out string how);
                Interactable it = bundle != null ? bundle.GetComponentInParent<Interactable>() : null;
                Rigidbody body = bundle != null ? bundle.GetComponentInParent<Rigidbody>() : null;
                if (FlickPullPlugin.DebugLog.Value || it == null || body == null || body.isKinematic)
                    FlickPullPlugin.Log.LogInfo($"stack: {h.target.name} with {found.Count} picked by the game -> {how}; " +
                        $"bundle {(bundle != null ? bundle.name : "none")}, body {(body == null ? "none" : body.isKinematic ? "frozen" : "free")}");
                if (it != null && body != null && !body.isKinematic)
                {
                    h.target = it;
                    h.body = body;
                    h.colliders = body.GetComponentsInChildren<Collider>();
                    h.bundle = instance;
                }
                else if (instance != null) GameApi.Dissolve(instance);
            }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                FlickPullPlugin.Log.LogInfo($"stack: bundling {h.target.name} failed ({inner.GetType().Name}: {inner.Message}); pulling it alone");
            }
        }
    }
}
