// Friendly 45 Range: screen-space sun shadows composited over the opaque image (DESIGN.md 3.0).
// Footlong Standard has no shadow-receiving variant, so the shadow is applied after the opaque pass: for each pixel the
// world position comes from the camera depth texture, its normal from the position's screen derivatives, the sun
// visibility from the plugin's cascaded shadow map (Unity 5.6's soft-shadow PCF: 3x3 bilinear taps), and the opaque
// color is multiplied by (A + S * NdotL * vis) / (A + S * NdotL): ambient A (the level's SH along the normal) and sun S
// (the main light) as the shader lit it, so shadowed surfaces keep exactly their ambient term and back faces are
// untouched. Shadow strength 1 (H3VR's sun). Faded out over the last 20 % of the shadow distance, and by fog.
// Drawn as a full-screen triangle after the opaques (before the skybox and transparents), Blend DstColor Zero.
Shader "Hidden/Friendly45/ShadowResolve"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "F45ShadowResolve"
            ZWrite Off ZTest Always Cull Off
            Blend DstColor Zero
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma multi_compile_local _ F45_CASCADES2 F45_CASCADES4
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_SHADOW(_F45ShadowMap); SAMPLER_CMP(sampler_F45ShadowMap);
            float4x4 _F45WorldToShadow[4];     // per cascade, into the atlas tile ([0,1] uv, depth)
            float4 _F45CascadeSpheres[4];      // xyz center, w radius squared (Unity's split spheres)
            float4 _F45ShadowParams;           // x 1/atlas size, y shadow distance, z fade start (0.8 x distance), w strength
            float4 _F45SunColor;               // rgb main light color x intensity
            float3 _F45SunDir;                 // toward the sun

            int Cascade(float3 w)
            {
                #if defined(F45_CASCADES4)
                    float4 d;
                    d.x = dot(w - _F45CascadeSpheres[0].xyz, w - _F45CascadeSpheres[0].xyz) < _F45CascadeSpheres[0].w;
                    d.y = dot(w - _F45CascadeSpheres[1].xyz, w - _F45CascadeSpheres[1].xyz) < _F45CascadeSpheres[1].w;
                    d.z = dot(w - _F45CascadeSpheres[2].xyz, w - _F45CascadeSpheres[2].xyz) < _F45CascadeSpheres[2].w;
                    d.w = dot(w - _F45CascadeSpheres[3].xyz, w - _F45CascadeSpheres[3].xyz) < _F45CascadeSpheres[3].w;
                    return d.x ? 0 : d.y ? 1 : d.z ? 2 : d.w ? 3 : 4;
                #elif defined(F45_CASCADES2)
                    if (dot(w - _F45CascadeSpheres[0].xyz, w - _F45CascadeSpheres[0].xyz) < _F45CascadeSpheres[0].w) return 0;
                    if (dot(w - _F45CascadeSpheres[1].xyz, w - _F45CascadeSpheres[1].xyz) < _F45CascadeSpheres[1].w) return 1;
                    return 4;
                #else
                    return dot(w - _F45CascadeSpheres[0].xyz, w - _F45CascadeSpheres[0].xyz) < _F45CascadeSpheres[0].w ? 0 : 4;
                #endif
            }

            half Visibility(float3 w)
            {
                int c = Cascade(w);
                if (c > 3) return 1;
                float4 s = mul(_F45WorldToShadow[c], float4(w, 1));
                float t = _F45ShadowParams.x;
                half v = 0;
                [unroll] for (int y = -1; y <= 1; y++)
                    [unroll] for (int x = -1; x <= 1; x++)
                        v += SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(x, y) * t, s.z));
                return v / 9;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float raw = SampleSceneDepth(i.texcoord);
                #if UNITY_REVERSED_Z
                    if (raw <= 0) return 1;
                #else
                    if (raw >= 1) return 1;
                #endif
                float3 w = ComputeWorldSpacePosition(i.texcoord, raw, UNITY_MATRIX_I_VP);
                float3 n = normalize(cross(ddy(w), ddx(w)));
                if (dot(n, _WorldSpaceCameraPos - w) < 0) n = -n;
                half ndl = saturate(dot(n, _F45SunDir));
                if (ndl <= 0) return 1;
                float dist = length(w - _WorldSpaceCameraPos);
                half fade = saturate((dist - _F45ShadowParams.z) / max(1e-3, _F45ShadowParams.y - _F45ShadowParams.z));
                half vis = lerp(1, Visibility(w), _F45ShadowParams.w * (1 - fade));
                half3 amb = max(SampleSH(n), 1e-4);
                half3 sun = _F45SunColor.rgb * ndl;
                half3 f = (amb + sun * vis) / (amb + sun);
                // fog: what the fog hides is not darkened (unity_FogParams as URP sets it for exp2)
                float fogF = exp2(-(unity_FogParams.x * dist) * (unity_FogParams.x * dist));
                return half4(lerp(1, f, saturate(fogF)), 1);
            }
            ENDHLSL
        }
    }
}
