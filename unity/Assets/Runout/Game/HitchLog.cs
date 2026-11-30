#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Globalization;
using Runout.World;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Runout.Game
{
    /// Frame drops, explained (Godot's HITCH lines, the Unity way; editor + development builds only). Every frame over
    /// 50 ms, or 2.5x the last 2 s's median, writes one line to the console (no stack trace) and to the F8 ride log's
    /// notes: how long, CPU main / render thread and GPU of the frames before (Unity's FrameTimingManager), the C#
    /// collector's runs inside it, what the world streamer did that frame, the lake on / off, where the bike was and how
    /// fast. Every 30 s a FPS line (average, 1 % low, hitches). Cost: a few array writes a frame.
    /// The ride log's frame_ms column is the frame time per physics step.
    [DefaultExecutionOrder(10000)]
    public sealed class HitchLog : MonoBehaviour
    {
        const float MIN_MS = 50f, K_MEDIAN = 2.5f, WARMUP = 4f, SUMMARY = 30f;
        const int HIST = 120;

        readonly float[] _ms = new float[HIST];
        readonly float[] _sorted = new float[HIST];
        readonly FrameTiming[] _ft = new FrameTiming[1];
        int _n, _g0, _g1, _g2, _hitches;
        float _t, _sumT, _sumMs, _worst;
        int _frames;
        readonly float[] _period = new float[4096];
        int _pn;
        WorldStreamer _world;
        WaterView _water;
        RideBootstrap _ride;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            OnLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        static void OnLoaded(Scene s, LoadSceneMode m)
        {
            if (FindFirstObjectByType<HitchLog>() != null) return;
            var go = new GameObject("Hitch Log") { hideFlags = HideFlags.DontSave };
            go.AddComponent<HitchLog>();
        }

        void Start()
        {
            _g0 = GC.CollectionCount(0); _g1 = GC.CollectionCount(1); _g2 = GC.CollectionCount(2);
        }

        void Update()
        {
            FrameTimingManager.CaptureFrameTimings();
            float ms = Time.unscaledDeltaTime * 1000f;
            _t += Time.unscaledDeltaTime;
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            int d0 = g0 - _g0, d1 = g1 - _g1, d2 = g2 - _g2;
            _g0 = g0; _g1 = g1; _g2 = g2;

            float med = Median();
            bool warm = _t > WARMUP && _n >= 30;
            if (warm && ms > MIN_MS && ms > K_MEDIAN * med) Hitch(ms, med, d0, d1, d2);

            _ms[_n % HIST] = ms; _n++;
            if (_t > WARMUP)
            {
                _sumT += Time.unscaledDeltaTime; _sumMs += ms; _frames++;
                if (ms > _worst) _worst = ms;
                if (_pn < _period.Length) _period[_pn++] = ms;
                if (_sumT >= SUMMARY) Summary();
            }
        }

        float Median()
        {
            int c = Mathf.Min(_n, HIST);
            if (c == 0) return 16f;
            Array.Copy(_ms, _sorted, c);
            Array.Sort(_sorted, 0, c);
            return _sorted[c / 2];
        }

        void Hitch(float ms, float med, int d0, int d1, int d2)
        {
            _hitches++;
            if (_world == null) _world = FindFirstObjectByType<WorldStreamer>();
            if (_water == null) _water = FindFirstObjectByType<WaterView>();
            if (_ride == null) _ride = FindFirstObjectByType<RideBootstrap>();
            var ci = CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder(220);
            sb.Append("HITCH ").Append(ms.ToString("0", ci)).Append(" ms (median ").Append(med.ToString("0.0", ci)).Append(')');
            if (FrameTimingManager.GetLatestTimings(1, _ft) > 0)
                sb.Append(" | prev frame cpu ").Append(_ft[0].cpuMainThreadFrameTime.ToString("0.0", ci))
                  .Append(" render ").Append(_ft[0].cpuRenderThreadFrameTime.ToString("0.0", ci))
                  .Append(" gpu ").Append(_ft[0].gpuFrameTime.ToString("0.0", ci));
            if (d0 + d1 + d2 > 0) sb.Append(" | GC gen0 +").Append(d0).Append(" gen1 +").Append(d1).Append(" gen2 +").Append(d2);
            if (_world != null)
            {
                var st = _world.LastStage;
                if (st.frame >= Time.frameCount - 1) sb.Append(" | stream ").Append(st.kind).Append(' ').Append(st.ms.ToString("0.0", ci)).Append(" ms");
                sb.Append(" | tiles near ").Append(_world.NearTiles).Append(" far ").Append(_world.FarTiles);
                sb.Append(" | building ").Append(_world.FillsBusy).Append(" queued ").Append(_world.FillsWaiting);
            }
            if (_water != null) sb.Append(" | water ").Append(_water.Wet ? "on" : "off");
            var s = _ride != null ? _ride.Sim : null;
            if (s != null) sb.Append(" | at ").Append(s.x.ToString("0", ci)).Append(',').Append(s.z.ToString("0", ci))
                             .Append(' ').Append((s.v * 3.6).ToString("0", ci)).Append(" km/h").Append(s.air ? " air" : "").Append(s.crash_on ? " crashed" : "");
            string line = sb.ToString();
            RideLog.Note(line);
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", line);
        }

        void Summary()
        {
            Array.Sort(_period, 0, _pn);
            float low = _pn > 0 ? _period[Mathf.Min(_pn - 1, (int)(_pn * 0.99f))] : 0f;
            var ci = CultureInfo.InvariantCulture;
            string line = $"FPS {(_frames / _sumT).ToString("0", ci)} avg ({(_sumMs / Mathf.Max(1, _frames)).ToString("0.0", ci)} ms), 1% low {low.ToString("0.0", ci)} ms, worst {_worst.ToString("0", ci)} ms, {_hitches} hitches in {_sumT.ToString("0", ci)} s";
            RideLog.Note(line);
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", line);
            _sumT = 0; _sumMs = 0; _frames = 0; _worst = 0; _pn = 0; _hitches = 0;
        }
    }
}
#endif
