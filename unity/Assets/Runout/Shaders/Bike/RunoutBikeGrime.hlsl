// Every bike part's material with its dust and mud (RunoutBikeGrime.shadergraph = HDRP Lit (clear coat, object-space
// normal) + this Custom Function, built by Tools/build_bike_grime_graph.py). Godot did this as a see-through second pass
// over the lit paint (grime_mud.gdshader); here the grime goes into the part's own surface: colour, normal, smoothness,
// metal and the clear coat, so mud kills the lacquer, dust mattes it and wet mud is glossy, all lit, shadowed and
// reflected as one surface, one draw. The part's own look is its HDRP/Lit material's, copied in by BikeGrime.cs as
// per-material values (_G*): base colour, colour / mask / normal maps triplanar in the part's space (as RideLook.cs sets
// them up), metal / smoothness remaps, clear coat; _GStick says how readily mud / dust stay on it (chrome less, tyres more).
// Where dirt can gather is baked into the vertex colours (Game/Bike/BikeGrimeBake.cs): r spray off the tyres, g crevice,
// b low / underside / forward, a sharp edge. How much there is comes from Game/Bike/BikeGrime.cs (globals, below).
// Same rules as Godot: dust first, mud only once dusty or wet, the mud dries layer by layer (what was laid before
// _RunoutGrime.z is a pale cracked crust, what came since is fresh, dark and glossy), colours from the ground ridden on.
#ifndef RUNOUT_BIKE_GRIME_INCLUDED
#define RUNOUT_BIKE_GRIME_INCLUDED

float4 _RunoutGrime;          // x dust 0..1, y mud 0..1, z the mud level that has dried, w wet 0..1
float4 _RunoutGrimeCol;       // rgb linear: the ground now (dust; fresh mud = x0.68), a = sand (paler, lumpier mud)
float4 _RunoutGrimeColOld;    // rgb linear: the mud as it was laid (the dried layer), a = flaked off (0..1)
float4 _RunoutGrimeView;      // x view (0 look, 1 masks r spray g crevice b low, 2 edges), z wet scan tile m, w dry scan tile m
// per material (BikeGrime.cs, from the part's HDRP/Lit material): graph properties, declared by the graph (UnityPerMaterial):
//   _GBase   rgb linear base colour, a = clear coat mask
//   _GRemap  metal min, max, smoothness min, max (over the mask map's R / A)
//   _GTile   x tiles per metre, y normal map strength (0 = none), z 1 = has a colour map
//   _GStick  x mud sticks, y dust sticks, z 1 = rubber (tyres: mud packs into the tread)
//   _GColorMap, _GMaskMap (R metal, A smoothness), _GNormalMap (tangent space, RG or AG)
TEXTURE2D(_RunoutMudWet);      // Poly Haven brown_mud_03: RG normal, B height, A brightness / mean x 0.5
TEXTURE2D(_RunoutMudDry);      // Poly Haven mud_cracked_dry_03, same packing
SAMPLER(sampler_RunoutMudWet);

float rbg_hash(float3 p)
{
    p = frac(p * 0.3183099 + float3(0.71, 0.113, 0.419));
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float rbg_noise(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(rbg_hash(i), rbg_hash(i + float3(1, 0, 0)), f.x);
    float b = lerp(rbg_hash(i + float3(0, 1, 0)), rbg_hash(i + float3(1, 1, 0)), f.x);
    float c = lerp(rbg_hash(i + float3(0, 0, 1)), rbg_hash(i + float3(1, 0, 1)), f.x);
    float d = lerp(rbg_hash(i + float3(0, 1, 1)), rbg_hash(i + float3(1, 1, 1)), f.x);
    return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
}

// fbm whose octaves fade to their average once a cell is under ~3 px (no shimmer; Godot gr_oct)
float rbg_fbm(float3 p, float freq, float px)
{
    float s = 0.0, w = 0.0, a = 0.5;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float keep = 1.0 - smoothstep(0.15, 0.35, px * freq);
        s += a * lerp(0.5, rbg_noise(p * freq), keep);
        w += a; freq *= 2.07; a *= 0.5;
        p += float3(3.1, 1.7, 5.3);
    }
    return s / w;
}

// a normal map's xy as imported (RG, or AG for DXT5nm: Unity's UnpackNormalmapRGorAG), scaled
float2 rbg_unpack(float4 pk, float scale)
{
    pk.x *= pk.w;
    return (pk.xy * 2.0 - 1.0) * scale;
}

float3 rbg_tri_w(float3 n)
{
    float3 w = pow(abs(n), 4.0);
    return w / max(w.x + w.y + w.z, 1e-5);
}

float4 rbg_tri(TEXTURE2D_PARAM(tex, smp), float3 p, float3 w, float tile)
{
    float4 c = 0;
    if (w.x > 0.02) c += w.x * SAMPLE_TEXTURE2D(tex, smp, p.zy / tile);
    if (w.y > 0.02) c += w.y * SAMPLE_TEXTURE2D(tex, smp, p.xz / tile);
    if (w.z > 0.02) c += w.z * SAMPLE_TEXTURE2D(tex, smp, p.xy / tile);
    return c;
}

