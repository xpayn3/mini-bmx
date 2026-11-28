using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Runout.Config;
using UnityEngine;

namespace Runout.Game
{
    /// Where the ride-feel sliders live in Unity. The ride file (Config/Rides/<bike>.ride.txt, exported from Godot by
    /// godot/tools/port_trace.tscn ride_out=) carries the bike's multipliers (mult.*) and the sliders as they were in
    /// Godot (base.*); the player's own sliders are saved in <persistentDataPath>/tune.txt (key=value lines) and win
    /// over the ride file's once they exist. Godot's own save (%APPDATA%\Mini BMX\tune.cfg) can be imported.
    public static class TuneStore
    {
        public static string SavePath => Path.Combine(Application.persistentDataPath, "tune.txt");
        public static string GodotPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mini BMX", "tune.cfg");

        /// sets the bike's multipliers and the sliders. false = the ride file is too old (no base.* / mult.*)
        public static bool Load(Tune t, BikeExtras ride)
        {
            if (!ride.has_prefix("base.")) return false;
            var mult = new Dictionary<string, double>();
            foreach (var k in ride.keys("mult.")) mult[k.Substring(5)] = ride.f(k);
            t.ride = mult;
            var b = new Dictionary<string, double>();
            foreach (var k in ride.keys("base.")) b[k.Substring(5)] = ride.f(k);
            var saved = Read(SavePath, null);
            if (saved != null) foreach (var kv in saved) b[kv.Key] = kv.Value;
            t.apply_values(b);   // (rebuilds)
            return true;
        }

        public static void Save(Tune t)
        {
            var sb = new StringBuilder("# Runout ride-feel sliders (the Unity tuning panel, P). key=value, before the bike's multipliers\n");
            var keys = new List<string>(t.@base.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var k in keys) sb.Append(k).Append('=').Append(t.@base[k].ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(SavePath));
            File.WriteAllText(SavePath, sb.ToString());
        }

        /// Godot's tune.cfg [tune] section (null when there is none)
        public static Dictionary<string, double> ReadGodot() => Read(GodotPath, "tune");

        /// key=value lines; section = only the lines under [section] (null = the whole file)
        static Dictionary<string, double> Read(string path, string section)
        {
            if (!File.Exists(path)) return null;
            var o = new Dictionary<string, double>();
            bool inside = section == null;
            foreach (var raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[') { inside = section == null || line == "[" + section + "]"; continue; }
                if (!inside) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (double.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    o[line.Substring(0, eq).Trim()] = v;
            }
            return o;
        }
    }
}
