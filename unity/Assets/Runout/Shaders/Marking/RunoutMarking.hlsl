// The trail marking's wind (RunoutMarking.shadergraph: HDRP Lit + these two Custom Functions, built by
// Tools/build_marking_graph.py). Mesh data: World/Ground/MarkBake.cs. Ports of Godot's tape.gdshader (race tape bowing
// downwind, fluttering and twisting with the gusts) and feather_flag.gdshader (the flag turning on its pole to stream
// downwind, the fibreglass pole bowing, the cloth rippling from the pole to its free edge and bellying in the gusts).
// uv3.z = kind: 0 tape / stake, 1 flag cloth, 2 flag pole, 3 fence wood (still; Godot wood_fence.gdshader's look).
#ifndef RUNOUT_MARKING_INCLUDED
#define RUNOUT_MARKING_INCLUDED

float4 _RunoutWind;          // x, z = wind direction (Unity, unit), y = wind clock (s, scaled by the gusts' pace), w = speed (m/s)
TEXTURE2D(_RunoutFlagTex);   // the flag prints: DESIGNS columns, each upright (pole left, top up)
SAMPLER(sampler_RunoutFlagTex);
TEXTURE2D(_RunoutWoodTex);   // fence wood (Godot wood_plank = ambientCG Wood049), colour
TEXTURE2D(_RunoutWoodRough); // its roughness
TEXTURE2D(_RunoutGrimeTex);  // where the pickets' paint has flaked
SAMPLER(sampler_RunoutWoodTex);

static const float FLAG_S = 1.47, CLOTH_W = 0.8, POLE_H = 3.8, CLOTH_H = 2.8, DESIGNS = 2.0;

float rm_gust(float2 xz, float T)
{
    // gust fronts rolling across: two slow waves against the wind's own clock (Godot atmos wind_gust, simplified)
    float a = sin(dot(xz, float2(0.043, 0.031)) - T * 0.9) * 0.5 + 0.5;
    float b = sin(dot(xz, float2(-0.021, 0.057)) - T * 0.53 + 1.7) * 0.5 + 0.5;
    return saturate(a * b * 1.4);
}

float rm_disp(float t, float s, float T, float g, float ws, float ph)
{
    float x = s * CLOTH_W, y = t * CLOTH_H;
    float w = pow(s, 1.2) * (1.0 - smoothstep(0.88, 1.0, t)) * lerp(0.75, 1.0, smoothstep(0.0, 0.2, t));
    float a = 0.045 + 0.06 * ws + 0.1 * g;
    float wave = sin(7.0 * x - 6.3 * T + 1.6 * y + ph) + 0.45 * sin(12.5 * x + 3.1 * y - 10.7 * T + ph * 1.7)
        + 0.25 * sin(19.0 * x - 2.0 * y - 15.3 * T + ph * 2.3) * s;
    float belly = (0.05 + 0.12 * g) * sin(3.14159 * saturate(t * 1.25));
    return w * (a * wave + belly);
}

void RunoutMarkingVertex_float(float3 Pos, float3 Nrm, float4 UV0, float4 UV1, float4 UV2, float4 UV3, out float3 OutPos, out float3 OutNrm)
{
    OutPos = Pos; OutNrm = Nrm;
    float2 wd = _RunoutWind.xz;
    float T = _RunoutWind.y, ws = _RunoutWind.w;
    float kind = UV3.z;
    if (kind > 2.5) return;   // fence wood: stands still
    if (kind < 0.5)
    {
        // tape (stakes have uv0.x = 0: they stay put). side = the span's horizontal side vector
        float3 side = Nrm;
        float4 fl = UV0, vr = UV1;
        // Real race tape in wind: a tensioned foil ribbon. It bows downwind by the wind's pressure (~ speed^2), the span
        // swings sideways ~0.5-1.5 Hz, small waves run along it at 2-3 Hz and the ribbon flaps / twists about its own axis
        // fast (7-10 Hz: aerodynamic flutter). The frequencies are fixed (only the sizes follow the wind), so a change of
        // wind never makes the motion speed up or jump. fl.x = sin(pi t) (0 at the stakes), fl.y = metres along x 1.6 +
        // the span's phase, fl.z = +-1 top / bottom edge, vr = the span's own variation (0.6-1.2, 0.6-1.7, 0.3-1.7).
        float g = rm_gust(Pos.xz, T);
        float wsp = ws * (0.8 + 0.45 * g);
        float s = fl.x, sq = sqrt(s);
        float x = fl.y * 0.625;                         // metres along the span (+ its phase)
        float ph = vr.y * 5.0 + vr.z * 3.0;
        float across = dot(float3(wd.x, 0.0, wd.y), side);
        // steady bow downwind (pressure ~ v^2, capped)
        float bow = s * min(0.2, 0.0035 * wsp * wsp + 0.006 * wsp) * across;
        // the whole span swinging, irregular (incommensurate sines)
        float sway = s * (0.006 + 0.0045 * wsp) * (sin(T * 3.7 * vr.x + ph) + 0.55 * sin(T * 6.1 + ph * 1.7) + 0.3 * sin(T * 9.3 * vr.x + ph * 0.3));
        // waves running along the span, both ways
        float trav = sq * (0.003 + 0.0025 * wsp) * (0.5 + g) * (sin(x * 2.6 - T * 15.7 + ph) + 0.6 * sin(x * 4.1 + T * 21.4 + ph * 2.1));
        // the ribbon flapping about its own axis, in bursts with the gusts
        float burst = 0.55 + 0.45 * sin(T * 1.9 + x * 0.7 + ph) * sin(T * 0.83 + ph * 0.4);
        float tA = min(1.1, 0.08 + 0.085 * wsp) * (0.5 + 0.7 * g) * burst * sq;
        float tw = tA * (sin(x * 5.5 - T * 47.0 + ph) * 0.65 + sin(x * 8.3 - T * 66.0 + ph * 1.3) * 0.35);
        float hw = 0.0375;                              // half the tape's width
        OutPos += side * (bow + sway + trav + fl.z * hw * sin(tw));
        OutPos.y += -abs(bow) * 0.35 + 0.5 * trav - fl.z * hw * (1.0 - cos(tw));
        return;
    }
    // feather flag: local frame (unscaled), pole foot at the origin, cloth on +x, face -z (Unity)
    float3 base = UV2.xyz;
    float3 p = (Pos - base) / FLAG_S;
    float3 n = Nrm;
    float ph = UV3.w * 6.2832;
    float g = rm_gust(base.xz, T);
    if (kind < 1.5)
    {
        float t = UV3.x, s = UV3.y, e = 0.02;
        float z = rm_disp(t, s, T, g, ws, ph);
        float dzs = (rm_disp(t, s + e, T, g, ws, ph) - z) / (e * CLOTH_W);
        float dzt = (rm_disp(t + e, s, T, g, ws, ph) - z) / (e * CLOTH_H);
        p.z -= z;
        p.x -= abs(z) * 0.35 * s;   // the cloth can't stretch: the waving free edge comes in a little
        n = normalize(float3(dzs, dzt, -1.0));
    }
    // the fibreglass pole bows downwind (~ height^2, more in a gust, swaying)
    float q = saturate(p.y / POLE_H);
    float bend = (0.05 + 0.08 * ws * 0.25 + 0.3 * g) + 0.05 * (0.4 + g) * sin(T * 1.7 + ph * 1.3) + 0.02 * sin(T * 3.1 + ph);
    p.x += bend * q * q;
    p.y -= 0.45 * bend * bend * q * q * q / POLE_H;
    // the whole flag swings round its pole to stream downwind, with a lazy wander
    float a = atan2(wd.y, wd.x) + 0.22 * sin(T * 0.53 + ph) + 0.12 * g * sin(T * 1.9 + ph * 2.1);
    float ca = cos(a), sa = sin(a);
    OutPos = base + float3(p.x * ca - p.z * sa, p.y, p.x * sa + p.z * ca) * FLAG_S;
    OutNrm = float3(n.x * ca - n.z * sa, n.y, n.x * sa + n.z * ca);
}

