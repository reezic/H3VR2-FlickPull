// The game's own distance grab, which Flick Pull follows so it is never stronger than it:
//
//   InteractionHand.distanceGrabDistance       how far it reaches
//   InteractionHand.distanceGrabBlockingMask   what blocks it
//   IDistantGrabbable.CanDistantGrab(point)    whether a thing can be distance-grabbed, aimed at that point
//       (Throwable: a loose item; GridStorage: a stored item at that spot; Pocket; WearableMenu)
//   IDistantGrabbable.TryDistantGrab(point)    the game takes it (out of storage) and returns its Throwable
//   Throwable.distantGrabbable, Throwable.canDistantGrabWhileKinematic
//   GridStorage.canPlayerRemoveItems
//
// All found by reflection when first needed, so a game update that renames one only turns that part off (and
// says so in the "game hooks" line in LogOutput.log) instead of breaking the mod. That line also lists the game's
// members that mention distance grabs when something is missing, so it can be wired from a player's log.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Footlong;
using UnityEngine;

namespace FlickPull
{
    static class GameApi
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static bool Ready { get; private set; }

        public static FieldInfo DistanceLine;           // InteractionHand.distanceGrabLine: where the hand points
        public static FieldInfo LeftController, RightController;   // HandTrackingDriver: the tracked controllers
        public static FieldInfo AllStored;              // GridStorage.allStored: what a storage holds
        static FieldInfo rangeField, blockingMaskField;
        static FieldInfo distantGrabbableField, whileKinematicField, playerRemoveField;
        static Type grabbableType;                      // IDistantGrabbable
        static MethodInfo canDistantGrab, tryDistantGrab;

        // a live enemy's body: their worn and held gear sits under these components
        public static Type[] EnemyBody = new Type[0];

        static Func<bool> paused = () => false;
        static List<Type> gameTypes;

        // ---------------------------------------------------------------------------------------------------------
        public static void Init()
        {
            if (Ready) return;
            Ready = true;
            var report = new StringBuilder("game hooks:");
            try
            {
                gameTypes = GameTypes();
                DistanceLine = typeof(InteractionHand).GetField("distanceGrabLine", Inst);
                LeftController = typeof(HandTrackingDriver).GetField("leftController", Inst);
                RightController = typeof(HandTrackingDriver).GetField("rightController", Inst);
                AllStored = typeof(GridStorage).GetField("allStored", Inst);
                rangeField = Float(typeof(InteractionHand), "distanceGrabDistance");
                blockingMaskField = typeof(InteractionHand).GetField("distanceGrabBlockingMask", Inst);
                if (blockingMaskField != null && blockingMaskField.FieldType != typeof(LayerMask)) blockingMaskField = null;

                grabbableType = gameTypes.FirstOrDefault(t => t.IsInterface && t.Name == "IDistantGrabbable");
                canDistantGrab = grabbableType?.GetMethod("CanDistantGrab", new[] { typeof(Vector3) });
                if (canDistantGrab != null && canDistantGrab.ReturnType != typeof(bool)) canDistantGrab = null;
                tryDistantGrab = grabbableType?.GetMethod("TryDistantGrab", new[] { typeof(Vector3) });

                var throwable = gameTypes.FirstOrDefault(t => t.Name == "Throwable" && typeof(Component).IsAssignableFrom(t));
                distantGrabbableField = Bool(throwable, "distantGrabbable");
                whileKinematicField = Bool(throwable, "canDistantGrabWhileKinematic");
                playerRemoveField = Bool(typeof(GridStorage), "canPlayerRemoveItems");

                var names = new HashSet<string> { "Sosig", "SosigLink", "SosigBody", "SosigHand", "SosigInventory" };
                EnemyBody = gameTypes.Where(t => names.Contains(t.Name) && typeof(Component).IsAssignableFrom(t)).ToArray();
                FindPause();

                report.Append(Found(" aim line", DistanceLine)).Append(Found(", controllers", LeftController))
                      .Append(Found(", storage contents", AllStored))
                      .Append(Found(", range (distanceGrabDistance)", rangeField))
                      .Append(Found(", blocking layers (distanceGrabBlockingMask)", blockingMaskField))
                      .Append(Found(", CanDistantGrab", canDistantGrab)).Append(Found(", TryDistantGrab", tryDistantGrab))
                      .Append(Found(", distantGrabbable", distantGrabbableField))
                      .Append(Found(", canDistantGrabWhileKinematic", whileKinematicField))
                      .Append(Found(", canPlayerRemoveItems", playerRemoveField))
                      .Append($", enemy body types {EnemyBody.Length}/{names.Count}");
                if (rangeField == null) report.Append(" | range NOT FOUND: using the 5 m fallback");
                if (rangeField == null || canDistantGrab == null || tryDistantGrab == null)
                    report.Append(" | distance-grab members: ").Append(DistanceMembers());
            }
            catch (Exception e) { report.Append(" | lookup failed: " + e.Message); }
            FlickPullPlugin.Log.LogInfo(report.ToString());
        }

