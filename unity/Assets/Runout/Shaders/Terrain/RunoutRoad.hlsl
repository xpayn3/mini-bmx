// The trail's surface on top of Unity's terrain layers: the Custom Function node "RunoutRoad" of
// RunoutTerrain.shadergraph (HDRP Terrain Lit Shader Graph, built by Tools/build_terrain_graph.py).
// Port of Godot's ground.gdshader road (godot/scripts/world/ground.gdshader, the per-pixel path):
//   - the dirt / land edge never a ruler line: the baked dirt weight read through a warped, widened tap pattern, then
//     blended with the land through both surfaces' heights (stones poke through, grass creeps over the dirt)
//   - photo-scanned dirt (Poly Haven CC0: rocky_trail stony, forest_ground_04 packed, dry_ground_rocks hardpack,
//     forrest_ground_01 forest litter), each read twice at different sizes / turns and height-blended (no tiling seen),
//     parallax close to the camera (stones stand up), side projection on slopes (no smears down banks)
//   - nine riders' own ridden lines on the racing line, three riders' tyre prints, six stray lines, playful marks
//     (donut, figure of eight, slalom, skid arc), locked-wheel run-off skids, loose grit beside the lines, built jumps'
//     worn track, damp soil + puddles in the worn lines
//   - regional drift (stone size, stoniness, hardpack stretches, dirt tone, wear: ~150-300 m), the dirt matched to the
//     land beside it, a stony shoulder breaking out into the land, needle litter along forest trails
// Unity on top of Godot's version: puddles are real water (smoothness ~0.9, HDRP SSR / reflection probes reflect in
// them), damp soil darkens AND gets a little glossier (porous wet surface), the relief's hollows feed HDRP's AO
// (specular occlusion too), and the relief's sub-pixel bumpiness widens the highlight (specular anti-aliasing).
// All patterns are in Godot world coordinates (x, z), so they sit exactly where Godot draws them.
// Per tile (MaterialPropertyBlock from WorldStreamer, world/RoadBake.cs): _RoadA..D + _RoadOn. Globals (RoadSurface.cs):
// the scans, _RoadOrigin, _RoadParams*.
#ifndef RUNOUT_ROAD_INCLUDED
#define RUNOUT_ROAD_INCLUDED

TEXTURE2D(_RoadA);   // across (m), the ridden line's place across, metres along, a run-off skid's place across
TEXTURE2D(_RoadB);   // road, dry country, built jump, run-off skid strength
TEXTURE2D(_RoadC);   // dirt weight, riders in the air, corner load, how narrow
TEXTURE2D(_RoadD);   // trail dirt colour (sRGB), forest
TEXTURE2D(_RoadE);   // the swept edge profile: shoulder width, bank width, shoulder rise, bank step (m)
TEXTURE2D(_RoadF);   // its flat grass top width, gutter depth (m), the trail's half-width, how much applies (1 - jump)
SAMPLER(sampler_RoadA);
float _RoadOn;       // 1 on near tiles with road data

TEXTURE2D(_RoadRockCol); TEXTURE2D(_RoadRockNr);
TEXTURE2D(_RoadPackCol); TEXTURE2D(_RoadPackNr);
TEXTURE2D(_RoadDryCol);  TEXTURE2D(_RoadDryNr);
TEXTURE2D(_RoadLitCol);  TEXTURE2D(_RoadLitNr);
SAMPLER(sampler_RoadRockCol);
float4 _RoadOrigin;     // xy = GodotSpace.Origin x, z (Godot = (unity x + o.x, o.y - unity z))
float4 _RoadParams0;    // x on (0 = only the plain dirt colour), y edge wander, z edge fade, w dirt matched to the land
float4 _RoadParams1;    // x scan colour, y stony shoulder, z scan relief, w parallax
float4 _RoadParams2;    // x line relief, y playful marks share, z puddles, w debug view (1 masks, 2 edge weight)
float4 _RoadParams3;    // x wetness gloss, y AO strength, z spec AA, w trail bump
#ifndef RUNOUT_HEXON_DECL
#define RUNOUT_HEXON_DECL
float _RunoutHexOn;   // global (RoadSurface): 1 = hex tiling, 0 = plain (one read); declared by both terrain includes
#endif
float4 _RoadParams4;    // x how much of the palette's hue is taken out (0 = Godot's orange-brown)

static const float SCAN_DEPTH = 0.05;   // m: the parallax relief's depth
static const float3 LUMW = float3(0.2126, 0.7152, 0.0722);
static const float3 LIT_MEAN = float3(0.105, 0.085, 0.055);   // the forest litter scan's mean linear colour (ground.gdshader)

float rd_hash(float3 p) { p = frac(p * 0.1031); p += dot(p, p.zyx + 31.32); return frac((p.x + p.y) * p.z); }
float3 rd_hash3(float2 p)
{
    float3 q = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yxz + 33.33);
    return frac((q.xxy + q.yzz) * q.zyx);
}
float rd_noise(float3 p)
{
    float3 i = floor(p), f = frac(p), u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(rd_hash(i), rd_hash(i + float3(1, 0, 0)), u.x), lerp(rd_hash(i + float3(0, 1, 0)), rd_hash(i + float3(1, 1, 0)), u.x), u.y),
                lerp(lerp(rd_hash(i + float3(0, 0, 1)), rd_hash(i + float3(1, 0, 1)), u.x), lerp(rd_hash(i + float3(0, 1, 1)), rd_hash(i + float3(1, 1, 1)), u.x), u.y), u.z);
}
float2 rd_pebbles(float2 p)
{
    p += (float2(rd_noise(float3(p * 1.7, 3.1)), rd_noise(float3(p * 1.7, 8.7))) - 0.5) * 0.5;
    float2 i = floor(p), f = frac(p);
    float2 best = 0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            float2 g = float2(x, y);
            float3 h = rd_hash3(i + g + 17.0);
            if (h.z < 0.55) continue;
            float r = 0.07 + 0.22 * (h.z - 0.55) * (h.z - 0.55) * 4.0;
            float2 dv = (g + 0.2 + 0.6 * h.xy - f) * float2(1.0, 0.75 + 0.5 * h.x);
            float k = 1.0 - smoothstep(r * 0.4, r, length(dv));
            if (k > best.x) best = float2(k, h.y * 2.0 - 0.6);
        }
    return best;
}
static float rd_hex = 1.0;   // this pixel: hex-tile the scans (near; far off one read is enough)
float2 rd_hash2(float2 p) { return frac(sin(float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)))) * 43758.5453); }
// a scan's texel at a world point, turned (a = cos, sin) and sized (inv = 1 / metres). Hex-tiled near the camera: three
// reads at the corners of a triangle grid (a third of the scan across), each shifted at random into the scan, blended
// (the scans tiled every ~2 m and their pale blotches lined up into stripes across the trail)
float4 rd_read(TEXTURE2D_PARAM(tx, smp), float2 p, float2 dx, float2 dy, float2 a, float inv)
{
    float2 b = float2(-a.y, a.x);
    float2 uv = float2(dot(p, a), dot(p, b)) * inv;
    float2 gx = float2(dot(dx, a), dot(dx, b)) * inv, gy = float2(dot(dy, a), dot(dy, b)) * inv;
    if (rd_hex < 0.5) return SAMPLE_TEXTURE2D_GRAD(tx, smp, uv, gx, gy);
    float2 q = uv * 3.4641016;
    float2 skew = float2(q.x - 0.57735027 * q.y, 1.15470054 * q.y);
    float2 bb = floor(skew);
    float3 t = float3(frac(skew), 0.0);
    t.z = 1.0 - t.x - t.y;
    float3 w; float2 v1, v2, v3;
    if (t.z > 0.0) { w = float3(t.z, t.y, t.x); v1 = bb; v2 = bb + float2(0, 1); v3 = bb + float2(1, 0); }
    else { w = float3(-t.z, 1.0 - t.y, 1.0 - t.x); v1 = bb + 1.0; v2 = bb + float2(1, 0); v3 = bb + float2(0, 1); }
    w = w * w * w * w;
    w /= max(w.x + w.y + w.z, 1e-5);
    return SAMPLE_TEXTURE2D_GRAD(tx, smp, uv + rd_hash2(v1), gx, gy) * w.x + SAMPLE_TEXTURE2D_GRAD(tx, smp, uv + rd_hash2(v2), gx, gy) * w.y
         + SAMPLE_TEXTURE2D_GRAD(tx, smp, uv + rd_hash2(v3), gx, gy) * w.z;
}
// a scan's relief at the same spot: xy = the surface normal's lean in world (Godot) x / z, z = roughness
float3 rd_relief(TEXTURE2D_PARAM(tx, smp), float2 p, float2 dx, float2 dy, float2 a, float inv)
{
    float2 b = float2(-a.y, a.x);
    float3 n = rd_read(TEXTURE2D_ARGS(tx, smp), p, dx, dy, a, inv).rgb;
    n.xy = n.xy * 2.0 - 1.0;
    return float3(a * n.x + b * n.y, n.z);   // (green = tilt toward +v: Unity samples images bottom-up; Godot top-down had -b)
}
// height blend: the share of b, w = how much b is wanted; the higher surface wins near the middle
float rd_hb(float ha, float hb, float w)
{
    float a = (1.0 - w) + ha * 0.6, b = w + hb * 0.6;
    float m = max(a, b) - 0.18;
    float x = max(a - m, 0.0), y = max(b - m, 0.0);
    return y / max(x + y, 1e-4);
}
float3 rd_srgb(float3 c) { return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4); }

