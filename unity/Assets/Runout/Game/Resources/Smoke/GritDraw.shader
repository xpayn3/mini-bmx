// Draws the grit grains and clods (Grit.compute's buffer) in the dust's custom pass, depth tested against the scene: a tiny
// camera-facing chip with a noisy outline and a bumped, faceted surface (port of godot/shaders/smoke/grit_draw.gdshader), lit
// by the sun as it reaches the grain through the dust (the sim's light volume) + sky; tumbling grains glint. Grains smaller
// than a pixel are drawn a pixel big and dithered by their real coverage (TAA averages them), so they never shimmer away.
Shader "Hidden/Runout/GritDraw"
{
    HLSLINCLUDE
    #pragma target 4.5
    #pragma only_renderers d3d11 playstation xboxone xboxseries vulkan metal switch
    #include "Packages/com.unity.render-pipelines.high-definition/Runtime/RenderPipeline/RenderPass/CustomPass/CustomPassCommon.hlsl"

    struct Grain
    {
        float3 pos; float size;
        float3 vel; float landed;
        float3 col; float age;
        float rnd; float life; float kind; float spin;
    };
    StructuredBuffer<Grain> _Grains;
    Texture3D<float4> _GLight;
    Texture2D<float> _GHmap;
    float4 _GOrigin;    // grid corner x, z (Unity), heightmap cells, has sim
    float4 _GSizeM;
    float4 _GSun;       // rgb sun, w grain size scale
    float4 _GAmb;       // rgb sky
    float4 _GSunDir;    // xyz toward the sun
    float4 _GPix;       // x: tan(half fov y) * 2 / screen height (m of view per pixel per m of distance)
    SamplerState linearClampSampler;

    struct V2F
    {
        float4 pos : SV_Position;
        float2 uv : TEXCOORD0;
        nointerpolation float4 col : TEXCOORD1;    // rgb lit colour, a coverage
        nointerpolation float4 misc : TEXCOORD2;   // rnd, kind, -, -
    };

    float h11(float x) { return frac(sin(x * 127.1) * 43758.5453); }
    float h21(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
    float vnoise(float2 p)
    {
        float2 i = floor(p), f = frac(p);
        f = f * f * (3.0 - 2.0 * f);
        return lerp(lerp(h21(i), h21(i + float2(1, 0)), f.x), lerp(h21(i + float2(0, 1)), h21(i + float2(1, 1)), f.x), f.y);
    }
    float hf(float2 q, float seed, float dome)
    {
        float2 p = q * 6.0 + float2(seed * 13.0, seed * 7.0);
        float n = vnoise(p) * 0.55 + vnoise(p * 2.3 + 5.1) * 0.3 + vnoise(p * 5.1 + 9.7) * 0.15;
        n = lerp(n, floor(n * 4.0) / 4.0, 0.45);
        return dome * 0.9 + n * 0.7;
    }

    V2F GritVert(uint vid : SV_VertexID)
    {
        V2F o = (V2F)0;
        Grain g = _Grains[vid / 6];
        uint c = vid % 6;
        float2 corner = float2(c == 1 || c == 2 || c == 4 ? 1.0 : 0.0, c == 2 || c == 4 || c == 5 ? 1.0 : 0.0);
        float life = saturate(g.age / max(g.life, 1e-3));
        float sc;
        if (g.kind < 0.5) sc = lerp(0.002, 0.02, g.size * g.size * 0.6 + g.size * 0.4) * _GSun.w * (1.0 - smoothstep(0.75, 1.0, life));
        else sc = g.size * (1.0 - smoothstep(0.8, 1.0, life));
        if (g.age >= g.life || sc <= 0.0) { o.pos = float4(0, 0, -1, 1); return o; }
        float3 rel = GetCameraRelativePositionWS(g.pos);
        float dist = length(rel);
        float px = dist * _GPix.x * 1.3;
        float cover = saturate((sc * sc) / (px * px));
        float s = max(sc, px);
        float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
        float3 wp = rel + (right * (corner.x - 0.5) + up * (corner.y - 0.5)) * s;
        o.pos = TransformWorldToHClip(wp);
        o.uv = float2(corner.x, 1.0 - corner.y);
        // the light at the grain: sun through the dust + sky (the sim's light volume)
        float2 gg = (g.pos.xz - _GOrigin.xy) / _GSizeM.xz;
        float gr = _GHmap.SampleLevel(linearClampSampler, (saturate(gg) * _GOrigin.z + 0.5) / (_GOrigin.z + 1.0), 0);
        float3 g3 = float3(gg.x, (g.pos.y - gr) / _GSizeM.y, gg.y);
        float3 L = 1.0;
        if (_GOrigin.w > 0.5 && all(g3 > 0.0) && all(g3 < 1.0)) L = _GLight.SampleLevel(linearClampSampler, g3, 0).gbr;
        float flying = g.kind < 0.5 ? 1.0 - g.landed : (g.landed < 2.5 ? 1.0 : 0.0);
        float glint = pow(max(0.0, sin(_Time.y * (9.0 + g.rnd * 14.0) + g.rnd * 61.0)), 24.0) * flying;
        float3 light = (_GSun.rgb * L.x * (0.16 + 0.35 * glint) + _GAmb.rgb * (0.30 + 0.5 * L.y)) * 0.62;
        o.col = float4(g.col * light * GetCurrentExposureMultiplier(), cover);
        o.misc = float4(g.rnd, g.kind, 0, 0);
        return o;
    }

    float4 GritFrag(V2F i) : SV_Target
    {
        // grains under a pixel: dithered by their coverage
        float2 sp = i.pos.xy;
        float dith = frac(52.9829189 * frac(dot(sp + _TaaFrameInfo.z * 5.588238, float2(0.06711056, 0.00583715))));
        if (dith > i.col.a) discard;
        float r0 = i.misc.x * 97.0;
        float ang = h11(r0) * 6.2832;
        float aspect = lerp(1.0, i.misc.y > 0.5 ? 1.5 : 2.1, h11(r0 + 1.3));
        float2 q = i.uv - 0.5;
        q = float2(cos(ang) * q.x + sin(ang) * q.y, -sin(ang) * q.x + cos(ang) * q.y);
        q.x /= aspect;
        float2 w = float2(vnoise(q * 9.0 + r0), vnoise(q * 9.0 + r0 + 17.0)) - 0.5;
        q += w * 0.22;
        float a = atan2(q.y, q.x);
        float edge = 0.30 + 0.20 * (0.45 * sin(a * 3.0 + h11(r0 + 2.1) * 6.28) + 0.35 * sin(a * 5.0 + h11(r0 + 3.7) * 6.28) + 0.20 * sin(a * 8.0 + h11(r0 + 5.9) * 6.28));
        float rr = length(q);
        if (i.col.a >= 0.999 && rr > edge) discard;   // (sub-pixel grains: the whole pixel)
        float dome = sqrt(max(0.0, 1.0 - (rr / edge) * (rr / edge)));
        float e = 0.02;
        float h0 = hf(q, i.misc.x, dome);
        float hx = hf(q + float2(e, 0.0), i.misc.x, dome);
        float hy = hf(q + float2(0.0, e), i.misc.x, dome);
        float2 gr = float2(hx - h0, hy - h0) / e * 0.09;
        float2 gs = float2(cos(ang) * gr.x / aspect - sin(ang) * gr.y, sin(ang) * gr.x / aspect + cos(ang) * gr.y);
        float3 nv = normalize(float3(-gs.x, gs.y, 1.0));
        float3 nw = normalize(UNITY_MATRIX_V[0].xyz * nv.x + UNITY_MATRIX_V[1].xyz * nv.y + UNITY_MATRIX_V[2].xyz * nv.z);
        float diff = saturate(dot(nw, _GSunDir.xyz) * 0.5 + 0.5);
        float pit = smoothstep(0.35, 0.0, h0 - dome * 0.9) * 0.35;
        float edge_dark = 1.0 - 0.35 * smoothstep(0.6, 1.0, rr / edge);
        float tone = (0.5 + 0.9 * diff) * (1.0 - pit) * edge_dark * (0.85 + 0.3 * h11(r0 + 7.7));
        if (i.col.a < 0.999) tone = 0.95;
        return float4(i.col.rgb * tone * 1.15, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }
        Pass
        {
            Name "Grit"
            ZWrite On ZTest LEqual Cull Off Blend Off
            HLSLPROGRAM
            #pragma vertex GritVert
            #pragma fragment GritFrag
            ENDHLSL
        }
    }
    Fallback Off
}