void RunoutMarkingSurface_float(float4 Color, float4 UV0, float4 UV2, float4 UV3, out float3 BaseColor, out float Smoothness, out float Metallic)
{
    float kind = UV3.z;
    if (kind > 2.5)
    {
        // fence wood (Godot wood_fence.gdshader): the scan box-mapped in metres (uv0.xy = along the grain, across), the vertex
        // colour picks the finish: brown = bare weathered wood at that tone, near white = paint worn through to grey wood
        float seed = UV0.w;
        float2 uv = UV0.xy + float2(seed * 5.3, seed * 2.1);
        float3 wood = SAMPLE_TEXTURE2D(_RunoutWoodTex, sampler_RunoutWoodTex, uv).rgb;
        float rough = SAMPLE_TEXTURE2D(_RunoutWoodRough, sampler_RunoutWoodTex, uv).r;
        const float3 WOOD_MEAN = float3(0.2023, 0.1249, 0.0732);
        float3 tint = Color.rgb;
        float lum = dot(tint, float3(0.3, 0.55, 0.15));
        float painted = smoothstep(0.35, 0.6, lum);
        float3 bare = clamp(wood / WOOD_MEAN, 0.55, 1.45) * tint;
        float wl = dot(wood / WOOD_MEAN, 0.333);
        float3 paint = tint * (0.78 + 0.22 * clamp(wl, 0.0, 1.6));
        float g = dot(SAMPLE_TEXTURE2D(_RunoutGrimeTex, sampler_RunoutWoodTex, UV0.xy * 0.9 + seed).rgb, 0.333);
        float flake = smoothstep(0.62, 0.42, g);
        float3 grey = dot(wood, 0.33) * 1.5 + float3(0.04, 0.035, 0.03);
        float3 col = lerp(bare, lerp(paint, grey, flake), painted);
        rough = lerp(rough, lerp(0.7, rough, flake), painted);
        col *= lerp(1.0, 0.6, 1.0 - smoothstep(0.0, 0.3, UV0.z - 0.12));   // damp, muddy foot
        BaseColor = col;
        Smoothness = 1.0 - rough;
        Metallic = 0.0;
        return;
    }
    if (kind < 0.5)
    {
        BaseColor = Color.rgb;   // tape / stake (linear vertex colours)
        Smoothness = 0.58;       // (Godot roughness 0.42: the tape's foil)
        Metallic = 0.05;
    }
    else if (kind < 1.5)
    {
        // this design's column of the print, drawn upright (pole left, top up), inset so neighbours never bleed in
        float2 uv = float2((UV2.w + 0.004 + saturate(UV0.y) * 0.992) / DESIGNS, UV0.x);
        BaseColor = SAMPLE_TEXTURE2D(_RunoutFlagTex, sampler_RunoutFlagTex, uv).rgb;
        Smoothness = 0.28;
        Metallic = 0.0;
    }
    else
    {
        BaseColor = float3(0.035, 0.036, 0.04);   // black powder-coated metal
        Smoothness = 0.58;
        Metallic = 0.6;
    }
}

#endif
