// Hex-tiled texture sampling for the land layers (RunoutLayerHex.shadersubgraph, a copy of Shader Graph's terrain
// "Layer Standard" with its three samples swapped for these; built by Tools/build_terrain_graph.py).
// A layer that tiles every 2 m lines its repeats up into a grid seen from afar. Here each spot reads the texture three
// times, at the corners of a triangle grid laid over the layer (~a third of a tile across), each corner with its own
// random offset into the texture, blended by how close the spot is to each corner (Heitz & Neyret 2018 "High-Performance
// By-Example Noise using a Histogram-Preserving Blending Operator"; Mikkelsen 2022 "Practical Real-Time Hex-Tiling").
// Offsets only, no rotation: the normal maps stay valid as they are. The three reads share one set of derivatives (the
// layer's own UV), so mip choice and anisotropy are unchanged. Sharpened weights keep the texture's contrast.
#ifndef RUNOUT_HEXTILE_INCLUDED
#define RUNOUT_HEXTILE_INCLUDED

#ifndef RUNOUT_HEXON_DECL
#define RUNOUT_HEXON_DECL
float _RunoutHexOn;   // global (RoadSurface): 1 = hex tiling, 0 = plain (one read); declared by both terrain includes
#endif

float2 rh_hash(float2 p)
{
    float2 r = float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)));
    return frac(sin(r) * 43758.5453);
}

// the triangle grid: the three corners round uv and their weights
void rh_grid(float2 uv, out float3 w, out float2 v1, out float2 v2, out float2 v3)
{
    uv *= 3.4641016;   // 2 sqrt(3)
    float2 skew = float2(uv.x - 0.57735027 * uv.y, 1.15470054 * uv.y);
    float2 b = floor(skew);
    float3 t = float3(frac(skew), 0.0);
    t.z = 1.0 - t.x - t.y;
    if (t.z > 0.0) { w = float3(t.z, t.y, t.x); v1 = b; v2 = b + float2(0, 1); v3 = b + float2(1, 0); }
    else { w = float3(-t.z, 1.0 - t.y, 1.0 - t.x); v1 = b + 1.0; v2 = b + float2(1, 0); v3 = b + float2(0, 1); }
}

float4 rh_sample(UnityTexture2D tex, UnitySamplerState ss, float2 uv)
{
    float2 dx = ddx(uv), dy = ddy(uv);
    if (_RunoutHexOn < 0.5) return SAMPLE_TEXTURE2D_GRAD(tex.tex, ss.samplerstate, uv, dx, dy);
    float3 w; float2 v1, v2, v3;
    rh_grid(uv, w, v1, v2, v3);
    float4 a = SAMPLE_TEXTURE2D_GRAD(tex.tex, ss.samplerstate, uv + rh_hash(v1), dx, dy);
    float4 b = SAMPLE_TEXTURE2D_GRAD(tex.tex, ss.samplerstate, uv + rh_hash(v2), dx, dy);
    float4 c = SAMPLE_TEXTURE2D_GRAD(tex.tex, ss.samplerstate, uv + rh_hash(v3), dx, dy);
    w = w * w * w * w;
    w /= max(w.x + w.y + w.z, 1e-5);
    return a * w.x + b * w.y + c * w.z;
}

void RunoutHex_float(UnityTexture2D Tex, float2 UV, UnitySamplerState Sampler, out float4 RGBA, out float A)
{
    RGBA = rh_sample(Tex, Sampler, UV);
    A = RGBA.a;
}

// a normal map: the blended texel unpacked like Sample Texture 2D (type Normal) does
void RunoutHexNormal_float(UnityTexture2D Tex, float2 UV, UnitySamplerState Sampler, out float4 RGBA, out float A)
{
    float4 p = rh_sample(Tex, Sampler, UV);
    RGBA = float4(UnpackNormal(p), 1.0);
    A = 1.0;
}

#endif
