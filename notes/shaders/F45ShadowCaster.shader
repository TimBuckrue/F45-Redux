// Friendly 45 Range: shadow-map caster for the level's own renderers (DESIGN.md 3.0, "Shadows: the shader bundle").
// Drawn by the plugin with CommandBuffer.DrawRenderer(renderer, this material, submesh, 0) into its own depth target,
// once per cascade, with _F45LightVP set to the cascade's light view-projection (orthographic, along the sun).
// Alpha-tested foliage passes its base map and cut-off through a MaterialPropertyBlock (_BaseMap, _BaseMap_ST,
// _BaseColor, _Cutoff) and the keyword F45_ALPHATEST. Bias as H3VR's sun: depth bias 0.05, normal bias 0.02
// (Unity 5.6 units, scaled by the cascade's texel size in the plugin: _F45Bias = (depth, normal) in world meters).
Shader "Hidden/Friendly45/ShadowCaster"
{
    Properties
    {
        _BaseMap ("Base", 2D) = "white" {}
        _BaseColor ("Color", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Float) = 0.5
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "F45ShadowCaster"
            ZWrite On ZTest LEqual Cull Off ColorMask 0
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ F45_ALPHATEST
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4x4 _F45LightVP;
            float3 _F45LightDir;          // toward the light
            float2 _F45Bias;              // world meters: x along the light, y along the normal
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST; half4 _BaseColor; half _Cutoff;
            CBUFFER_END

            struct A { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; };
            struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            V vert(A a)
            {
                V o;
                float3 w = TransformObjectToWorld(a.pos.xyz);
                float3 n = TransformObjectToWorldNormal(a.nrm);
                float ndl = saturate(dot(n, _F45LightDir));
                w += _F45LightDir * _F45Bias.x - n * _F45Bias.y * sqrt(1 - ndl * ndl);
                o.pos = mul(_F45LightVP, float4(w, 1));
                #if UNITY_REVERSED_Z
                    o.pos.z = min(o.pos.z, o.pos.w * UNITY_NEAR_CLIP_VALUE);
                #else
                    o.pos.z = max(o.pos.z, o.pos.w * UNITY_NEAR_CLIP_VALUE);
                #endif
                o.uv = a.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            half4 frag(V i) : SV_Target
            {
                #ifdef F45_ALPHATEST
                    clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a * _BaseColor.a - _Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }
    }
}
