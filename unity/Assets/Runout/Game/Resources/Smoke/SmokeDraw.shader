// The dust's pixel passes, run by Game/Fx/SmokePass.cs (an HDRP custom pass, before post-processing):
//   0 EyeDepth: the scene's linear eye depth into a plain full-res texture (the march compute reads it)
//   1 Composite: the half-res dust (after the temporal pass) upsampled with depth-aware weights (no bleeding over the bike /
//     rider edges) and laid over the scene, premultiplied: dust + the scene showing through it. Port of smoke_comp.glsl.
//     Pre-exposed here (HDRP's colour buffer is), so the dust follows the camera's exposure like everything else.
Shader "Hidden/Runout/SmokeDraw"
{
    HLSLINCLUDE
    #pragma vertex Vert
    #pragma target 4.5
    #pragma only_renderers d3d11 playstation xboxone xboxseries vulkan metal switch
    #include "Packages/com.unity.render-pipelines.high-definition/Runtime/RenderPipeline/RenderPass/CustomPass/CustomPassCommon.hlsl"

    float4 _SmCamRight;   // xyz, w tan(half fov x)
    float4 _SmCamUp;      // xyz, w tan(half fov y)
    float4 _SmCamFwd;
    float4 _SmSizes;      // full w, h, half w, h
    float4 _SmFade;       // x: 1 - fade-out, y: brightness
    Texture2D<float4> _SmDust;
    Texture2D<float2> _SmDist;

    float3 SmRay(float2 uv)
    {
        float2 s = uv * 2.0 - 1.0;   // (pixel row 0 = the bottom of the screen)
        return normalize(_SmCamFwd.xyz + s.x * _SmCamRight.w * _SmCamRight.xyz + s.y * _SmCamUp.w * _SmCamUp.xyz);
    }

    float EyeDepthPass(Varyings v) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
        float d = LoadCameraDepth(v.positionCS.xy);
        return LinearEyeDepth(d, _ZBufferParams);
    }

    float4 CompositePass(Varyings v) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
        int2 fp = int2(v.positionCS.xy);
        int2 hs = int2(_SmSizes.zw);
        float2 uv = (float2(fp) + 0.5) / _SmSizes.xy;
        float z = LinearEyeDepth(LoadCameraDepth(v.positionCS.xy), _ZBufferParams) / max(dot(SmRay(uv), _SmCamFwd.xyz), 1e-3);
        float2 hpf = (float2(fp) + 0.5) * 0.5 - 0.5;
        int2 b = int2(floor(hpf));
        float2 f = hpf - float2(b);
        float4 acc = 0.0;
        float ws = 0.0;
        float4 best = 0.0;
        float bestd = 1e9;
        [unroll] for (int j = 0; j < 2; j++)
            [unroll] for (int i = 0; i < 2; i++)
            {
                int2 q = clamp(b + int2(i, j), 0, hs - 1);
                float zh = _SmDist[q].y;
                float4 dv = _SmDust[q];
                float bw = (i == 0 ? 1.0 - f.x : f.x) * (j == 0 ? 1.0 - f.y : f.y);
                float dz = abs(zh - z);
                float w = bw / (0.001 + dz / (0.04 + 0.02 * z));
                acc += dv * w; ws += w;
                if (dz < bestd) { bestd = dz; best = dv; }
            }
        float4 d = ws > 1e-4 ? acc / ws : best;
        d *= _SmFade.x;
        if (d.a < 0.002) discard;
        return float4(d.rgb * _SmFade.y * GetCurrentExposureMultiplier(), d.a);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }
        Pass
        {
            Name "EyeDepth"
            ZWrite Off ZTest Always Blend Off Cull Off
            HLSLPROGRAM
            #pragma fragment EyeDepthPass
            ENDHLSL
        }
        Pass
        {
            Name "Composite"
            ZWrite Off ZTest Always Cull Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma fragment CompositePass
            ENDHLSL
        }
    }
    Fallback Off
}