// a packed scan's normal (RG) turned into an object-space bend of n (each plane's own axes, blended)
float3 rbg_tri_bend(TEXTURE2D_PARAM(tex, smp), float3 p, float3 n, float3 w, float tile)
{
    float3 o = 0;
    if (w.x > 0.02) { float2 t = SAMPLE_TEXTURE2D(tex, smp, p.zy / tile).rg * 2.0 - 1.0; o += w.x * float3(0.0, t.y, t.x); }
    if (w.y > 0.02) { float2 t = SAMPLE_TEXTURE2D(tex, smp, p.xz / tile).rg * 2.0 - 1.0; o += w.y * float3(t.x, 0.0, t.y); }
    if (w.z > 0.02) { float2 t = SAMPLE_TEXTURE2D(tex, smp, p.xy / tile).rg * 2.0 - 1.0; o += w.z * float3(t.x, t.y, 0.0); }
    return o - n * dot(o, n);   // only across the surface
}

void RunoutBikeGrime_float(float3 Pos, float3 Nrm, float4 VC, out float3 BaseColor, out float3 NormalOS, out float Smoothness,
                           out float Metallic, out float CoatMask)
{
    float3 n = normalize(Nrm);
    float px = max(length(fwidth(Pos)), 1e-5);    // m per pixel here
    float3 tw = rbg_tri_w(n);

    // ---- the part itself: its HDRP/Lit look (Editor/RideLook.cs), triplanar in its own space ----
    float tileM = 1.0 / max(_GTile.x, 0.01);
    float4 mk = rbg_tri(TEXTURE2D_ARGS(_GMaskMap, sampler_RunoutMudWet), Pos, tw, tileM);
    float3 col = _GBase.rgb;
    if (_GTile.z > 0.5) col *= rbg_tri(TEXTURE2D_ARGS(_GColorMap, sampler_RunoutMudWet), Pos, tw, tileM).rgb;
    float metal = lerp(_GRemap.x, _GRemap.y, mk.r);
    float smooth = lerp(_GRemap.z, _GRemap.w, mk.a);
    float coat = _GBase.a;
    float3 nOut = n;
    if (_GTile.y > 0.001)
    {
        float3 o = 0;
        if (tw.x > 0.02) { float2 t = rbg_unpack(SAMPLE_TEXTURE2D(_GNormalMap, sampler_RunoutMudWet, Pos.zy / tileM), _GTile.y); o += tw.x * float3(0.0, t.y, t.x); }
        if (tw.y > 0.02) { float2 t = rbg_unpack(SAMPLE_TEXTURE2D(_GNormalMap, sampler_RunoutMudWet, Pos.xz / tileM), _GTile.y); o += tw.y * float3(t.x, 0.0, t.y); }
        if (tw.z > 0.02) { float2 t = rbg_unpack(SAMPLE_TEXTURE2D(_GNormalMap, sampler_RunoutMudWet, Pos.xy / tileM), _GTile.y); o += tw.z * float3(t.x, t.y, 0.0); }
        nOut = normalize(n + (o - n * dot(o, n)));
    }

    float spray = VC.r, crev = VC.g, low = VC.b, edge = VC.a;
    float dust = _RunoutGrime.x * _GStick.y, mud = saturate(_RunoutGrime.y * _GStick.x);
    float mudOld = min(saturate(_RunoutGrime.z * _GStick.x), mud), wet = _RunoutGrime.w;

    if (_RunoutGrimeView.x > 0.5)
    {
        BaseColor = _RunoutGrimeView.x < 1.5 ? VC.rgb : VC.aaa;
        NormalOS = n; Smoothness = 0.2; Metallic = 0.0; CoatMask = 0.0;
        return;
    }

    // ---- dust: a film of the ground's colour, on top faces and low down, patchy, worn off the edges ----
    if (dust > 0.001)
    {
        float up = saturate(n.y);
        // a film everywhere once dusty (it settles on everything at speed), thickest on top faces, low down, in crevices
        float where = saturate(0.3 + 0.35 * up + 0.45 * low + 0.3 * crev + 0.25 * spray) * (1.0 - 0.6 * edge);
        float patch = rbg_fbm(Pos, 5.0, px);
        float d = smoothstep(0.15, 0.7, where + (patch - 0.5) * 0.6 - (1.0 - dust) * 0.7);
        d *= saturate(dust * 1.6) * 0.7;
        d *= 1.0 - 0.8 * wet;                          // a wet bike collects no dust
        float3 dc = _RunoutGrimeCol.rgb * 0.74;
        col = lerp(col, dc, d);
        smooth = lerp(smooth, 0.28, d);
        metal *= 1.0 - d;
        coat *= 1.0 - d * 1.3;
    }

    // ---- mud: splotches where the spray reaches and in the crevices, in two layers (dried crust, fresh) ----
    if (mud > 0.001)
    {
        float expose = saturate(spray * 1.05 + crev * 0.4 + low * 0.35);
        // tyres: mud packs into the tread first (the knob gaps are the crevices: the short rays hit the next knob),
        // the knob tops roll clean until it's deep
        if (_GStick.z > 0.5) expose = saturate(crev * 1.15 + spray * 0.2 - 0.1);
        float3 wp = Pos + (rbg_noise(Pos * 3.0) - 0.5) * 0.06;          // warped: no blobby grid
        float blobs = rbg_fbm(wp, 7.0, px);
        float4 ws = rbg_tri(TEXTURE2D_ARGS(_RunoutMudWet, sampler_RunoutMudWet), Pos, tw, _RunoutGrimeView.z);
        float field = expose * 0.78 + blobs * 0.42 + (ws.b - 0.5) * 0.25 - 0.2;
        // flung droplets where the spray hits: small round flecks ahead of the splotches (they read as spray, not paint wear)
        float3 dp = Pos * 70.0;
        float3 dc = floor(dp), df = frac(dp) - 0.5;
        float dr = rbg_hash(dc + 11.0);
        float dsz = lerp(0.18, 0.42, rbg_hash(dc + 23.0));
        float3 doff = (float3(rbg_hash(dc + 3.0), rbg_hash(dc + 5.0), rbg_hash(dc + 7.0)) - 0.5) * (1.0 - dsz * 2.0);
        float drop = 1.0 - smoothstep(dsz - 0.06 - px * 70.0, dsz + px * 70.0, length(df - doff));
        drop *= step(1.0 - saturate(spray * mud * 1.6), dr) * (1.0 - smoothstep(0.012, 0.03, px));
        field = max(field, drop * (1.15 - mud * 1.05 + 0.1));
        float aa = 0.04 + px * 3.0;                                       // splotch edge (antialiased)
        float tNew = 1.0 - mud * 1.05, tOld = 1.0 - mudOld * 1.05;
        float cNew = smoothstep(tNew, tNew + aa, field);
        float cOld = mudOld > 0.001 ? smoothstep(tOld, tOld + aa, field) : 0.0;
        float thick = saturate((field - tNew) * 3.0);

        // the dried crust: pale, matte, cracked into plates (the dry scan), flaked plates gone along the cracks
        float4 ds = rbg_tri(TEXTURE2D_ARGS(_RunoutMudDry, sampler_RunoutMudWet), Pos, tw, _RunoutGrimeView.w);
        float crack = 1.0 - smoothstep(0.25, 0.45, ds.b);
        float flaked = step(1.0 - _RunoutGrimeColOld.a, rbg_noise(Pos * 38.0 + 7.0));
        float crust = cOld * (1.0 - flaked);
        // dried mud is about the dry ground's own colour, a touch duller, darker in the cracks
        float3 oldC = _RunoutGrimeColOld.rgb;
        float lum = dot(oldC, float3(0.3, 0.59, 0.11));
        oldC = lerp(oldC, lum.xxx, 0.12) * 0.7 * lerp(0.9, 1.1, ds.a * 0.5) * lerp(1.0, 0.5, crack);
        // the fresh layer: the ground's colour pressed darker, darker in the thick middles, its scan's detail
        float fresh = saturate(cNew - cOld);
        // wet mud: soil soaked dark (about half the dry ground's brightness), darker still in the thick middles
        float3 newC = _RunoutGrimeCol.rgb * lerp(0.45, 0.62, _RunoutGrimeCol.a) * lerp(1.0, 0.72, thick) * lerp(0.85, 1.15, ws.a * 0.5);
        // a stain where crust flaked off
        col = lerp(col, _RunoutGrimeColOld.rgb * 0.8, cOld * flaked * 0.35);

        col = lerp(col, oldC, crust);
        smooth = lerp(smooth, 0.12, crust);
        col = lerp(col, newC, fresh);
        smooth = lerp(smooth, lerp(0.42, 0.7, wet) * lerp(0.8, 1.0, 1.0 - ws.b), fresh);
        float m = saturate(crust + fresh);
        metal *= 1.0 - m;
        coat *= 1.0 - m;

        float relief = (fresh * (0.55 + 0.45 * thick) + crust * 0.7) * (1.0 - smoothstep(0.004, 0.012, px));
        float3 bendW = rbg_tri_bend(TEXTURE2D_ARGS(_RunoutMudWet, sampler_RunoutMudWet), Pos, n, tw, _RunoutGrimeView.z);
        float3 bendD = rbg_tri_bend(TEXTURE2D_ARGS(_RunoutMudDry, sampler_RunoutMudWet), Pos, n, tw, _RunoutGrimeView.w);
        nOut = normalize(lerp(nOut, n, saturate(fresh + crust)) + (bendW * fresh + bendD * crust) * relief * 1.4);
    }

    // ---- wet: water darkens what it soaks and glosses everything ----
    if (wet > 0.001)
    {
        float soak = wet * saturate(0.35 + low * 0.65);
        col *= lerp(1.0, 0.72, soak * (1.0 - coat * 0.7));
        smooth = lerp(smooth, max(smooth, 0.86), soak);
    }

    BaseColor = col;
    NormalOS = nOut;
    Smoothness = saturate(smooth);
    Metallic = saturate(metal);
    CoatMask = saturate(coat);
}

#endif
