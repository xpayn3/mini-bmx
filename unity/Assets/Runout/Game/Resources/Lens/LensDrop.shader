// Water + dust on the camera lens, run by Game/Fx/LensPass.cs (HDRP custom pass after post-processing). Port of Godot
// shaders/lens_drop.gdshader, lens_dry.gdshader, lens_fx.gdshaderinc and the lens part of grade.gdshader. Passes:
//   0 Drop: one drop / rivulet stretch (procedural instancing from _LensInst, LensDrops' layout) into the lens map.
//      Out, premultiplied: rg = the water surface's slope on screen (0.5 flat), b = its height, a = cover.
//   1 Dry: multiplies the rivulet map by _LensKeep (all channels: premultiplied, so what's left keeps its shape)
//   2 Copy: the finished frame into a plain mip-mapped texture (the drops show their view out of focus)
//   3 Composite: the frame refracted through the map, rim + glints, then the dust toward the corners. Godot's numbers were
//     tuned on sRGB values: the maths runs on sRGB here too.
// Screen / map space: uv x 0..1 left -> right, y 0..1 TOP -> bottom (pixel rows on D3D), sim units y down.
Shader "Hidden/Runout/LensDrop"
{
    HLSLINCLUDE
    #pragma target 4.5
    #pragma only_renderers d3d11 playstation xboxone xboxseries vulkan metal switch
    #include "Packages/com.unity.render-pipelines.high-definition/Runtime/RenderPipeline/RenderPass/CustomPass/CustomPassCommon.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

    StructuredBuffer<float4> _LensInst;
    float _LensAspect;
    float _LensKeep;
    TEXTURE2D_X(_LensSrc);
    TEXTURE2D(_LensScene);
    TEXTURE2D(_LensMap);
    TEXTURE2D(_LensDirt);
    SAMPLER(sampler_LensScene);
    SAMPLER(sampler_LensMap);
    SAMPLER(sampler_LensDirt);
    float4 _LensParams;    // aspect, water on, dust 0..1, the scene's last mip
    float4 _LensDustCol;   // sRGB
    float4 _LensSize;      // w, h, 1/w, 1/h

    // ---------------------------------------------------------------- 0 Drop
    struct DropV { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 cd : TEXCOORD1; };

    DropV VertDrop(uint vid : SV_VertexID, uint iid : SV_InstanceID)
    {
        static const float2 Q[6] = { float2(-0.5, -0.5), float2(0.5, -0.5), float2(0.5, 0.5), float2(-0.5, -0.5), float2(0.5, 0.5), float2(-0.5, 0.5) };
        float4 a = _LensInst[iid * 3], b = _LensInst[iid * 3 + 1], c = _LensInst[iid * 3 + 2];
        float2 l = Q[vid];
        float2 p = b.xy + a.xy * l.x + a.zw * l.y;     // centre + along x u + across x v (sim units, y down)
        float2 uv = float2(p.x / _LensAspect, p.y);
        DropV o;
        #if UNITY_UV_STARTS_AT_TOP
        o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.5, 1.0);
        #else
        o.pos = float4(uv.x * 2.0 - 1.0, uv.y * 2.0 - 1.0, 0.5, 1.0);
        #endif
        o.uv = l + 0.5;
        o.cd = c;
        return o;
    }

    float4 FragDrop(DropV v) : SV_Target
    {
        float4 cd = v.cd;   // x = 0 round .. 1 drawn-out, 2 = rivulet; y = height; zw = heading (cos, sin)
        float2 q = v.uv * 2.0 - 1.0;   // x along the heading (+ = front), y across
        bool riv = cd.x > 1.5;
        float a = q.x;
        float hw;
        if (riv) hw = 1.0 - 0.15 * a * a;   // a channel; neighbouring segments overlap into one line
        else
        {
            hw = sqrt(max(1.0 - a * a, 0.0));
            if (a < 0.0) hw *= lerp(1.0, 1.0 + a * 0.85, cd.x);   // round head in front, a tail behind it
        }
        if (hw <= 0.001) discard;
        float u = q.y / hw;
        float cover = smoothstep(1.0, 0.72, abs(u));
        if (cover <= 0.0) discard;
        float2 n = riv ? float2(0.0, u) : float2(a * (1.0 - 0.6 * cd.x), u);
        n /= max(1.0, length(n));
        float h = sqrt(max(1.0 - u * u, 0.0)) * (riv ? 1.0 : hw);
        float2 ns = n.x * cd.zw + n.y * float2(-cd.w, cd.z);
        return float4(ns * 0.5 + 0.5, cd.y * h, cover * (riv ? 0.85 : 1.0));
    }

    // ---------------------------------------------------------------- 1 Dry, 2 Copy
    float4 FragDry(Varyings v) : SV_Target { return _LensKeep; }

    float4 FragCopy(Varyings v) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
        return LOAD_TEXTURE2D_X(_LensSrc, uint2(v.positionCS.xy));
    }

    // ---------------------------------------------------------------- 3 Composite
    float lh21(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
    float lvn(float2 p)
    {
        float2 i = floor(p), f = frac(p);
        f = f * f * (3.0 - 2.0 * f);
        return lerp(lerp(lh21(i), lh21(i + float2(1, 0)), f.x), lerp(lh21(i + float2(0, 1)), lh21(i + float2(1, 1)), f.x), f.y);
    }

    float3 Scene(float2 uv, float lod) { return SAMPLE_TEXTURE2D_LOD(_LensScene, sampler_LensScene, uv, min(lod, _LensParams.w)).rgb; }
    float3 ToS(float3 c) { return LinearToSRGB(max(c, 0.0)); }

    // ofs = where to read the scene from instead (aspect units), wet = water cover, spec / rim = glint / dark edge
    void WaterRead(float2 uv, float aspect, out float2 ofs, out float wet, out float spec, out float rim)
    {
        ofs = 0.0; wet = 0.0; spec = 0.0; rim = 0.0;
        float2 c = (uv - 0.5) * float2(aspect, 1.0);
        float rr = dot(c, c);
        float4 lm = SAMPLE_TEXTURE2D_LOD(_LensMap, sampler_LensMap, 0.5 + (uv - 0.5) * (1.0 + 0.1 * rr), 0);   // curved glass
        if (lm.a < 0.004) return;
        float3 e = lm.rgb / lm.a;
        float2 n = e.xy * 2.0 - 1.0;
        float h = e.z;
        ofs = -n * h * 0.2;      // the flipped view of what is round it
        wet = lm.a;
        float2 gn = c * 0.55;    // the front element's own curve tilts every glint
        float3 nn = normalize(float3(n + gn, sqrt(max(1.0 - dot(n, n), 0.0)) + 0.2));
        spec = (pow(max(dot(nn, normalize(float3(-0.35, -0.75, 0.55))), 0.0), 40.0) * 0.9
            + pow(max(dot(nn, normalize(float3(0.0, -0.6, 0.8))), 0.0), 6.0) * 0.1
            + smoothstep(0.35, 0.9, abs(n.x + n.y * 0.3)) * 0.12
            + pow(max(1.0 - length(n - float2(0.18, 0.4)) * 1.6, 0.0), 3.0) * h * 0.22
            + smoothstep(0.72, 0.9, length(n)) * smoothstep(1.0, 0.9, length(n)) * 0.1) * lm.a;
        rim = smoothstep(0.5, 1.0, length(n)) * lm.a;
    }

    void Dirt(float2 uv, float aspect, out float cov, out float blurK, out float3 tint)
    {
        float d = _LensParams.z;
        float3 t = SAMPLE_TEXTURE2D(_LensDirt, sampler_LensDirt, float2(uv.x, 1.0 - uv.y)).rgb;   // (an imported texture: v up)
        float du = t.b * smoothstep(0.0, 0.3, d);
        float sp = smoothstep(0.75 - 0.6 * d, 1.0 - 0.45 * d, t.g) * t.g * smoothstep(0.05, 0.5, d);
        float sm = smoothstep(0.7 - 0.55 * d, 1.0 - 0.4 * d, t.r) * t.r * smoothstep(0.15, 0.65, d);
        float v = lvn(float2(uv.x * aspect, uv.y) * 2.2 + 7.3) * 0.7 + lvn(float2(uv.x * aspect, uv.y) * 6.0) * 0.3;
        float3 var = lerp(float3(1.06, 0.98, 0.9), float3(0.92, 0.97, 1.05), v);
        float3 dc = _LensDustCol.rgb;
        float3 cSm = dc * float3(0.85, 0.82, 0.78) * var;
        float3 cDu = lerp(dc, float3(0.93, 0.91, 0.86), 0.5) * var;
        float3 cSp = lerp(dc, float3(0.88, 0.86, 0.8), 0.3) * var;
        du *= 0.5; sp *= 0.85;
        float sum = sm + du + sp;
        tint = sum > 1e-4 ? (cSm * sm + cDu * du + cSp * sp) / sum : dc;
        float2 e = abs(uv - 0.5) * 2.0;
        float r = pow(pow(e.x, 4.0) + pow(e.y, 4.0), 0.25);   // an old CRT's rounded screen
        float edge = smoothstep(0.85 - 0.05 * d, 1.02, r);
        float rc = length(uv - 0.5) * 1.414;
        float corner = edge * edge * (0.3 + 0.7 * smoothstep(0.7, 1.0, rc)) * 0.6;
        cov = saturate(sum) * corner;
        blurK = saturate(sm * 1.2 + sp * 0.7 + du * 0.2) * corner;
    }

    float4 FragComp(Varyings v) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
        float2 uv0 = v.positionCS.xy * _LensSize.zw;
        float aspect = _LensParams.x;
        float2 uv = uv0;
        float lwet = 0.0, lspec = 0.0, lrim = 0.0;
        float2 lofs = 0.0;
        if (_LensParams.y > 0.5)
        {
            WaterRead(uv0, aspect, lofs, lwet, lspec, lrim);
            uv += lofs / float2(aspect, 1.0);
        }
        float lod = lwet * 1.5;
        float3 c = Scene(uv, lod);
        if (lwet > 0.3)
        {   // water disperses: red bends a little less than blue (only where a drop really sits)
            float2 dsp = lofs * 0.09 * smoothstep(0.3, 0.8, lwet) / float2(aspect, 1.0);
            c.r = Scene(uv - dsp, lod).r;
            c.b = Scene(uv + dsp, lod).b;
        }
        c = ToS(c);
        if (lwet > 0.002)
        {
            c *= 1.0 - lrim * 0.4;
            c += lspec * float3(0.9, 0.95, 1.0) * 0.75;
        }
        if (_LensParams.z > 0.003)
        {   // dust: soft (it scatters), lit by the scene behind (bright areas glow through it), washed clean where water is
            float dk, dblur; float3 dtint;
            Dirt(uv0, aspect, dk, dblur, dtint);
            float clean = 1.0 - lwet * 0.9;
            dk *= clean; dblur *= clean;
            if (dk > 0.002)
            {
                float3 soft = ToS(Scene(uv0, 3.5));
                float lum = dot(soft, float3(0.299, 0.587, 0.114));
                c = lerp(c, soft, dblur * 0.6);
                c = lerp(c, dtint * (0.5 + 0.9 * lum), dk * 0.38);
                c += dtint * lum * lum * dk * 0.3;
            }
        }
        return float4(SRGBToLinear(max(c, 0.0)), 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }
        Pass
        {
            Name "Drop"
            ZWrite Off ZTest Always Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex VertDrop
            #pragma fragment FragDrop
            ENDHLSL
        }
        Pass
        {
            Name "Dry"
            ZWrite Off ZTest Always Cull Off
            Blend Zero SrcColor, Zero SrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDry
            ENDHLSL
        }
        Pass
        {
            Name "Copy"
            ZWrite Off ZTest Always Cull Off Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCopy
            ENDHLSL
        }
        Pass
        {
            Name "Composite"
            ZWrite Off ZTest Always Cull Off Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragComp
            ENDHLSL
        }
    }
    Fallback Off
}
