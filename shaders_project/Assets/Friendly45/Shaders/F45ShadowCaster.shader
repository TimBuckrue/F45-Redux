// Friendly 45 Range: writes the sun's cascaded shadow map (notes\DESIGN.md 3.1, "Shadows").
// The game's shaders have no ShadowCaster pass, so the plugin draws every opaque renderer the sun can see (the level,
// props, items, hands, Sosigs) with this shader as DrawingSettings.overrideShader: Unity keeps each renderer's own
// material properties, so alpha-tested foliage and the ground's cut-out layers clip with their own base map, color, and
// cut-off (Footlong Standard's _BaseMap, _BaseColor, _Cutoff, and _AlphaClip, which is 1 on alpha-tested materials).
// The properties are deliberately not in a UnityPerMaterial buffer, so each draw reads them from its own material.
// Per cascade the plugin sets _F45LightVP (the cascade's orthographic view-projection, already in the GPU's convention)
// and _F45Bias (world meters: x along the light, y along the normal), as Unity's built-in pipeline applies H3VR's bias:
// the caster moves away from the sun by the depth bias and inward along its normal by the normal bias times the sine of
// the angle between the normal and the sun. Casters in front of the cascade's near plane are flattened onto it.
Shader "Hidden/Friendly45/ShadowCaster"
{
    Properties
    {
        _BaseMap ("Base", 2D) = "white" {}
        _BaseColor ("Color", Color) = (1, 1, 1, 1)
        _Cutoff ("Cut-off", Float) = 0.5
        _AlphaClip ("Alpha clip", Float) = 0
    }
    SubShader
    {
        // no RenderPipeline tag: the subshader is valid in the build editor (no pipeline asset) and in the game's URP
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Name "F45ShadowCaster"
            // no LightMode tag: an unknown LightMode makes this an "SRP pass", and with no pipeline asset in the build
            // project Shader Graph's built-in-pipeline stripper removes every variant of such passes (round 1: the
            // bundle held the caster with 0 programs, so it was unsupported). The plugin selects this pass by index.
            ZWrite On
            ZTest LEqual
            Cull Off
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4x4 _F45LightVP;
            float4 _F45LightDir;    // xyz: toward the sun
            float4 _F45Bias;        // x: depth bias, y: normal bias (world meters for this cascade)

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _Cutoff;
            half _AlphaClip;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes a)
            {
                Varyings o;
                float3 w = TransformObjectToWorld(a.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(a.normalOS);
                float3 l = _F45LightDir.xyz;
                float cosNL = saturate(dot(n, l));
                float sinNL = sqrt(saturate(1.0 - cosNL * cosNL));
                w -= l * _F45Bias.x;
                w -= n * (_F45Bias.y * sinNL);
                float4 p = mul(_F45LightVP, float4(w, 1.0));
                #if UNITY_REVERSED_Z
                    p.z = min(p.z, p.w * UNITY_NEAR_CLIP_VALUE);
                #else
                    p.z = max(p.z, p.w * UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = p;
                o.uv = a.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                [branch] if (_AlphaClip > 0.5)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a * _BaseColor.a;
                    clip(a - _Cutoff);
                }
                return 0;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
