// Friendly 45 Range: H3VR's color grading in H3VR's own order (notes\DESIGN.md 3.1, "Post-processing", round 2).
//
// H3VR grades in Post Processing Stack v2's HDR mode: on the scene's HDR values, before the ACES tonemapper,
// saturation and contrast in ACEScc (logarithmic, AP1 primaries) and white balance in ACEScg (linear AP1). H3VR2's URP
// grades in LDR mode, after its tonemapper, which lifts the blacks and drains color (measured offline: black goes to
// about 24/255, night saturation from 0.48 to 0.10). So in "H3VR" mode this pass runs just before URP's post-processing
// on the camera's HDR color, and URP is left only exposure, ACES, and bloom (its own grading values stay neutral).
// Contrast in log space commutes with exposure as e^k, so the plugin gives URP k x H3VR's exposure.
// All math is the ACES standard's (ACEScc encoding, AP1 luminance); the matrices come from the plugin.
Shader "Hidden/Friendly45/Grade"
{
    SubShader
    {
        // no RenderPipeline tag and no LightMode tag: see F45ShadowCaster.shader
        ZTest Always
        ZWrite Off
        Cull Off
        Blend Off

        Pass
        {
            Name "F45Grade"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4x4 _F45ToAP1;      // linear sRGB (Rec.709, D65) -> ACES AP1 (D60), with chromatic adaptation
            float4x4 _F45FromAP1;    // its inverse
            float4x4 _F45WhiteBal;   // H3VR's white balance as one 3 x 3 matrix acting on AP1 values
            float4 _F45GradeParams;  // x: saturation factor, y: contrast factor, z: AP1 luminance weights' r, w: g

            // ACEScc (ACES S-2014-003)
            float3 ToCc(float3 v)
            {
                float3 r;
                [unroll] for (int i = 0; i < 3; i++)
                {
                    float x = v[i];
                    r[i] = x <= 0.0 ? (-16.0 + 9.72) / 17.52
                         : x < 3.0517578e-5 ? (log2(1.5258789e-5 + x * 0.5) + 9.72) / 17.52
                         : (log2(x) + 9.72) / 17.52;
                }
                return r;
            }

            float3 FromCc(float3 c)
            {
                float3 r;
                [unroll] for (int i = 0; i < 3; i++)
                {
                    float x = c[i];
                    r[i] = x < (9.72 - 15.0) / 17.52 ? (exp2(x * 17.52 - 9.72) - 1.5258789e-5) * 2.0
                         : x < (log2(65504.0) + 9.72) / 17.52 ? exp2(x * 17.52 - 9.72) : 65504.0;
                }
                return r;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float4 src = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord.xy, 0);
                float3 ap1 = mul((float3x3)_F45ToAP1, src.rgb);
                float3 cc = ToCc(ap1);
                float3 lw = float3(_F45GradeParams.z, _F45GradeParams.w, 1.0 - _F45GradeParams.z - _F45GradeParams.w);
                float luma = dot(cc, lw);
                cc = luma + _F45GradeParams.x * (cc - luma);                       // saturation (log space)
                const float mid = 0.4135884;                                       // ACEScc of 0.18
                cc = (cc - mid) * _F45GradeParams.y + mid;                         // contrast (log space)
                float3 cg = FromCc(cc);
                cg = mul((float3x3)_F45WhiteBal, cg);                              // white balance (linear AP1)
                float3 rgb = mul((float3x3)_F45FromAP1, cg);
                return half4(rgb, src.a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
