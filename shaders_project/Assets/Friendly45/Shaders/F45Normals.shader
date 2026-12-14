// Friendly 45 Range: the foliage's own normals for the shadow resolve (notes\DESIGN.md 3.7).
// The resolve rebuilds a surface's normal from the depth buffer; on the trees' needle cards and leaf clusters that normal
// is noise (thin, two-sided, overlapping cards), and where it faced away from the sun the resolve left a pixel in the
// sun's shadow at full brightness (half of the shadowed needle pixels in 3.6). The game lights those cards with their
// mesh normals (the fir models' normals point out of the crown, mostly toward the sky; the game's Shader Graph Lit does
// not flip them on back faces). The plugin draws the renderers it tagged as foliage once more with this shader as
// DrawingSettings.overrideShader, so each keeps its own material (alpha-tested with its own base map, color, and
// cut-off, as the shadow caster does), into a target of its own with a depth buffer of its own: rgb the world-space
// mesh normal as the game shades with it (not turned toward the eye), a the fragment's eye depth. The resolve takes that
// normal where the stored depth matches the camera's depth at the pixel (the foliage is what the camera sees there).
Shader "Hidden/Friendly45/Normals"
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
        // no RenderPipeline or LightMode tag, as the shadow caster (Shader Graph's built-in-pipeline stripper)
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Name "F45Normals"
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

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
                float3 normalWS : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
            };

            Varyings Vert(Attributes a)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(a.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(a.normalOS);
                o.uv = a.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                [branch] if (_AlphaClip > 0.5)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a * _BaseColor.a;
                    clip(a - _Cutoff);
                }
                float3 n = normalize(i.normalWS);
                float eyeDepth = -TransformWorldToView(i.positionWS).z;
                return float4(n, eyeDepth);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
