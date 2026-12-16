// The game's own rules and parts that Flick Pull uses, found by reflection when the player first exists, so a game
// update that renames something only turns that part off (and says so in the log) instead of breaking the mod.
//
// Init() writes one "game hooks" line to LogOutput.log: what was found and what was not, plus the game's members
// whose names mention distance grabs, so a missing hook can be wired from a player's log.

using System;
using System.Collections;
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

        // fields of the game's own objects
        public static FieldInfo DistanceLine;           // InteractionHand.distanceGrabLine: where the hand points
        public static FieldInfo LeftController, RightController;   // HandTrackingDriver: the tracked controllers
        public static FieldInfo AllStored;              // GridStorage.allStored: what a storage holds
        static FieldInfo rangeField;                    // InteractionHand: the distance-grab range, if it is a field
        static PropertyInfo rangeProperty;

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
                report.Append(Found(" aim line", DistanceLine)).Append(Found(", controllers", LeftController))
                      .Append(Found(", storage contents", AllStored));

                var names = new HashSet<string> { "Sosig", "SosigLink", "SosigBody", "SosigHand", "SosigInventory" };
                EnemyBody = gameTypes.Where(t => names.Contains(t.Name) && typeof(Component).IsAssignableFrom(t)).ToArray();
                report.Append($", enemy body types {EnemyBody.Length}/{names.Count}");

                FindPause();
                FindRange(report);
                FindCanDistantGrab(report);
                FindStorageGates(report);
                report.Append(" | distance-grab members: ").Append(DistanceMembers());
            }
            catch (Exception e) { report.Append(" | lookup failed: " + e.Message); }
            FlickPullPlugin.Log.LogInfo(report.ToString());
        }

        static string Found(string what, object o) => what + (o != null ? " ok" : " MISSING");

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
        // the game's own distance-grab range, so Flick Pull reaches exactly as far as the game's own grab

        static readonly string[] RangeWords = { "range", "maxdist", "maxdistance", "distance", "dist", "length", "reach" };
        static readonly string[] NotRangeWords = { "speed", "time", "delay", "duration", "angle", "radius", "width", "force",
            "haptic", "sound", "min", "offset", "scale", "smooth", "lerp" };

        static void FindRange(StringBuilder report)
        {
            var found = new List<(int score, MemberInfo m)>();
            for (Type t = typeof(InteractionHand); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
            {
                foreach (var f in t.GetFields(Inst | BindingFlags.DeclaredOnly))
                    if (f.FieldType == typeof(float)) Score(f, f.Name, found);
                foreach (var p in t.GetProperties(Inst | BindingFlags.DeclaredOnly))
                    if (p.PropertyType == typeof(float) && p.GetIndexParameters().Length == 0 && p.CanRead) Score(p, p.Name, found);
            }
            found.Sort((a, b) => b.score.CompareTo(a.score));
            if (found.Count > 0 && (found.Count == 1 || found[0].score > found[1].score))
            {
                rangeField = found[0].m as FieldInfo;
                rangeProperty = found[0].m as PropertyInfo;
                report.Append($" | range: InteractionHand.{found[0].m.Name}");
            }
            else
                report.Append(" | range: NOT FOUND, using the Pull Range setting"
                    + (found.Count > 0 ? " (unsure between " + string.Join(", ", found.Select(x => x.m.Name)) + ")" : ""));
        }

        static void Score(MemberInfo m, string name, List<(int, MemberInfo)> found)
        {
            string n = name.ToLowerInvariant();
            if (!n.Contains("distan") && !n.Contains("pull")) return;
            if (!n.Contains("grab") && !n.Contains("pull")) return;
            if (NotRangeWords.Any(w => n.Contains(w))) return;
            int s = 0;
            for (int i = 0; i < RangeWords.Length; i++) if (n.Contains(RangeWords[i])) s = System.Math.Max(s, RangeWords.Length - i);
            if (n.Contains("max")) s += 2;
            if (s > 0) found.Add((s, m));
        }

        // the game's range for this hand, or null if it cannot be read
        public static float? GameRange(InteractionHand hand)
        {
            try
            {
                object v = rangeField != null ? rangeField.GetValue(hand) : rangeProperty?.GetValue(hand);
                if (v is float f && f >= 0.5f && f <= 100f) return f;
            }
            catch (Exception) { }
            return null;
        }

        public static bool HasGameRange => rangeField != null || rangeProperty != null;

        // ---------------------------------------------------------------------------------------------------------
        // CanDistantGrab: the game's own yes / no for its distance grab. Its shape is not known in advance, so any
        // method of that name that returns bool and takes only the hand and / or parts of the item is wired.
        //
        // Safety: if it refuses every item for a while (for example because it only answers while B / Y is held),
        // it is switched off and Flick Pull falls back to its own rules.

        sealed class Gate
        {
            public string name;
            public Func<InteractionHand, Component, Component, object> invoke;   // (hand, owner, item); null result = not asked
            public int yes, no;
            public HashSet<int> refused = new HashSet<int>();
            public bool off;
        }

        static readonly List<Gate> itemGates = new List<Gate>();
        static readonly List<Gate> storageGates = new List<Gate>();

        static void FindCanDistantGrab(StringBuilder report)
        {
            var methods = gameTypes.SelectMany(t => SafeMethods(t))
                .Where(m => m.Name == "CanDistantGrab" && m.ReturnType == typeof(bool)).ToList();
            var used = new List<string>();
            foreach (var m in methods)
            {
                var g = Wire(m);
                if (g == null) continue;
                // a storage's own CanDistantGrab belongs with the storage checks
                if (typeof(GridStorage).IsAssignableFrom(m.DeclaringType)) storageGates.Add(g); else itemGates.Add(g);
                used.Add(g.name);
            }
            report.Append(methods.Count == 0 ? " | CanDistantGrab: NOT FOUND, using Flick Pull's own rules"
                : " | CanDistantGrab: " + string.Join(", ", methods.Select(m => Sig(m) + (used.Contains(Sig(m)) ? " used" : " NOT USABLE"))));
        }

        // storage: methods on GridStorage that answer whether an item may be taken out
        static void FindStorageGates(StringBuilder report)
        {
            var words = new[] { "CanRemove", "CanTake", "CanGrab", "CanWithdraw", "AllowRemove", "AllowsRemove" };
            var methods = SafeMethods(typeof(GridStorage))
                .Where(m => m.ReturnType == typeof(bool) && words.Any(w => m.Name.StartsWith(w, StringComparison.Ordinal))).ToList();
            foreach (var m in methods)
            {
                var g = Wire(m);
                if (g != null) storageGates.Add(g);
            }
            var bools = typeof(GridStorage).GetFields(Inst).Where(f => f.FieldType == typeof(bool)).Select(f => f.Name)
                .Concat(typeof(GridStorage).GetProperties(Inst).Where(p => p.PropertyType == typeof(bool)).Select(p => p.Name));
            report.Append(storageGates.Count == 0 ? " | storage checks: none found" : " | storage checks: " + string.Join(", ", storageGates.Select(g => g.name)))
                  .Append(" (GridStorage flags: " + string.Join(", ", bools) + ")");
        }

        static IEnumerable<MethodInfo> SafeMethods(Type t)
        {
            try { return t.GetMethods(Any | BindingFlags.DeclaredOnly); }
            catch (Exception) { return new MethodInfo[0]; }
        }

        static string Sig(MethodInfo m) =>
            $"{m.DeclaringType.Name}.{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})";

        // wires a call whose owner is the hand or a part of the item / storage, and whose arguments are only the
        // hand, parts of the item, or plain bools (passed as false: "not player input", as for a remote grab)
        static Gate Wire(MethodInfo m)
        {
            var ps = m.GetParameters();
            Type self = m.DeclaringType;
            if (ps.Any(p => p.IsOut || p.ParameterType.IsByRef)) return null;
            if (!ps.All(p => Supported(p.ParameterType))) return null;
            if (!m.IsStatic && !typeof(InteractionHand).IsAssignableFrom(self) && !typeof(Component).IsAssignableFrom(self)) return null;
            return new Gate
            {
                name = Sig(m),
                invoke = (hand, owner, item) =>
                {
                    object target = null;
                    if (!m.IsStatic)
                    {
                        target = typeof(InteractionHand).IsAssignableFrom(self) ? hand : (Part(self, owner) ?? Part(self, item));
                        if (target == null) return null;
                    }
                    var args = new object[ps.Length];
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type p = ps[i].ParameterType;
                        if (p.IsAssignableFrom(typeof(InteractionHand))) args[i] = hand;
                        else if (p == typeof(bool)) args[i] = false;
                        else if (p == typeof(GameObject)) args[i] = item != null ? item.gameObject : null;
                        else if (p == typeof(Transform)) args[i] = item != null ? item.transform : null;
                        else args[i] = Part(p, item) ?? Part(p, owner);
                        if (args[i] == null) return null;
                    }
                    return m.Invoke(target, args);
                }
            };
        }

        static bool Supported(Type p) => p.IsAssignableFrom(typeof(InteractionHand)) || p == typeof(bool) || p == typeof(GameObject)
            || p == typeof(Transform) || typeof(Component).IsAssignableFrom(p) || p.IsInterface;

        // the part of an item (or storage) of a given type
        static Component Part(Type t, Component thing)
        {
            if (thing == null) return null;
            if (t.IsInstanceOfType(thing)) return thing;
            var c = thing.GetComponent(t);
            if (c == null) c = thing.GetComponentInParent(t);
            if (c == null) c = thing.GetComponentInChildren(t, true);
            return c;
        }

        // true / false: the game's answer. null: the game has no usable check, Flick Pull's own rules decide
        public static bool? CanDistantGrab(InteractionHand hand, Interactable item) => Ask(itemGates, hand, item, item);

        // for an item in storage: the storage's own checks, then the item's
        public static bool? CanTakeOut(InteractionHand hand, GridStorage storage, Interactable item)
        {
            bool? s = Ask(storageGates, hand, storage, item);
            if (s == false) return false;
            bool? i = Ask(itemGates, hand, item, item);
            if (i == false) return false;
            return s == true || i == true ? true : (bool?)null;
        }

        static bool? Ask(List<Gate> gates, InteractionHand hand, Component owner, Component item)
        {
            bool? result = null;
            foreach (var g in gates)
            {
                if (g.off) continue;
                object r;
                try { r = g.invoke(hand, owner, item); }
                catch (Exception e) { Off(g, e); continue; }
                if (!(r is bool b)) continue;
                Count(g, b, item);
                if (g.off) continue;
                if (!b) return false;
                result = true;
            }
            return result;
        }

        static void Count(Gate g, bool b, Component item)
        {
            if (b) { g.yes++; return; }
            g.no++;
            if (item != null) g.refused.Add(item.GetInstanceID());
            // refuses everything: it does not mean what Flick Pull needs (or needs B / Y held). Stop asking it.
            if (g.yes == 0 && g.no >= 60 && g.refused.Count >= 5)
            {
                g.off = true;
                FlickPullPlugin.Log.LogInfo($"the game's {g.name} refused every item ({g.refused.Count} items): ignoring it, using Flick Pull's own rules");
            }
        }

        static void Off(Gate g, Exception e)
        {
            g.off = true;
            var inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
            FlickPullPlugin.Log.LogInfo($"the game's {g.name} cannot be asked here ({inner.GetType().Name}: {inner.Message}): ignoring it");
        }

        // ---------------------------------------------------------------------------------------------------------
        // the game's members that mention distance grabs, for the report

        static string DistanceMembers()
        {
            var types = new[] { "InteractionHand", "Interactable", "Throwable", "Storable", "GridStorage", "Pocket", "Player" };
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