#define RD_TEX(t) TEXTURE2D_ARGS(t, sampler_RoadRockCol)

// the trail's swept edge profile (TerrainField.micro_detail) at o m past its half-width: the shoulder rising, the bank step,
// the flat grass top easing back to the land, the gutter dug along the bank's foot (m)
static const float ROAD_GRID_BANK = 0.5;   // m: the terrain's heights carry the bank / gutter at least this wide (WorldStreamer.GRID_BANK)
// minBank > 0: as the heightmap carries it (bank step and gutter widened)
float rd_prof(float o, float4 E, float4 F, float minBank)
{
    float sw = E.x, bw = max(E.y, minBank), sh = E.z, bh = E.w, top = F.x, gd = F.y;
    float p = sh * smoothstep(-0.15, sw, o) + bh * smoothstep(sw, sw + bw, o) - (sh + bh) * smoothstep(sw + bw + top, sw + bw + top + 2.0, o);
    if (gd > 0.0)
    {
        float gc = saturate(1.0 - abs(o - (sw - 0.12)) / max(0.24, minBank * 0.8));
        p -= gd * gc * gc * (3.0 - 2.0 * gc);
    }
    return p;
}

void RunoutRoadBase(float3 BaseColor, float3 NormalTS, float Smoothness, float Occlusion, float LandHeight, float3 PosAbs, float3 PosRWS, float3 NormalWS, float2 UV,
                      out float3 OutColor, out float3 OutNormal, out float OutSmooth, out float OutAO)
{
    OutColor = BaseColor; OutNormal = NormalTS; OutSmooth = Smoothness; OutAO = Occlusion;
#ifndef SHADERGRAPH_PREVIEW
    // Godot world coordinates of this pixel (floating origin taken back out, z mirrored)
    float2 p = float2(PosAbs.x + _RoadOrigin.x, _RoadOrigin.y - PosAbs.z);
    float3 P = float3(p.x, PosAbs.y, p.y);
    float2 pdx = ddx(p), pdy = ddy(p);
    float gpx = length(abs(pdx) + abs(pdy));
    float f1 = 1.0 - smoothstep(0.012, 0.04, gpx);
    float f2 = 1.0 - smoothstep(0.035, 0.12, gpx);
    float f3 = 1.0 - smoothstep(0.1, 0.45, gpx);
    // the land is never one flat tone (all tiles, near and far): slow patches ~25 m and ~5 m (damp / sun-dried / thin soil),
    // Godot's ground_macro; with the hex-tiled layers this hides any repeat that's left far off
    if (_RoadParams4.y > 0.0)
    {
        float mac = rd_noise(float3(p * 0.04, 9.3)) * 0.6 + rd_noise(float3(p * 0.2, 2.2)) * 0.4;
        float mac2 = rd_noise(float3(p * 0.009, 5.1));   // ~110 m: whole hillsides a shade warmer / cooler
        BaseColor *= (1.0 + (mac - 0.5) * _RoadParams4.y) * lerp(float3(1.04, 1.0, 0.94), float3(0.96, 1.0, 1.05), mac2);
        OutColor = BaseColor;
    }
    if (_RoadOn < 0.5 || _RoadParams0.x <= 0.0) return;

    // the tile's road data: texel centres on the heightmap's vertices (neighbour tiles share their border texels)
    uint tw, th;
    _RoadA.GetDimensions(tw, th);
    float tn = (float)tw;
    float2 ruv = (UV * (tn - 1.0) + 0.5) / tn;
    float4 tf = SAMPLE_TEXTURE2D(_RoadA, sampler_RoadA, ruv);
    float4 tf2 = SAMPLE_TEXTURE2D(_RoadB, sampler_RoadA, ruv);
    float4 tf3 = SAMPLE_TEXTURE2D(_RoadC, sampler_RoadA, ruv);
    float4 tdd = SAMPLE_TEXTURE2D(_RoadD, sampler_RoadA, ruv);
    float tileM = (tn - 1.0) * 0.5;   // metres per tile side (one texel per 0.5 m heightmap vertex)
    float t = tf3.r;
    float tfor = tdd.a;
    float3 dirtc = rd_srgb(tdd.rgb);

    // ---- the road's edge: the baked weight read again through a warped spot (three scales of wander, how wild by stretch),
    // averaged over four taps ~1 m apart (a ~3 m fade). Built jumps and berms keep a crisp edge; tile borders the baked one
    float jmk = max(tf2.b, 0.85 * smoothstep(0.3, 0.65, tf3.b));
    if (_RoadParams0.y > 0.0)
    {
        float2 w1 = float2(rd_noise(float3(p * 0.033, 3.3)), rd_noise(float3(p * 0.033 + 17.0, 7.7))) - 0.5;
        float2 w2 = float2(rd_noise(float3(p * 0.11, 2.1)), rd_noise(float3(p * 0.11 + 31.0, 4.4))) - 0.5;
        float2 w3 = float2(rd_noise(float3(p * 0.55, 1.1)), rd_noise(float3(p * 0.55 + 9.0, 5.5))) - 0.5;
        float loose = 0.45 + 1.1 * rd_noise(float3(p * 0.017, 8.8));
        float nar = 1.0 - 0.8 * tf3.a;
        float2 wm = (w1 * 4.4 + w2 * 2.2 + w3 * 1.0 * f3) * loose * _RoadParams0.y * (1.0 - jmk) * nar;
        float2 bd = min(UV, 1.0 - UV) * tileM;
        float bk = smoothstep(0.0, 2.4, min(bd.x, bd.y));
        wm *= bk;
        // (Godot z runs against the tile's v: the warp's z goes the other way in UV)
        float2 wuv = float2(wm.x, -wm.y) / tileM;
        float sp = (0.9 + 0.5 * _RoadParams0.z) * bk * (1.0 - jmk) * lerp(0.35, 1.0, nar) / tileM;
        float2 u0 = ruv + wuv;
        float ta = SAMPLE_TEXTURE2D(_RoadC, sampler_RoadA, u0 + float2(sp, sp * 0.4)).r + SAMPLE_TEXTURE2D(_RoadC, sampler_RoadA, u0 + float2(-sp, -sp * 0.4)).r
                 + SAMPLE_TEXTURE2D(_RoadC, sampler_RoadA, u0 + float2(-sp * 0.4, sp)).r + SAMPLE_TEXTURE2D(_RoadC, sampler_RoadA, u0 + float2(sp * 0.4, -sp)).r;
        t = lerp(t, ta * 0.25, bk * (1.0 - jmk));
    }
    // the edge profile here (its numbers change over metres: read at the tile's 0.5 m texels)
    float4 pE = SAMPLE_TEXTURE2D(_RoadE, sampler_RoadA, ruv), pF = SAMPLE_TEXTURE2D(_RoadF, sampler_RoadA, ruv);
    float pK = pF.w * (pF.z > 0.0 ? 1.0 : 0.0);
    if (t <= 0.002 && tf2.a <= 0.01 && pK <= 0.001) return;   // plain land

    // fine noise only where it still shows (0.5 = faded out)
    float n0 = rd_noise(P * 2.3 + 3.3), n1 = 0.5, n2 = 0.5;
    if (f2 > 0.0) n1 = rd_noise(P * 9.0);
    if (f1 > 0.0) n2 = rd_noise(P * 23.0 + 7.1);
    // the land's own height (Unity's layers' height maps, blended): the dirt meets the moss / cracks / gravel through their real
    // relief (stones push through the moss, moss creeps into the dirt's hollows), with a little noise so it never follows one
    // texture's pattern for long
    float hG = lerp(lerp(0.5, n1, f2) * 0.55 + lerp(0.5, n2, f1) * 0.25 + n0 * 0.2, saturate(LandHeight) * 0.75 + n0 * 0.25, _RoadParams4.z);
    float peb_f = 1.0 - smoothstep(0.003, 0.009, gpx);
    float2 pb = 0;
    if (peb_f > 0.0) pb = rd_pebbles(p * 16.0);
    float peb = pb.x * peb_f;
    float hD = peb * 0.6 + rd_noise(P * 3.1 + 11.0) * 0.45 + rd_noise(P * 0.9 + 2.0) * 0.3;

    // ---- the photo-scanned dirt
    float sfar = 1.0 - smoothstep(0.25, 0.6, gpx);
    rd_hex = (_RunoutHexOn > 0.5 && gpx < 0.3) ? 1.0 : 0.0;   // (past ~30 cm a pixel the scans have faded out of the dirt)
    float4 reg = float4(rd_noise(float3(p * 0.0045, 61.0)), rd_noise(float3(p * 0.0038, 73.0)), rd_noise(float3(p * 0.0052, 85.0)), rd_noise(float3(p * 0.0041, 97.0)));
    float reg_wear = 0.45 + 0.9 * smoothstep(0.25, 0.75, rd_noise(float3(p * 0.0047, 109.0)));
    // the ground's own normal (the terrain's, world): slopes, banks
    float3 tnU = normalize(NormalWS);
    float ny = tnU.y;
    float wside = 1.0 - smoothstep(0.7, 0.92, ny);
    sfar *= smoothstep(0.2, 0.4, ny);
    float2 fuvx = P.zy / 2.2, fuvz = P.xy / 2.2;
    float fwx = pow(abs(tnU.x), 4.0), fwz = pow(abs(tnU.z), 4.0);
    fwx /= max(fwx + fwz, 1e-5);
    float4 rk = 0.5, pk = 0.5, lit = 0.5;
    float3 nlit = float3(0, 0, 0.9), nrk = float3(0, 0, 0.9), npk = float3(0, 0, 0.9);
    float tdry = tf2.g;
    if (sfar > 0.0)
    {
        float sw = smoothstep(0.25, 0.75, rd_noise(float3(p * 0.13, 3.9)) * 0.45 + reg.x * 0.55);
        const float2 RA = float2(0.966, 0.259), RB = float2(-0.5, 0.866), PA = float2(0.259, -0.966), PB = float2(-0.866, -0.5);
        // parallax: close to the camera the scans are read where the eye ray meets the stony scan's height field
        float2 sp = p;
        float camd = length(PosRWS);   // (HDRP's world space is camera-relative: the camera sits at 0)
        float3 V = -PosRWS / max(camd, 1e-4);
        float pom = _RoadParams1.w * (1.0 - smoothstep(6.0, 14.0, camd)) * (1.0 - wside);
        if (pom > 0.0)
        {
            float2 Vg = float2(V.x, -V.z);   // (Godot xz)
            float2 dir = -Vg / max(V.y, 0.3) * SCAN_DEPTH * pom;
            float2 off = 0;
            [unroll] for (int i = 0; i < 4; i++)
            {
                float2 q = p + off;
                float h = lerp(rd_read(RD_TEX(_RoadRockCol), q, pdx, pdy, RA, 1.0 / 2.2).a, rd_read(RD_TEX(_RoadRockCol), q + 23.0, pdx, pdy, RB, 1.0 / 3.8).a, sw);
                off = lerp(off, dir * (1.0 - h), 0.6);
            }
            sp = p + off;
        }
        float4 a0 = rd_read(RD_TEX(_RoadRockCol), sp, pdx, pdy, RA, 1.0 / 2.2), a1 = rd_read(RD_TEX(_RoadRockCol), sp + 23.0, pdx, pdy, RB, 1.0 / 3.8);
        float bw = rd_hb(a0.a, a1.a, sw);
        rk = lerp(a0, a1, bw);
        nrk = lerp(rd_relief(RD_TEX(_RoadRockNr), sp, pdx, pdy, RA, 1.0 / 2.2), rd_relief(RD_TEX(_RoadRockNr), sp + 23.0, pdx, pdy, RB, 1.0 / 3.8), bw);
        float4 c0 = rd_read(RD_TEX(_RoadPackCol), sp + 7.0, pdx, pdy, PA, 1.0 / 2.0), c1 = rd_read(RD_TEX(_RoadPackCol), sp - 41.0, pdx, pdy, PB, 1.0 / 2.4);
        float cw = rd_hb(c0.a, c1.a, 1.0 - sw);
        pk = lerp(c0, c1, cw);
        npk = lerp(rd_relief(RD_TEX(_RoadPackNr), sp + 7.0, pdx, pdy, PA, 1.0 / 2.0), rd_relief(RD_TEX(_RoadPackNr), sp - 41.0, pdx, pdy, PB, 1.0 / 2.4), cw);
        if (wside > 0.01)
        {
            float4 sc = lerp(SAMPLE_TEXTURE2D_GRAD(_RoadRockCol, sampler_RoadRockCol, fuvz, ddx(fuvz), ddy(fuvz)), SAMPLE_TEXTURE2D_GRAD(_RoadRockCol, sampler_RoadRockCol, fuvx, ddx(fuvx), ddy(fuvx)), fwx);
            rk = lerp(rk, sc, wside);
            pk = lerp(pk, sc, wside * 0.7);
            nrk.xy *= 1.0 - wside;
            npk.xy *= 1.0 - wside;
        }
        float tdry_s = max(tdry, smoothstep(0.64, 0.8, reg.y) * 0.75);
        if (tdry_s > 0.01)
        {
            const float2 DA = float2(0.574, 0.819);
            float4 d0 = rd_read(RD_TEX(_RoadDryCol), sp - 13.0, pdx, pdy, DA, 1.0 / 2.6);
            float dw = rd_hb(pk.a, d0.a, tdry_s) * (1.0 - wside);
            pk = lerp(pk, d0, dw);
            npk = lerp(npk, rd_relief(RD_TEX(_RoadDryNr), sp - 13.0, pdx, pdy, DA, 1.0 / 2.6), dw);
        }
        if (tfor > 0.01)
        {
            const float2 LA = float2(-0.951, 0.309);
            lit = rd_read(RD_TEX(_RoadLitCol), sp + 5.0, pdx, pdy, LA, 1.0 / 2.4);
            nlit = rd_relief(RD_TEX(_RoadLitNr), sp + 5.0, pdx, pdy, LA, 1.0 / 2.4);
        }
        hD = lerp(hD, rk.a * 0.85 + rd_noise(P * 0.9 + 2.0) * 0.3, sfar);
    }
    // dirt / land through their heights
    float a1h = (1.0 - t) + hG * 0.75, a2h = t + hD * 0.75;
    float mh = max(a1h, a2h) - 0.28;
    float b1 = max(a1h - mh, 0.0), b2 = max(a2h - mh, 0.0);
    float wd = lerp(t, b2 / max(b1 + b2, 1e-4), f3);
    // faint dirt (a thin side path, the very edge) only shows as a soft trace: through the height blend it broke into bright
    // specks against dark land
    wd = lerp(min(wd, t * 1.5), wd, smoothstep(0.25, 0.5, t));

    // ---- the trail's marks, in its own frame (across / along)
    float tcolk = 1.0;
    float2 tslope = 0;
    float trough = 0.95, tbump = 0.0, thgt = 0.0;
    float m_driven = 0, m_loose = 0, m_tracks = 0, m_wet = 0, m_puddle = 0, m_skid = 0, m_stray = 0, m_play = 0, jm = 0;
    float t_air = tf3.g;
    float depth_k = lerp(0.2, 1.5, tf3.b);
    float tnear = 1.0 - smoothstep(0.25, 0.7, gpx);
    float line_ = 0.0;
    if (tnear > 0.0)
    {
        // where the nearest trail switches (the course <-> a side path) the frame jumps: fade the marks there
        float tspan = max(abs(ddx(tf.b)) + abs(ddy(tf.b)), abs(ddx(tf.r)) + abs(ddy(tf.r)) + abs(ddx(tf.g)) + abs(ddy(tf.g))) / max(gpx, 1e-4) * 0.5;
        float tfk = 1.0 - smoothstep(1.8, 3.5, tspan);   // (m the frame jumps per 0.5 m: ~0.5 normally)
        float ac = tf.r, off = tf.g, sl = tf.b, rd = tf2.r, dry = tf2.g;
        jm = tf2.b;
        float lvl = smoothstep(0.988, 0.998, ny);
        // run-off skid: two locked tyres' streaks cut into the grass past the edge
        float skf = (1.0 - smoothstep(0.06, 0.22, gpx)) * tf2.a * tfk;
        if (skf > 0.0)
        {
            float sd = ac - tf.a + (rd_noise(float3(sl * 0.7, 31.0, 4.0)) - 0.5) * 0.1;
            float sk = max(1.0 - smoothstep(0.025, 0.06, abs(sd)), 0.6 * (1.0 - smoothstep(0.02, 0.05, abs(sd - 0.13))));
            m_skid = sk * skf * (0.65 + 0.35 * rd_noise(float3(sl * 2.3, ac * 30.0, 9.0)));
            wd = max(wd, m_skid * 0.8 * f3);
        }
        float n_s1 = rd_noise(float3(sl * 0.035, 7.0, 1.0));
        // the ridden lines: each rider's own narrow line, most on the racing line
        const float LG[9] = { 1.0, 1.0, 1.0, 1.0, 0.9, 1.15, 0.8, 0.55, 1.35 };
        const float LD[9] = { 0.0, 0.06, -0.07, 0.13, 0.22, 0.3, -0.28, -0.5, 0.55 };
        const float LW[9] = { 0.9, 0.8, 0.8, 0.65, 0.5, 0.5, 0.5, 0.4, 0.35 };
        float alt = 0.0;
        [unroll] for (int i = 0; i < 9; i++)
        {
            float fi = (float)i;
            float loose_k = abs(LD[i]) + abs(LG[i] - 1.0);
            float wob = (sin(sl * (0.047 + 0.011 * fi) + fi * 2.4) + sin(sl * (0.021 + 0.007 * fi) + fi * 5.1)) * (0.02 + 0.3 * loose_k);
            float c = off * LG[i] + LD[i] * (1.0 + 0.5 * rd) + wob;
            float pres = i < 4 ? 1.0 : smoothstep(-0.25, 0.25, sin(sl * (0.013 + 0.004 * fi) + fi * 1.7));
            float l = (1.0 - smoothstep(0.03, 0.11, abs(ac - c))) * LW[i] * pres;
            if (i < 4) line_ += l * (1.0 - line_); else alt += l * (1.0 - alt);
        }
        line_ *= 0.6 + 0.4 * smoothstep(0.25, 0.6, n_s1);
        line_ = (line_ + alt * (1.0 - line_)) * (1.0 - t_air) * tfk;
        float offb = off * 0.55 - 0.5, offc = off * 1.35 + 0.55;
        float rag = (n0 - 0.5) * 0.3 + (lerp(0.5, n1, f2) - 0.5) * 0.2;
        m_driven = saturate(max(line_, jm * 0.8 + line_ * 0.2) + rag * (1.0 - jm) * (0.25 + 0.75 * line_));
        m_driven = smoothstep(0.08, 0.8, m_driven);
        float edge = smoothstep(0.15, 0.5, t) * (1.0 - smoothstep(0.75, 0.98, t));
        float shoulder = smoothstep(0.05, 0.3, line_) * (1.0 - smoothstep(0.3, 0.8, line_));
        m_loose = saturate((1.0 - m_driven) * (0.45 + 0.4 * shoulder + 0.5 * edge) * (1.0 - 0.6 * jm));
        // tyre prints: three riders' tracks
        float trk_fade = 1.0 - smoothstep(0.02, 0.07, gpx);
        if (trk_fade > 0.0)
        {
            [unroll] for (int i = 0; i < 3; i++)
            {
                float fi = (float)i;
                float c = (i == 0 ? off : (i == 1 ? offb : offc)) + (rd_noise(float3(sl * (0.05 + 0.023 * fi), fi * 13.1, 5.0)) - 0.5) * (0.34 + 0.3 * rd);
                float pres = smoothstep(0.48, 0.62, rd_noise(float3(sl * 0.03 + fi * 31.0, 2.0, fi * 7.0)));
                float d = abs(ac - c);
                float knobs = 0.6 + 0.4 * smoothstep(-0.3, 0.3, sin(sl * 58.0 + fi * 2.0) * sin((ac - c) * 150.0 + sl * 20.0)) * f1 + 0.4 * (1.0 - f1) * 0.5;
                m_tracks = max(m_tracks, (1.0 - smoothstep(0.018, 0.04, d)) * pres * knobs);
            }
            m_tracks *= trk_fade * (0.6 + 0.4 * m_driven) * (1.0 - t_air) * tfk;
        }
        // stray lines + playful marks
        float stray_fade = 1.0 - smoothstep(0.05, 0.2, gpx);
        if (stray_fade > 0.0)
        {
            float reach = 0.95 + 0.9 * rd;
            [unroll] for (int i = 0; i < 6; i++)
            {
                float fi = (float)i;
                float c = (sin(sl * (0.011 + 0.0037 * fi) + fi * 4.1) * 0.7 + sin(sl * (0.031 + 0.006 * fi) + fi * 1.3) * 0.3) * reach + sin(sl * (0.17 + 0.02 * fi) + fi * 2.9) * 0.035;
                float pres = smoothstep(0.05, 0.45, sin(sl * (0.0083 + 0.0029 * fi) + fi * 2.3) + 0.25 * sin(sl * 0.047 + fi * 5.7));
                float wdt = 0.022 + 0.012 * frac(fi * 0.37);
                m_stray = max(m_stray, (1.0 - smoothstep(wdt, wdt + 0.035, abs(ac - c))) * pres * (0.55 + 0.45 * frac(fi * 0.61)));
            }
            m_stray *= stray_fade * (1.0 - 0.6 * jm) * (1.0 - 0.5 * m_driven) * (1.0 - t_air) * tfk;
            float ci = floor(sl / 26.0);
            float3 ph = rd_hash3(float2(ci, 71.0)), ph2 = rd_hash3(float2(ci + 13.0, 193.0));
            if (ph.x < _RoadParams2.y)
            {
                float2 q = float2(sl - (ci + 0.32 + 0.36 * ph.y) * 26.0, ac - (ph.z - 0.5) * (0.8 + 1.2 * rd));
                float r = (0.7 + 0.65 * ph2.x) * (1.0 + 0.5 * rd);
                float d;
                if (ph2.y < 0.38)
                    d = min(abs(length(q) - r), min(abs(length(q - float2(0.13, 0.08)) - r * 0.93), abs(length(q + float2(0.1, -0.07)) - r * 1.06)));
                else if (ph2.y < 0.62)
                    d = min(abs(length(q - float2(r, 0.0)) - r), abs(length(q + float2(r, 0.0)) - r));
                else if (ph2.y < 0.84)
                {
                    float wv = 0.5 * r, wk = 1.25;
                    d = abs(q.y - sin(q.x * wk) * wv) / sqrt(1.0 + pow(cos(q.x * wk) * wv * wk, 2.0))
                        + (1.0 - smoothstep(-6.5, -4.5, q.x) * (1.0 - smoothstep(4.5, 6.5, q.x))) * 9.0;
                }
                else
                    d = abs(length(q) - r * 1.7) + smoothstep(0.7, 1.0, abs(atan2(q.y, q.x) - (ph2.z - 0.5) * 4.0)) * 9.0;
                m_play = (1.0 - smoothstep(0.022, 0.055, d)) * (0.6 + 0.4 * ph2.z) * stray_fade * (1.0 - jm) * (1.0 - t_air) * tfk;
            }
        }
        // puddles: roads only, in the worn lines, level ground, not dry country, in stretches
        float zone = smoothstep(0.47, 0.62, rd_noise(float3(sl * 0.011, 21.0, 8.0)));
        zone = max(zone, _RoadParams2.z - 1.0);
        float inrut = max(1.0 - smoothstep(0.15, 0.8, abs(ac - off)), line_);
        float pn = rd_noise(float3(ac * 1.5, sl * 0.21, 13.0)) * (0.62 + 0.38 * inrut) + (n0 - 0.5) * 0.05 + (lerp(0.5, n1, f2) - 0.5) * 0.025;
        float pkk = tfk * zone * rd * lvl * (1.0 - jm) * (1.0 - smoothstep(0.3, 0.6, dry)) * smoothstep(0.85, 1.0, t) * (1.0 - smoothstep(0.3, 0.7, gpx)) * min(_RoadParams2.z, 1.0);
        float paa = gpx * 1.6;
        m_wet = smoothstep(0.44 - paa, 0.56 + paa, pn) * pkk;
        m_puddle = smoothstep(0.565 - paa, 0.59 + paa, pn) * pkk;

        // relief from the scans: packed on the line, loose gravel beside it
        float3 rl = lerp(npk, nrk, saturate(m_loose * 1.2 + rd * 0.35) * (1.0 - m_driven));
        float rfade = 1.0 - smoothstep(0.08, 0.35, gpx);
        tbump = (1.0 - 0.6 * m_driven * (1.0 - 0.6 * jm)) * (1.0 - 0.35 * jm) * rfade * tnear;
        tslope = rl.xy * tbump;
        // colour: small steps (driven dirt tighter and paler when dry, grit speckled, streaks along the trail, scuffs)
        float streak = (rd_noise(float3(ac * 9.0, sl * 0.3, 2.0)) - 0.5) * tfk;
        float scuff = smoothstep(0.55, 0.8, rd_noise(float3(p * 0.55, 4.0)));
        float k = 1.0;
        k *= 1.0 + m_driven * (0.05 * dry - 0.03) + m_loose * 0.05;
        k *= 1.0 + streak * 0.09 * f2 * (0.35 + 0.65 * m_driven);
        k *= 1.0 + scuff * 0.045 * (1.0 - 0.5 * jm);
        k *= 1.0 + peb * 0.16 * pb.y * (0.25 + 0.75 * m_loose) + (n2 - 0.5) * 0.1 * f1 * (1.0 - 0.6 * m_driven);
        k *= 1.0 - 0.1 * length(rl.xy) * tbump;
        k *= 1.0 - 0.11 * m_tracks;
        k *= 1.0 - 0.24 * m_skid;
        k *= 1.0 - 0.055 * m_stray;
        k *= 1.0 - 0.075 * m_play;
        // relief height: worn lines are grooves, prints and skids pressed in, grit proud, the unridden ground lumpy
        float lump = (rd_noise(float3(ac * 5.0, sl * 0.9, 6.0)) - 0.5) * 0.012 * tfk + (n1 - 0.5) * 0.006 * f2;
        thgt = -0.03 * line_ * depth_k * (1.0 - 0.7 * jm) - 0.008 * m_tracks * depth_k - 0.014 * m_skid - 0.006 * m_stray - 0.007 * m_play
             + (peb * (0.006 + 0.008 * pb.y) + lump) * (0.3 + 0.7 * m_loose) * (1.0 - 0.4 * jm);
        thgt *= (1.0 - smoothstep(0.04, 0.16, gpx)) * tnear * (1.0 - m_puddle);
        k *= 1.0 + thgt * 2.2;
        k *= 1.0 + jm * 0.04;
        k = lerp(k, 1.0 + (k - 1.0) * 0.8, jm);
        tcolk = lerp(1.0, k, tnear);
        trough = lerp(0.95, max(lerp(rl.z, 0.8, 0.5 * m_driven + 0.3 * jm) - 0.06 * m_tracks, 0.9), rfade * tnear);
    }
    float3 landc = BaseColor;
    // the road's dirt is the land's own soil, packed bare: its brightness follows the land beside it (Unity's photo
    // layers, darker or lighter), the biome palette gives the hue, part desaturated (Godot's palette is an orange-brown
    // made for Godot's grading; next to real scanned ground it read near black)
    if (_RoadParams0.w > 0.0)
    {
        float ll = dot(landc, LUMW), ld = max(dot(dirtc, LUMW), 1e-3);
        float want = clamp(ll * 1.08, 0.06, 0.4);
        float3 hue = lerp(dirtc / ld, 1.0, _RoadParams4.x);
        float3 lch = landc / max(ll, 1e-3);
        hue = lerp(hue, clamp(lch, 0.5, 1.6), 0.25);
        dirtc = lerp(dirtc, hue * want, _RoadParams0.w);
    }
    float drift = 1.0 + (rd_noise(float3(p * 0.05, 4.2)) - 0.5) * 0.1;
    dirtc *= lerp(float3(1.05, 0.99, 0.92), float3(0.97, 0.99, 1.03), smoothstep(0.25, 0.75, reg.z)) * (0.94 + 0.12 * reg.w);
    float2 sslope = 0;
    float3 srel = 1.0;
    float stn = 0.0, jtrack = 0.0;
    float sc_col = _RoadParams1.x;
    if (sfar > 0.0)
    {
        float stony = rd_noise(float3(p * 0.045, 41.0)) * 0.55 + rd_noise(float3(p * 0.16, 7.3)) * 0.3 + rd_noise(float3(p * 0.6, 2.9)) * 0.15;
        stony = smoothstep(0.28, 0.72, stony + (reg.w - 0.5) * 0.5);
        // the worn track up a built jump, on the racing line
        float jtk = (1.0 - smoothstep(0.12, 0.42, abs(tf.r - tf.g + sin(tf.b * 0.6) * 0.05))) * jm * (1.0 - t_air);
        jtrack = jtk;
        float drv = saturate(m_driven * (1.0 - 0.75 * jm) + jtk);
        float want = clamp(drv * 0.95 * reg_wear + jm * 0.15 + (0.75 - stony) * 0.9, 0.0, 0.95);
        float pkw = rd_hb(rk.a, pk.a, want);
        srel = lerp(1.0, lerp(rk.rgb * 2.0, lerp(1.0, pk.rgb * 2.0, 0.6), pkw), sc_col * sfar);
        stn = smoothstep(0.5, 0.85, rk.a) * (1.0 - pkw) * sfar * sc_col;
        float2 ssl = lerp(nrk.xy, npk.xy * 0.8, pkw) * _RoadParams1.z * (1.0 - 0.35 * jm);
        tslope = lerp(tslope, ssl * max(tnear, 0.6), sfar);
        trough = lerp(trough, max(lerp(nrk.z, npk.z, pkw), 0.9), sfar * wd);
    }
    float3 dcol = dirtc * tcolk * drift * srel * (1.0 - 0.08 * jtrack);
    dcol = lerp(dcol, dot(dcol, LUMW) * float3(1.06, 1.02, 0.96) * 1.1, stn * 0.6);
    float3 col = lerp(landc, dcol, wd);
    float dbgSt = 0.0, dbgLw = 0.0, dbgFace = 0.0;   // (debug view 7)
    // the stony shoulder: the scan's stones keep showing in the land past the dirt's edge, in patches
    if (sfar > 0.0 && _RoadParams1.y > 0.0)
    {
        float shp = smoothstep(0.25, 0.75, rd_noise(float3(p * 0.21, 6.1)) * 0.7 + rd_noise(float3(p * 0.85, 2.4)) * 0.3);
        float sho = smoothstep(0.0, 0.3, t) * (1.0 - wd) * (0.35 + 0.65 * shp) * _RoadParams1.y * sfar * (1.0 - jm) * (1.0 - 0.6 * tfor);
        // only along the main trail (where its edge profile is baked): along the thin side paths across the land it scattered
        // the stony scan's stones as rows of bright specks
        sho *= step(0.001, pF.z);
        float stony2 = smoothstep(0.28, 0.72, rd_noise(float3(p * 0.045, 41.0)) * 0.55 + rd_noise(float3(p * 0.16, 7.3)) * 0.3 + rd_noise(float3(p * 0.6, 2.9)) * 0.15);
        float th2 = 1.0 - 0.75 * sho * (0.35 + 0.9 * stony2);
        float st = smoothstep(th2 - 0.05, th2 + 0.05, rk.a) * step(0.01, sho);
        float3 stone = dirtc * drift * rk.rgb * 2.0;
        stone = lerp(stone, dot(stone, LUMW) * float3(1.06, 1.02, 0.96) * 1.12, 0.6);
        col = lerp(col, stone, st);
        dbgSt = st;
        sslope = nrk.xy * st * _RoadParams1.z;
    }
    // forest trail edges: needles / twigs / grass litter over the land and the dirt's outer edge
    if (sfar > 0.0 && tfor > 0.01)
    {
        float band = smoothstep(0.0, 0.35, t) * (1.0 - smoothstep(0.5, 0.95, wd)) * tfor * sfar * (1.0 - jm);
        float lw = smoothstep(0.0, 0.25, band - (1.0 - lit.a) * 0.55) * (1.0 - stn);
        float3 lcol = lit.rgb * 2.0 * LIT_MEAN * (dot(landc, LUMW) / dot(LIT_MEAN, LUMW));
        col = lerp(col, lcol, lw * 0.9);
        dbgLw = lw;
        sslope = lerp(sslope, nlit.xy * _RoadParams1.z, lw);
    }
    // ---- the swept edge profile, drawn at pixel scale (the 0.25 m terrain carries its shape; the 15-30 cm bank face and the
    // gutter are finer than that): bare darker soil on the bank's face with the stony scan in it, a little shade at its foot,
    // and rain water standing in the gutter in wet stretches (in dry country only in bends, where the runoff collects)
    float pO = abs(tf.r) - pF.z;
    float prof = 0.0, profSharp = 0.0, gutW = 0.0;
    if (pK > 0.001)
    {
        prof = rd_prof(pO, pE, pF, 0.0);
        // the bit of the profile the terrain doesn't carry: the real (sharp) profile minus the widened one in the heights
        profSharp = (prof - rd_prof(pO, pE, pF, ROAD_GRID_BANK)) * pK;
        // far off the sharp step is finer than a pixel: let it go (no sparkle), the widened one in the heights stays
        // (its slope comes from screen derivatives: only while the 15-30 cm step spans several pixels, i.e. within ~10-15 m;
        // further, a step a pixel or two wide became isolated sunlit facets, rows of bright dots along the far bends)
        profSharp *= 1.0 - smoothstep(0.008, 0.025, gpx);
        float bw = pE.y, bh = pE.w, sw = pE.x;
        // (anti-aliased: each band at least ~1.5 pixels wide, weakened by the same ratio, so far off it averages to a faint
        // line instead of breaking into a row of dots)
        float pw = gpx * 1.5;
        float fw = bw * 0.5 + 0.03;
        float face = saturate(1.0 - abs(pO - (sw + bw * 0.5)) / (fw + pw)) * (fw / (fw + pw)) * saturate(bh / 0.07) * pK;
        face *= (1.0 - jm) * (1.0 - smoothstep(0.25, 0.6, gpx));
        float foot = saturate(1.0 - abs(pO - sw) / (0.18 + pw)) * (0.18 / (0.18 + pw)) * saturate(bh / 0.07) * pK * (1.0 - jm);
        float3 soil = dirtc * drift * lerp(1.0, rk.rgb * 2.0, sc_col * sfar) * 0.72;
        col = lerp(col, soil, face * 0.85);
        dbgFace = face;
        col *= 1.0 - 0.22 * foot;
        sslope *= 1.0 - face;
        // gutter water: its depth 0..1, filled to a level that varies along it
        if (pF.y > 0.0)
        {
            float gc = saturate(1.0 - abs(pO - (sw - 0.12)) / (0.24 + pw));
            float gdep = gc * gc * (3.0 - 2.0 * gc) * (0.24 / (0.24 + pw)) * saturate(pF.y / 0.07) * pK;
            float rainz = max(smoothstep(0.42, 0.58, rd_noise(float3(p * 0.025, 17.0))), _RoadParams2.z - 1.0);
            float lvl = 0.3 + 0.35 * rd_noise(float3(p * 0.35, 5.0));
            float wetk = max(1.0 - smoothstep(0.3, 0.6, tdry), smoothstep(0.4, 0.75, tf3.b) * 0.9);
            float paa = max(gpx * 2.0, 0.04);
            gutW = smoothstep(lvl - paa, lvl + paa, gdep) * rainz * wetk * smoothstep(0.985, 0.997, ny) * min(_RoadParams2.z, 1.0);
            col *= 1.0 - 0.25 * gdep;   // (the gutter's bottom: damper, darker soil)
        }
    }

    // damp soil (darker, porous: a little gloss) then standing water (murky, mirror-smooth, SSR reflects the sky in it)
    float wetd = m_wet * wd;
    float pud = max(m_puddle * wd, gutW);
    col *= lerp(1.0, float3(0.6, 0.58, 0.56), wetd);
    col = lerp(col, dirtc * float3(0.3, 0.29, 0.27), pud * 0.85);

    // ---- normal: the scans' relief + the marks' height as a real slope (world gradient from screen derivatives)
    float flat_k = smoothstep(0.62, 0.82, ny);
    float hh = thgt * wd * _RoadParams2.x * flat_k + profSharp * _RoadParams4.w;
    float dhx = ddx(hh), dhy = ddy(hh);
    float det = pdx.x * pdy.y - pdx.y * pdy.x;
    float2 grad = 0;
    if (abs(det) > 1e-12) grad = float2(dhx * pdy.y - dhy * pdx.y, pdx.x * dhy - pdy.x * dhx) / det;
    grad = clamp(grad, -1.2, 1.2);
    float2 lean = sslope + tslope * (wd * _RoadParams3.w) * flat_k - grad;   // the normal's lean in Godot x / z
    // ripples on the puddles (wind), standing water lies level
    float2 rip = (float2(rd_noise(float3(p * 7.0 + _Time.y * 0.35, 1.0)), rd_noise(float3(p * 7.0 - _Time.y * 0.3, 6.0))) - 0.5) * 0.02 * f2;
    // into the terrain's tangent space (T = Unity +x, B = Unity +z = Godot -z): lean (x, z Godot) -> (x, -z)
    // on the dirt the land layers' own relief (cracks, grass) gives way to the trail's
    float3 nBase = normalize(lerp(NormalTS, float3(0, 0, 1), saturate(wd * 1.2)));
    float3 nT = normalize(nBase + float3(lean.x, -lean.y, 0.0));
    nT = normalize(lerp(nT, float3(rip.x, -rip.y, 1.0), pud));
    OutNormal = nT;

    // ---- smoothness (HDRP perceptual = 1 - roughness): dry dirt matte, damp a little glossy, puddles a mirror
    float rough = lerp(1.0 - Smoothness, trough, wd);
    rough = lerp(rough, lerp(rough, 0.45, _RoadParams3.x), wetd);
    float pud_r = lerp(0.075, 0.22, smoothstep(0.02, 0.25, gpx));
    rough = lerp(rough, pud_r, pud);
    // specular AA: the relief's lean changing across the pixel widens the highlight instead of sparkling
    float2 dl = abs(ddx(lean)) + abs(ddy(lean));
    float nvar = 0.25 * dot(dl, dl) * _RoadParams3.z;
    float rg2 = rough * rough;
    rough = sqrt(sqrt(saturate(rg2 * rg2 + min(2.0 * nvar, 0.18))));
    OutSmooth = 1.0 - rough;
    // AO: the relief's hollows (grooves, prints, between stones) hold light a little less
    float cav = saturate(-hh * 18.0) * 0.5 + (1.0 - rk.a) * stn * 0.4;
    OutAO = lerp(Occlusion, 1.0, wd) * (1.0 - _RoadParams3.y * saturate(cav) * wd);
    OutColor = col;

    if (_RoadParams2.w > 0.5)
    {
        if (_RoadParams2.w < 1.5) OutColor = float3(m_driven, m_loose, max(m_puddle, m_wet * 0.4)) * wd + m_tracks * 0.5 + float3(m_skid, m_skid, 0) + float3(m_stray, 0, m_stray) * wd + float3(0, m_play, m_play) * wd;
        else if (_RoadParams2.w < 2.5) OutColor = float3(wd, t, tf3.r);
        else if (_RoadParams2.w < 3.5) OutColor = dirtc;                         // 3: the dirt colour
        else if (_RoadParams2.w < 4.5) OutColor = srel * 0.5;                    // 4: the scans' multiplier (0.5 = x1)
        else if (_RoadParams2.w < 5.5) OutColor = float3(tcolk, drift, stn) * 0.5; // 5: marks, drift, stones
        else if (_RoadParams2.w < 6.5) OutColor = landc;                         // 6: the land under it
        else OutColor = float3(dbgSt, dbgLw, dbgFace);                           // 7: shoulder stones, forest litter, bank face
        OutSmooth = 0.0;
    }
#endif
}

