// The wake on HDRP's water: a Water Decal material (what HDRP's "Water Decal" Shader Graph makes: passes named
// Deformation and Foam, each drawn as a full-screen triangle into the water's decal atlas over the decal's region).
// Written by hand because it only reads our wake texture (Runout/WaterWake, a torus in absolute world cells):
// Deformation = the wake's height (m, x the decal's amplitude), Foam = its foam as surface foam (in .y: HDRP reads .yz).
// The ShaderGraphTargetId tag is what HDRP checks in the editor for a valid water decal material.
Shader "Runout/WaterWakeDecal"
{
    Properties
    {
        [HideInInspector] _AffectDeformation("Affect Deformation", Float) = 1
        [HideInInspector] _AffectFoam("Affect Foam", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" "ShaderGraphTargetId" = "WaterDecalSubTarget" }
        ZTest Always ZWrite Off Cull Off Blend Off

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

        Texture2D _WakeTex;
        SamplerState sampler_linear_repeat;
        float4 _WakeMap;   // the decal region's corner (absolute Unity metres x, z), its size m, the torus span m
        float4 _WakeFade;  // the window's centre (absolute x, z), its half span m, foam gain

        struct V2F { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

        V2F Vert(uint id : SV_VertexID)
        {
            V2F o;
            o.pos = GetFullScreenTriangleVertexPosition(id, UNITY_RAW_FAR_CLIP_VALUE);
            o.uv = o.pos.xy * 0.5 + 0.5;
        #if UNITY_UV_STARTS_AT_TOP
            o.uv.y = 1.0 - o.uv.y;   // (HDRP's water decal template: _FlipY is 0)
        #endif
            return o;
        }

        // the wake where this texel of the region lies, faded out at the sim window's edge
        float4 Wake(float2 uv)
        {
            float2 p = _WakeMap.xy + uv * _WakeMap.z;
            float2 e = abs(p - _WakeFade.xy) / _WakeFade.z;
            float m = 1.0 - smoothstep(0.7, 0.93, max(e.x, e.y));
            return _WakeTex.SampleLevel(sampler_linear_repeat, p / _WakeMap.w, 0) * m;
        }
        ENDHLSL

        Pass
        {
            Name "Deformation"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V2F i) : SV_Target { return float4(Wake(i.uv).x, 0, 0, 0); }
            ENDHLSL
        }
        Pass
        {
            Name "Foam"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            // HDRP's foam pass reads the atlas texel's .yz as (surface foam, deep foam) per second of foam laid
            float4 Frag(V2F i) : SV_Target
            {
                float f = saturate(smoothstep(0.12, 0.6, Wake(i.uv).z * _WakeFade.w));
                return float4(0, f, 0, 0);
            }
            ENDHLSL
        }
    }
}
