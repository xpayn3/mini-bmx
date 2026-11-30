using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Runout.Sim;

namespace Runout.Game
{
    /// A copy of the ride physics' whole state (every field of BikeSim, by reflection: new fields are picked up by
    /// themselves), to put it back later: the replay's "ride from here" and its exit (the replay writes the recorded
    /// sound state into the sim while it plays). Containers are copied INTO the sim's own objects (lists, dictionaries,
    /// arrays keep their identity: readonly fields and anything else holding them stay right). Small plain state objects
    /// of the sim's own (Pcg32, ...) are copied field by field. What is left alone: the host, the tune, the ground, the
    /// crashed bike, delegates, unknown references (they are the world's, not the ride's state).
    public sealed class SimState
    {
        sealed class Plan { public FieldInfo f; public int kind; public Plan[] sub; }
        const int VAL = 0, ARR = 1, LIST = 2, DICT = 3, OBJ = 4;
        static Plan[] _plan;
        static readonly HashSet<string> SKIP = new HashSet<string> { "host", "T", "prof", "crash_sim", "crash_K", "crash_RK", "terrain_pump" };

        readonly object[] _v;
        public readonly float time;

        SimState(object[] v, double t) { _v = v; time = (float)t; }

        static Plan[] Build(Type t, int depth)
        {
            var list = new List<Plan>();
            for (Type ty = t; ty != null && ty != typeof(object); ty = ty.BaseType)
                foreach (var f in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (depth == 0 && SKIP.Contains(f.Name)) continue;
                    Type ft = f.FieldType;
                    if (typeof(Delegate).IsAssignableFrom(ft)) continue;
                    var p = new Plan { f = f, kind = -1 };
                    if (ft.IsValueType || ft == typeof(string)) p.kind = f.IsInitOnly ? -1 : VAL;
                    else if (ft.IsArray) p.kind = ARR;
                    else if (typeof(IDictionary).IsAssignableFrom(ft)) p.kind = DICT;
                    else if (typeof(IList).IsAssignableFrom(ft)) p.kind = LIST;
                    else if (depth == 0 && ft.IsClass && ft.Namespace == "Runout.Sim" && !typeof(IGround).IsAssignableFrom(ft)
                             && !typeof(IRideHost).IsAssignableFrom(ft) && ft != typeof(RideParams))
                    { p.kind = OBJ; p.sub = Build(ft, 1); }
                    if (p.kind >= 0) list.Add(p);
                }
            return list.ToArray();
        }

        static object[] Take(object o, Plan[] plan)
        {
            var v = new object[plan.Length];
            for (int i = 0; i < plan.Length; i++)
            {
                var p = plan[i];
                object x = p.f.GetValue(o);
                if (x == null) { v[i] = null; continue; }
                switch (p.kind)
                {
                    case VAL: v[i] = x; break;
                    case ARR: v[i] = ((Array)x).Clone(); break;
                    case LIST: { var l = (IList)x; var c = new object[l.Count]; l.CopyTo(c, 0); v[i] = c; break; }
                    case DICT:
                    {
                        var d = (IDictionary)x;
                        var c = new DictionaryEntry[d.Count];
                        d.CopyTo(c, 0);
                        v[i] = c;
                        break;
                    }
                    case OBJ: v[i] = new KeyValuePair<object, object[]>(x, Take(x, p.sub)); break;
                }
            }
            return v;
        }

        static void Put(object o, Plan[] plan, object[] v)
        {
            for (int i = 0; i < plan.Length; i++)
            {
                var p = plan[i];
                try
                {
                    object cur = p.f.GetValue(o);
                    switch (p.kind)
                    {
                        case VAL: p.f.SetValue(o, v[i]); break;
                        case ARR:
                        {
                            var a = (Array)v[i];
                            if (a == null) { if (!p.f.IsInitOnly) p.f.SetValue(o, null); break; }
                            if (cur is Array ca && ca.Length == a.Length) Array.Copy(a, ca, a.Length);
                            else if (!p.f.IsInitOnly) p.f.SetValue(o, a.Clone());
                            break;
                        }
                        case LIST:
                        {
                            var a = (object[])v[i];
                            if (a == null || !(cur is IList l)) break;
                            l.Clear();
                            foreach (var e in a) l.Add(e);
                            break;
                        }
                        case DICT:
                        {
                            var a = (DictionaryEntry[])v[i];
                            if (a == null || !(cur is IDictionary d)) break;
                            d.Clear();
                            foreach (var e in a) d[e.Key] = e.Value;
                            break;
                        }
                        case OBJ:
                        {
                            if (v[i] == null) break;
                            var kv = (KeyValuePair<object, object[]>)v[i];
                            // (the same object it was: put its state back; a new one since (rebuilt): leave it)
                            if (ReferenceEquals(cur, kv.Key)) Put(cur, p.sub, kv.Value);
                            break;
                        }
                    }
                }
                catch (Exception) { /* (one field that can't be put back leaves the rest right) */ }
            }
        }

        public static SimState Take(BikeSim s, double t)
        {
            if (s == null) return null;
            if (_plan == null) _plan = Build(typeof(BikeSim), 0);
            return new SimState(Take(s, _plan), t);
        }

        public void Restore(BikeSim s)
        {
            if (s == null || _plan == null) return;
            Put(s, _plan, _v);
        }

        /// fields copied (diagnostics)
        public static int Fields => _plan?.Length ?? 0;
    }
}
