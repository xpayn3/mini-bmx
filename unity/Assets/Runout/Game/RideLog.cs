using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The ride log (Godot's F8, ported 2026-11-29): the last 60 s of every physics step, the ride's state and every input
    /// it got, kept in memory; F8 (pad: right stick click) writes it to Logs/ridelogs/ride_<date>.csv + a notes file (the
    /// ride's log lines: crashes, landings...). The way to find a glitch the player saw: press it right after.
    /// Development only (editor + development builds).
    public static class RideLog
    {
        const int ROWS = 120 * 60;   // 60 s at 120 Hz
        static readonly string[] COLS =
        {
            "t", "x", "y", "z", "v", "vy", "heading", "course", "pitch", "pitch_draw", "y_draw", "lean", "bike_lean", "counter",
            "steer", "slip", "bank", "g_pitch", "frame_tilt", "body_y", "body_v", "air", "air_time", "front_air", "rear_air",
            "crash_on", "frame_ms",
        };
        const int NC = 27;
        const int MAXIN = 48;
        static readonly float[] _s = new float[ROWS * NC];
        static readonly float[] _in = new float[ROWS * MAXIN];
        static readonly string[] _crash = new string[ROWS];
        static readonly Dictionary<string, int> _inCol = new Dictionary<string, int>();
        static readonly List<string> _inName = new List<string>();
        static readonly List<string> _notes = new List<string>();
        static int _head, _count;
        static double _t;

        /// one physics step (after it)
        public static void Record(BikeSim s, RideInput inp, double dt)
        {
            _t += dt;
            int r = _head;
            int o = r * NC;
            float[] a = _s;
            a[o + 0] = (float)_t; a[o + 1] = (float)s.x; a[o + 2] = (float)s.y; a[o + 3] = (float)s.z;
            a[o + 4] = (float)s.v; a[o + 5] = (float)s.vy; a[o + 6] = (float)s.heading; a[o + 7] = (float)s.course;
            a[o + 8] = (float)s.pitch; a[o + 9] = (float)s.pitch_draw; a[o + 10] = (float)s.y_draw; a[o + 11] = (float)s.lean;
            a[o + 12] = (float)s.bike_lean; a[o + 13] = (float)s.counter; a[o + 14] = (float)s.steer; a[o + 15] = (float)s.slip;
            a[o + 16] = (float)s.bank; a[o + 17] = (float)s._g_pitch; a[o + 18] = (float)s.frame_tilt; a[o + 19] = (float)s.body_y;
            a[o + 20] = (float)s.body_v; a[o + 21] = s.air ? 1 : 0; a[o + 22] = (float)s.air_time; a[o + 23] = s.front_air ? 1 : 0;
            a[o + 24] = s.rear_air ? 1 : 0; a[o + 25] = s.crash_on ? 1 : 0;
            a[o + 26] = UnityEngine.Time.unscaledDeltaTime * 1000f;   // the drawn frame this step ran in (several steps share one)
            int io = r * MAXIN;
            Array.Clear(_in, io, MAXIN);
            if (inp != null)
                foreach (var kv in inp.v)
                {
                    if (!_inCol.TryGetValue(kv.Key, out int c))
                    {
                        if (_inName.Count >= MAXIN) continue;
                        c = _inName.Count; _inCol[kv.Key] = c; _inName.Add(kv.Key);
                    }
                    _in[io + c] = (float)kv.Value;
                }
            _crash[r] = s.crash_pending;
            _head = (_head + 1) % ROWS;
            if (_count < ROWS) _count++;
        }

        /// a line from the ride (crash reasons, landings, ...), with the time it came
        public static void Note(string text)
        {
            _notes.Add(_t.ToString("0.000", CultureInfo.InvariantCulture) + "  " + text);
            if (_notes.Count > 400) _notes.RemoveRange(0, _notes.Count - 400);
        }

        /// writes the last 60 s; returns the folder
        public static string Save(string why)
        {
            string dir = Path.Combine(Application.dataPath, "..", "Logs", "ridelogs");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            string csv = Path.Combine(dir, "ride_" + stamp + ".csv");
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(_count * 300);
            sb.Append(string.Join(",", COLS));
            foreach (var n in _inName) sb.Append(",in_").Append(n);
            sb.Append(",crash_pending\n");
            int first = (_head - _count + ROWS) % ROWS;
            for (int k = 0; k < _count; k++)
            {
                int r = (first + k) % ROWS;
                int o = r * NC;
                for (int c = 0; c < NC; c++) { if (c > 0) sb.Append(','); sb.Append(_s[o + c].ToString("0.#####", ci)); }
                int io = r * MAXIN;
                for (int c = 0; c < _inName.Count; c++) sb.Append(',').Append(_in[io + c].ToString("0.###", ci));
                sb.Append(',').Append(_crash[r] ?? "").Append('\n');
            }
            File.WriteAllText(csv, sb.ToString());
            var notes = new StringBuilder();
            notes.Append("ride log ").Append(stamp).Append("  (").Append(why).Append(")\n");
            notes.Append("scene ").Append(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)
                 .Append(", ").Append(_count).Append(" physics steps (").Append((_count / 120.0).ToString("0.0", ci)).Append(" s), last row = the press\n\n");
            foreach (var n in _notes) notes.Append(n).Append('\n');
            File.WriteAllText(Path.Combine(dir, "ride_" + stamp + "_notes.txt"), notes.ToString());
            Debug.Log("RIDELOG saved " + csv);
            return csv;
        }

        public static void Clear() { _head = 0; _count = 0; _t = 0; _notes.Clear(); }
    }
}