        static string Found(string what, object o) => what + (o != null ? " ok" : " MISSING");

        static FieldInfo Float(Type t, string name)
        {
            var f = t?.GetField(name, Inst);
            return f != null && f.FieldType == typeof(float) ? f : null;
        }

        static FieldInfo Bool(Type t, string name)
        {
            var f = t?.GetField(name, Inst);
            return f != null && f.FieldType == typeof(bool) ? f : null;
        }

        static List<Type> GameTypes()
        {
            var list = new List<Type>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = asm.GetName().Name;
                if (!n.StartsWith("Footlong", StringComparison.Ordinal) && n != "Assembly-CSharp") continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (var t in types) if (t != null) list.Add(t);
            }
            return list;
        }

        // ---------------------------------------------------------------------------------------------------------
        // pause

        static void FindPause()
        {
            var t = gameTypes.FirstOrDefault(x => x.Name == "Pause");
            if (t == null) return;
            var prop = t.GetProperty("IsPaused", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var field = t.GetField("IsPaused", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null) paused = () => (bool)prop.GetValue(null);
            else if (field != null) paused = () => (bool)field.GetValue(null);
        }

        public static bool Paused()
        {
            try { return paused(); } catch (Exception) { return false; }
        }

        // ---------------------------------------------------------------------------------------------------------
        // reach and line of sight

        public static float? GameRange(InteractionHand hand)
        {
            try
            {
                if (rangeField != null && rangeField.GetValue(hand) is float f && f >= 0.5f && f <= 100f) return f;
            }
            catch (Exception) { }
            return null;
        }

        public static int? BlockingMask(InteractionHand hand)
        {
            try
            {
                if (blockingMaskField != null && blockingMaskField.GetValue(hand) is LayerMask m && m.value != 0) return m.value;
            }
            catch (Exception) { }
            return null;
        }

        // ---------------------------------------------------------------------------------------------------------
        // what the game's distance grab may take

        // the item's Throwable (what the game distance-grabs), if it has one
        public static Component Grabbable(Interactable item) => item != null ? item.throwable as Component : null;

        public static bool IsDistantGrabbable(Component c) => c != null && grabbableType != null && grabbableType.IsInstanceOfType(c);

        // Throwable.distantGrabbable: null if unknown
        public static bool? DistantGrabbable(Component throwable) => ReadBool(distantGrabbableField, throwable);

        // Throwable.canDistantGrabWhileKinematic: null if unknown
        public static bool? WhileKinematic(Component throwable) => ReadBool(whileKinematicField, throwable);

        // GridStorage.canPlayerRemoveItems: null if unknown
        public static bool? PlayerCanRemove(GridStorage g) => ReadBool(playerRemoveField, g);

        static bool? ReadBool(FieldInfo f, object o)
        {
            if (f == null || o == null) return null;
            try { return (bool)f.GetValue(o); } catch (Exception) { return null; }
        }

        // IDistantGrabbable.CanDistantGrab(point): true / false, or null if it cannot be asked (or has been
        // switched off because it refused everything, which would mean Flick Pull asks it the wrong way)
        static int yes, no;
        static readonly HashSet<int> refused = new HashSet<int>();
        static bool canOff;

        public static bool? CanDistantGrab(Component grabbable, Vector3 point)
        {
            if (canOff || canDistantGrab == null || !IsDistantGrabbable(grabbable)) return null;
            bool r;
            try { r = (bool)canDistantGrab.Invoke(grabbable, new object[] { point }); }
            catch (Exception e)
            {
                canOff = true;
                var inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                FlickPullPlugin.Log.LogInfo($"the game's CanDistantGrab cannot be asked here ({inner.GetType().Name}: {inner.Message}): using Flick Pull's own rules");
                return null;
            }
            if (r) { yes++; return true; }
            no++;
            refused.Add(grabbable.GetInstanceID());
            if (yes == 0 && no >= 60 && refused.Count >= 5)
            {
                canOff = true;
                FlickPullPlugin.Log.LogInfo($"the game's CanDistantGrab refused every item ({refused.Count} items): ignoring it, using Flick Pull's own rules");
                return null;
            }
            return false;
        }

        // IDistantGrabbable.TryDistantGrab(point): the game takes the thing at that point (a stored item out of its
        // storage) and returns its Throwable; null if it gave nothing or cannot be asked
        public static Component TryDistantGrab(Component grabbable, Vector3 point)
        {
            if (tryDistantGrab == null || !IsDistantGrabbable(grabbable)) return null;
            return tryDistantGrab.Invoke(grabbable, new object[] { point }) as Component;
        }

        public static bool CanTryDistantGrab => tryDistantGrab != null;

        // Adding an item to what a hand holds, the game's way: a held stack (a MultiGrabInstance) takes it with
        // AddChild(item, true); a single held item and the new one become a stack in the hand with
        // MultiGrabInstance.Create(profile, items, hand, false).
        static Type stackType;
        static MethodInfo createStack, addChild;
        static bool stackLooked, createEase, addEase;

        // the bool a stack method takes: by its name, true when it asks for the smooth pickup (ease / animate /
        // smooth), false when it asks to skip it (instant / snap / immediate); otherwise the given default
        static bool EaseFlag(MethodInfo m, bool fallback)
        {
            var p = m?.GetParameters().LastOrDefault(x => x.ParameterType == typeof(bool));
            string n = p?.Name?.ToLowerInvariant() ?? "";
            if (n.Contains("instant") || n.Contains("snap") || n.Contains("immediate") || n.Contains("skip")) return false;
            if (n.Contains("ease") || n.Contains("anim") || n.Contains("smooth") || n.Contains("lerp")) return true;
            return fallback;
        }

        static string Params(MethodInfo m) => m == null ? "missing" : string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));

        public static string JoinStack(Interactable held, IList<Component> adds, InteractionHand hand)
        {
            if (!stackLooked)
            {
                stackLooked = true;
                stackType = gameTypes?.FirstOrDefault(t => t.Name == "MultiGrabInstance");
                var statics = stackType?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                createStack = statics?.FirstOrDefault(m => m.Name == "Create" && m.GetParameters().Length == 4);
                addChild = stackType?.GetMethods(Inst).FirstOrDefault(m => m.Name == "AddChild" && m.GetParameters().Length == 2);
                if (createStack == null || addChild == null)
                    FlickPullPlugin.Log.LogInfo("stack: MultiGrabInstance " + (stackType != null ? Members(stackType, null) : "not found"));
                createEase = EaseFlag(createStack, true);
                addEase = EaseFlag(addChild, true);
                FlickPullPlugin.Log.LogInfo($"stack: Create({Params(createStack)}) -> {createEase}, AddChild({Params(addChild)}) -> {addEase}");
            }
            // a held stack: the MultiGrabInstance on the held object (or above it)
            Component instance = null;
            if (stackType != null)
                for (Transform t = held.transform; t != null && instance == null; t = t.parent)
                    instance = t.GetComponent(stackType);
            if (instance != null)
            {
                if (addChild == null) return "the hand holds a stack, no AddChild";
                foreach (Component add in adds) addChild.Invoke(instance, new object[] { add, addEase });
                return $"AddChild to the held stack x{adds.Count}";
            }
            Component one = held.throwable;
            if (one == null) return "the hand holds something that is not a stack item";
            if (createStack == null) return "no MultiGrabInstance.Create";
            var list = (System.Collections.IList)Activator.CreateInstance(createStack.GetParameters()[1].ParameterType);
            list.Add(one);
            foreach (Component add in adds) if (!list.Contains(add)) list.Add(add);
            createStack.Invoke(null, new object[] { Get(one, "multiGrabProfile"), list, hand, createEase });
            return $"MultiGrabInstance.Create with the hand, {list.Count} items";
        }

        // a game method or property by name, no arguments: null if it is missing or throws (cached per type)
        static readonly Dictionary<string, MethodInfo> calls = new Dictionary<string, MethodInfo>();
        public static object Call(object o, string name)
        {
            if (o == null) return null;
            string key = o.GetType().FullName + "." + name;
            if (!calls.TryGetValue(key, out MethodInfo m))
            {
                m = o.GetType().GetMethod(name, Any, null, Type.EmptyTypes, null)
                    ?? o.GetType().GetProperty(name, Any)?.GetGetMethod(true);
                calls[key] = m;
            }
            if (m == null) return null;
            try { return m.Invoke(o, null); } catch (Exception) { return null; }
        }

        // ---------------------------------------------------------------------------------------------------------
        // the game's members that mention distance grabs, for the report when something is missing

        // InteractionHand.HoverMask: set to nothing while Flick Pull holds a hand (see FlickPull.HoldHover), its own
        // value kept here and put back. Field or settable property, found once; missing = nothing is held.
        static MemberInfo hoverMember;
        static bool hoverLooked;
        static readonly Dictionary<InteractionHand, int> heldHover = new Dictionary<InteractionHand, int>();

        public static int RealHoverMask(InteractionHand hand)
            => hand != null && heldHover.TryGetValue(hand, out int m) ? m : hand != null ? hand.HoverMask.value : 0;

        public static bool HoldHover(InteractionHand hand, bool hold)
        {
            if (hand == null) return false;
            if (!hoverLooked)
            {
                hoverLooked = true;
                var t = typeof(InteractionHand);
                hoverMember = (MemberInfo)t.GetField("HoverMask", Any) ?? t.GetProperty("HoverMask", Any);
                if (hoverMember is PropertyInfo p && p.GetSetMethod(true) == null)
                    hoverMember = null;
                // a getter-only HoverMask reads a field: the usual names for one
                if (hoverMember == null)
                    foreach (string n in new[] { "<HoverMask>k__BackingField", "hoverMask", "_hoverMask", "m_HoverMask", "hoverLayerMask", "hoverLayers" })
                    {
                        var fi = t.GetField(n, Any);
                        if (fi != null && fi.FieldType == typeof(LayerMask)) { hoverMember = fi; break; }
                    }
                if (hoverMember == null)
                    FlickPullPlugin.Log.LogInfo("InteractionHand.HoverMask cannot be set: the hand may still grab what it passes during a pull. " +
                        "InteractionHand: " + Members(t, new[] { "hover", "grab", "mask", "near", "detect", "overlap", "candidate", "grip" }));
            }
            if (hoverMember == null) return false;
            try
            {
                if (hold)
                {
                    if (!heldHover.ContainsKey(hand)) heldHover[hand] = hand.HoverMask.value;
                    SetMember(hand, new LayerMask { value = 0 });
                }
                else if (heldHover.TryGetValue(hand, out int m))
                {
                    SetMember(hand, new LayerMask { value = m });
                    heldHover.Remove(hand);
                }
                return true;
            }
            catch (Exception e)
            {
                FlickPullPlugin.Log.LogInfo($"InteractionHand.HoverMask cannot be set ({e.Message})");
                hoverMember = null;
                return false;
            }
        }

        static void SetMember(object o, object v)
        {
            if (hoverMember is FieldInfo f) f.SetValue(o, v);
            else ((PropertyInfo)hoverMember).SetValue(o, v, null);
        }

        // once: what the storage's owner (the InVentO machine) and the item types have that could take an item
        // back, so a later version can keep the item out while it flies instead of putting it in the hand
        static bool storageMembersLogged;
        public static void LogStorageMembers(Component storage)
        {
            if (storageMembersLogged || storage == null) return;
            storageMembersLogged = true;
            try
            {
                var parts = new List<string>();
                var owners = new List<Type>();
                for (Transform t = storage.transform; t != null && owners.Count < 6; t = t.parent)
                    foreach (Component c in t.GetComponents<Component>())
                        if (c != null && c.GetType().Namespace == "Footlong" && !owners.Contains(c.GetType())) owners.Add(c.GetType());
                foreach (Type t in owners)
                    if (t.Name != "GridStorage" && t.Name != "Interactable") parts.Add(Members(t, null));
                string[] words = { "distan", "pull", "grab", "collect", "absorb", "suck", "magnet", "deposit", "loose", "release", "store", "auto" };
                foreach (Type t in gameTypes.Where(x => x.Name == "GridStorage" || x.Name == "Storable" || x.Name == "Throwable"))
                    parts.Add(Members(t, words));
                FlickPullPlugin.Log.LogInfo("storage members: " + string.Join(" ", parts));
            }
            catch (Exception e) { FlickPullPlugin.Log.LogInfo("storage members: lookup failed: " + e.Message); }
        }

        static string Members(Type t, string[] words)
        {
            var ms = new List<string>();
            foreach (var m in t.GetMembers(Any | BindingFlags.DeclaredOnly))
            {
                string n = m.Name;
                if (words != null && !words.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (m is MethodInfo mi) { if (mi.IsSpecialName) continue; ms.Add($"{n}({string.Join(",", mi.GetParameters().Select(p => p.ParameterType.Name))}):{mi.ReturnType.Name}"); }
                else if (m is FieldInfo fi) ms.Add($"{n}:{fi.FieldType.Name}");
                else if (m is PropertyInfo pi) ms.Add($"{n}:{pi.PropertyType.Name}");
            }
            return t.Name + " {" + string.Join("; ", ms.Distinct()) + "}";
        }

        static string DistanceMembers()
        {
            var types = new[] { "InteractionHand", "Interactable", "Throwable", "Storable", "GridStorage", "Pocket", "IDistantGrabbable" };
            var parts = new List<string>();
            foreach (var t in gameTypes.Where(x => types.Contains(x.Name)))
            {
                var ms = new List<string>();
                foreach (var m in t.GetMembers(Any | BindingFlags.DeclaredOnly))
                {
                    string n = m.Name;
                    if (n.IndexOf("distan", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (m is MethodInfo mi) { if (mi.IsSpecialName) continue; ms.Add($"{n}({string.Join(",", mi.GetParameters().Select(p => p.ParameterType.Name))}):{mi.ReturnType.Name}"); }
                    else if (m is FieldInfo fi) ms.Add($"{n}:{fi.FieldType.Name}");
                    else if (m is PropertyInfo pi) ms.Add($"{n}:{pi.PropertyType.Name}");
                }
                if (ms.Count > 0) parts.Add(t.Name + " {" + string.Join("; ", ms.Distinct()) + "}");
            }
            return parts.Count > 0 ? string.Join(" ", parts) : "none";
        }

        // ---------------------------------------------------------------------------------------------------------
        // reading the game's private data (storage entries) with cached accessors

        static readonly Dictionary<(Type, string), Func<object, object>> getters = new Dictionary<(Type, string), Func<object, object>>();

        public static object Get(object o, string name)
        {
            if (o == null) return null;
            var key = (o.GetType(), name);
            if (!getters.TryGetValue(key, out var get))
            {
                var f = key.Item1.GetField(name, Inst);
                var p = f == null ? key.Item1.GetProperty(name, Inst) : null;
                get = f != null ? (x => f.GetValue(x)) : p != null ? (Func<object, object>)(x => p.GetValue(x)) : (x => null);
                getters[key] = get;
            }
            return get(o);
        }
    }
}
