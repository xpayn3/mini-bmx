// The lake's wake (Godot shaders/water_wake.glsl, as a Unity Custom Render Texture: Unity keeps the two buffers and
// runs the step, no compute plumbing). A height-field wave equation on a torus of N x N cells round the rider:
// texel (i mod N, j mod N) stands for world cell (i, j) (absolute, floating-origin free), so the window follows the
// rider without copying anything: a texel that now stands for another place is cleared, and a sponge at the window's
// edge eats the waves before they wrap round.
//   texel = (height m, vertical speed m/s, foam 0..1, unused)
//   one step: v += c^2 lap(h) dt (symplectic Euler, stable for c dt / dx < 0.7), v *= damping, h += v dt, then the
//   pushes (tyres, landings, the ragdoll) press the surface down in a gaussian with a lip of the same volume round it.
Shader "Runout/WaterWake"
{
    Properties { }
    SubShader
    {
        Lighting Off Blend One Zero
        Pass
        {
            Name "Step"
            CGPROGRAM
            #include "UnityCustomRenderTexture.cginc"
            #pragma vertex CustomRenderTextureVertexShader
            #pragma fragment frag
            #pragma target 4.5

            float4 _WakeA;        // dt, c^2 / cell^2, damping /s, number of pushes
            float4 _WakeC;        // old window centre cell (x, z), new window centre cell (x, z)
            float4 _WakeB;        // cell m, N, push scale (2 steps a frame = half each), unused
            float4 _WakeSrc[32];  // x, z (absolute Unity metres), radius m, amount (m/s of push)

            static const float FOAM_K = 5.0;     // foam laid per unit of push
            static const float FOAM_FADE = 0.5;  // foam lives ~2 s

            float4 at(int2 t, int n)
            {
                t = (t % n + n) % n;
                return tex2Dlod(_SelfTexture2D, float4((float2(t) + 0.5) / n, 0, 0));
            }

            // d wrapped to -n/2 .. n/2 - 1
            int2 wrapd(int2 d, int n)
            {
                int2 x = d + n / 2;
                int2 q = (int2)floor((float2)x / n);
                return x - q * n - n / 2;
            }

            float4 frag(v2f_customrendertexture IN) : SV_Target
            {
                int N = (int)_WakeB.y;
                int2 id = (int2)floor(IN.globalTexcoord.xy * N);
                int2 co = (int2)_WakeC.xy, cn = (int2)_WakeC.zw;
                int2 wo = co + wrapd(id - co, N);   // the world cell this texel stood for
                int2 wn = cn + wrapd(id - cn, N);   // ... and stands for now
                float dt = _WakeA.x;
                float4 s0 = at(id, N);
                if (any(wo != wn)) s0 = 0;
                float h = s0.x, v = s0.y, f = s0.z;
                float4 l = at(id + int2(-1, 0), N), r = at(id + int2(1, 0), N), d = at(id + int2(0, -1), N), u = at(id + int2(0, 1), N);
                float lap = l.x + r.x + d.x + u.x - 4.0 * h;
                v += _WakeA.y * lap * dt;
                float2 e = abs((float2)(wn - cn)) / (0.5 * N);
                float sponge = smoothstep(0.72, 1.0, max(e.x, e.y));
                v *= exp(-(_WakeA.z + sponge * 9.0) * dt);
                h *= 1.0 - sponge * 6.0 * dt;
                // the foam spreads a little as it ages: a trail widens into a patch of bubbles instead of staying a line
                f = lerp(f, 0.25 * (l.z + r.z + d.z + u.z), 0.22);
                f *= exp(-(FOAM_FADE + sponge * 4.0) * dt);
                f = max(f, smoothstep(0.02, 0.07, abs(h)) * 0.5);   // the crests of a strong wake break white
                float2 wp = ((float2)wn + 0.5) * _WakeB.x;
                int n = (int)_WakeA.w;
                float dv = 0.0;   // all of this step's pushes here; capped, so a hitch that queues a dozen can't make a wall of water
                for (int i = 0; i < n; i++)
                {
                    float4 q = _WakeSrc[i];
                    float2 dd = wp - q.xy;
                    float r2 = dot(dd, dd) / (q.z * q.z);
                    float g = exp(-r2);
                    // pushed down in the middle, a lip of the same volume round it: the crests run out as rings, not a blob
                    dv -= (g - 0.25 * exp(-r2 * 0.25)) * q.w * 1.6 * _WakeB.z;
                    f = max(f, g * saturate(abs(q.w) * FOAM_K));
                }
                v += clamp(dv, -0.3, 0.3);
                h = clamp(h + v * dt, -0.2, 0.2);
                return float4(h, v, f, 0);
            }
            ENDCG
        }
    }
}
