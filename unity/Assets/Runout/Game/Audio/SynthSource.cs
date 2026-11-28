using System;
using UnityEngine;

namespace Runout.Game
{
    /// A procedural sound played the Unity way: its synth writes straight into Unity's mixer on the audio (DSP) thread
    /// (OnAudioFilterRead on an AudioSource), at the output's own sample rate: no read-ahead buffer, no resampling.
    /// `render(n)` returns n stereo frames (interleaved L R); they go out on every channel layout (stereo, 5.1 ...).
    [RequireComponent(typeof(AudioSource))]
    public sealed class SynthSource : MonoBehaviour
    {
        public Func<int, float[]> render;
        /// linear gain (set from the main thread)
        public volatile float gain = 1f;

        public static SynthSource Make(Transform parent, string name, Func<int, float[]> render)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var a = go.AddComponent<AudioSource>();
            // a silent looping clip only keeps the source (and so this filter) running
            a.clip = AudioClip.Create(name + " carrier", 256, 1, AudioSettings.outputSampleRate, false);
            a.loop = true; a.spatialBlend = 0f; a.playOnAwake = false;
            var s = go.AddComponent<SynthSource>();
            s.render = render;
            a.Play();
            return s;
        }

        void OnAudioFilterRead(float[] data, int channels)
        {
            var r = render;
            if (r == null) return;
            int n = data.Length / channels;
            float[] b = r(n);
            float g = gain;
            for (int i = 0; i < n; i++)
            {
                float l = b[2 * i] * g, rr = b[2 * i + 1] * g;
                int o = i * channels;
                if (channels == 1) { data[o] = 0.5f * (l + rr); continue; }
                data[o] = l; data[o + 1] = rr;
                for (int c = 2; c < channels; c++) data[o + c] = 0f;
            }
        }
    }
}