// ==== ruts + tyre prints (RutView / RutField; Godot shaders/ruts.gdshaderinc), everywhere near the rider, on the trail
// and off it. A toroidal window round the rider (5 cm texels): _RutA = (depth m (+ dug, - lip), signed distance to the
// prints' edge (m, < 0 inside, 9 = none), strength, blood), _RutB = (skid smear, cos 2a * 0.5 + 0.5, sin 2a * 0.5 + 0.5).
// _RutWin = (x0, z0 (Godot), size m, on), _RutCtr = (rider x, z (Godot), fade starts, fade ends).
TEXTURE2D(_RutA); TEXTURE2D(_RutB);
TEXTURE2D(_RutTread); SAMPLER(sampler_RutTread);
float4 _RutWin;
float4 _RutCtr;

// a true bilinear blend of four texels, toroidal (the prints' edge is a signed distance field: the hardware's filtering
// drew it as a staircase of cells in Godot)
float4 rut_load(TEXTURE2D(t), float2 xz)
{
    uint w, h;
    t.GetDimensions(w, h);
    int n = (int)w;
    float2 q = xz / (_RutWin.z / (float)n) - 0.5;
    int2 i = (int2)floor(q);
    float2 f = q - (float2)i;
    int2 i0 = ((i % n) + n) % n, i1 = (((i + 1) % n) + n) % n;
    float4 a = LOAD_TEXTURE2D(t, i0), b = LOAD_TEXTURE2D(t, int2(i1.x, i0.y));
    float4 c = LOAD_TEXTURE2D(t, int2(i0.x, i1.y)), d = LOAD_TEXTURE2D(t, i1);
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float rut_depth(float2 xz) { return rut_load(_RutA, xz).r; }

float rut_vnoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = rd_hash2(i).x, b = rd_hash2(i + float2(1, 0)).x, c = rd_hash2(i + float2(0, 1)).x, d = rd_hash2(i + float2(1, 1)).x;
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// the prints at a point: x = how much of the ground is print (0..1), y = tread depth 0..1 (the knobs' dimples, their
// average where a pixel is too big for them), z = the lip of pushed-out soil, w = blood. px = the pixel's size on the
// ground (m). kslope = the knob rows' surface slope (Godot x / z)
float4 rut_prints(float2 xz, float px, out float2 kslope)
{
    kslope = 0;
    float4 o = float4(0, 0.35, 0, 0);
    float4 s = rut_load(_RutA, xz);
    float e = s.g;
    if (e < 0.5 * px && s.b > 0.001)
    {
        float4 t = rut_load(_RutB, xz);
        float au = saturate(1.0 + e / 0.045);              // across the print: 0 middle .. 1 its edge
        float smear = smoothstep(0.02, 0.25, t.r);          // any hint of a skid wipes the knobs out
        float2 c = t.gb * 2.0 - 1.0;
        float a = 0.5 * atan2(c.y, c.x);
        float2 dir = float2(cos(a), sin(a));
        float v = dot(xz, dir);                             // metres along (either sign: the pattern is symmetric)
        float va = abs(v);
        float band = 1.0 - smoothstep(-0.03 - 0.5 * px, 0.5 * px, e);
        float lip = smoothstep(-0.03, -0.012, e) * (1.0 - smoothstep(-0.008, 0.004 + px, e));
        const float ROW = 0.024;
        float2 tuv = float2(au, v / (2.0 * ROW));
        float2 tgx = float2(px / 0.045, 0.0), tgy = float2(0.0, px / (2.0 * ROW));
        float h = SAMPLE_TEXTURE2D_GRAD(_RutTread, sampler_RutTread, tuv, tgx, tgy).r;
        float dv = max(px, 0.002);
        float h1 = SAMPLE_TEXTURE2D_GRAD(_RutTread, sampler_RutTread, tuv + float2(0.0, dv / (2.0 * ROW)), tgx, tgy).r;
        float h0 = SAMPLE_TEXTURE2D_GRAD(_RutTread, sampler_RutTread, tuv - float2(0.0, dv / (2.0 * ROW)), tgx, tgy).r;
        kslope = dir * (-(h1 - h0) / (2.0 * dv) * 0.004 * 3.0) * (1.0 - smear);   // 4 mm dimples, x3 to read
        h = lerp(h, 0.3, smear);                            // a skid: a plain pressed band
        float nv = 0.6 * rut_vnoise(float2(va * 1.3 + 57.0, au * 1.1 + 7.0)) + 0.4 * rut_vnoise(float2(va * 6.0, au * 4.0 + 23.0));
        float cover = s.b * band * (0.6 + 0.2 * h) * lerp(lerp(0.65, 1.15, nv), 1.05, smear);
        o = float4(cover, h, lip * s.b * (1.0 + smear), s.a);
        kslope *= min(o.x * 1.5, 1.0);
    }
    return o;
}

// col / nT (tangent space: T = Unity +x, B = Unity +z = Godot -z) / smoothness with the grooves and prints. p = Godot xz,
// PosRWS = camera-relative world position (Unity), gpx = the pixel's size on the ground (m)
void rd_ruts(float2 p, float3 PosRWS, float gpx, inout float3 col, inout float3 nT, inout float smooth)
{
    if (_RutWin.w < 0.5) return;
    float fn = 1.0 - smoothstep(_RutCtr.z, _RutCtr.w, distance(p, _RutCtr.xy));
    float2 w = (p - _RutWin.xy) / _RutWin.z;
    if (fn <= 0.0 || w.x <= 0.0 || w.y <= 0.0 || w.x >= 1.0 || w.y >= 1.0) return;
    // parallax: the groove is that much lower, so the view ray meets its floor further on (three steps; only up close,
    // where a pixel is smaller than ~3 cm; never more than 12 cm)
    float3 r = normalize(PosRWS);
    r = float3(r.x, r.y, -r.z);                          // (camera -> pixel, Godot axes)
    float down = max(-r.y, 0.2);
    float pk = (1.0 - smoothstep(0.008, 0.03, gpx)) * fn;
    float2 q = p;
    if (pk > 0.0)
    {
        [unroll] for (int k = 0; k < 3; k++)
        {
            float d0 = max(rut_depth(q), 0.0);
            float2 off = r.xz * (d0 / down) * pk;
            float lo = length(off);
            if (lo > 0.12) off *= 0.12 / lo;
            q = p + off;
        }
    }
    float d = rut_depth(q);
    // the groove's walls: the normal leans with the depth's slope (height = -depth), scaled up a little to read
    const float E = 0.03;
    float gx = rut_depth(q + float2(E, 0)) - rut_depth(q - float2(E, 0));
    float gz = rut_depth(q + float2(0, E)) - rut_depth(q - float2(0, E));
    float2 lean = float2(gx, gz) / (2.0 * E) * 1.6 * fn;
    // a groove's bottom is packed / damp (darker), the lip of pushed-up loose dirt a little lighter
    float g = smoothstep(0.003, 0.06, d) * fn, lipd = smoothstep(0.001, 0.012, -d) * fn;
    col *= (1.0 - 0.16 * g) * (1.0 + 0.10 * lipd);
    // the tread: pressed soil darker, the knobs' dimples darker still, the lip lighter, blood red
    float2 ks;
    float4 pr = rut_prints(q, gpx, ks);
    pr.x *= fn; pr.z *= fn;
    float3 pc = col * (0.62 - 0.2 * pr.y) + col * 0.1 * pr.z;
    pc = lerp(pc, float3(0.32, 0.012, 0.01), pr.w * 0.9);
    col = lerp(col, pc, saturate(pr.x));
    lean -= ks * fn;
    nT = normalize(nT + float3(lean.x, -lean.y, 0.0));
    // a groove holds a little damp: its bottom a touch less matte
    smooth = lerp(smooth, max(smooth, 0.3), g * 0.5);
}

void RunoutRoad_float(float3 BaseColor, float3 NormalTS, float Smoothness, float Occlusion, float LandHeight, float3 PosAbs, float3 PosRWS, float3 NormalWS, float2 UV,
                      out float3 OutColor, out float3 OutNormal, out float OutSmooth, out float OutAO)
{
    RunoutRoadBase(BaseColor, NormalTS, Smoothness, Occlusion, LandHeight, PosAbs, PosRWS, NormalWS, UV, OutColor, OutNormal, OutSmooth, OutAO);
#ifndef SHADERGRAPH_PREVIEW
    float2 p = float2(PosAbs.x + _RoadOrigin.x, _RoadOrigin.y - PosAbs.z);
    float2 pdx = ddx(p), pdy = ddy(p);
    float gpx = length(abs(pdx) + abs(pdy));
    if (_RoadParams2.w < 0.5) rd_ruts(p, PosRWS, gpx, OutColor, OutNormal, OutSmooth);
#endif
}

#endif
