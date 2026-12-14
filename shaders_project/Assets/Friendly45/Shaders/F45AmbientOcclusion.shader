// Friendly 45 Range: screen-space ambient occlusion in the spirit of H3VR's Multi-scale Volumetric Obscurance (written
// for this mod; notes\DESIGN.md 3.1, "Ambient occlusion").
//
// Volumetric obscurance: around each visible point a sphere of radius R is tested against the depth buffer, which is
// read as a solid of thickness T behind every visible surface. The occupied fraction O of the sphere's volume is 1/2 on
// an open flat surface, so the ambient visibility is saturate(2 - 2 O): 1 in the open, 1/2 in a right-angled crevice.
// Two scales are combined as H3VR's multi-scale effect combines its levels (a product): R = radius (H3VR's 0.25 m) and
// 4 x radius, eight samples each (H3VR's "Medium" quality), T = thickness x R (H3VR's thickness modifier 2). It runs
// at half resolution into an RG16F target (r: visibility, g: eye depth), followed by a depth-aware blur in two passes.
// The resolve pass multiplies the opaque color by 1 - intensity x (1 - visibility), as H3VR's forward rendering does.
Shader "Hidden/Friendly45/AmbientOcclusion"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "F45Common.hlsl"

    TEXTURE2D_FLOAT(_F45AoSrc);
    float4 _F45AoSetup;    // x: focal length in full-resolution pixels (eye depth 1 m -> pixels per meter); y: radius (m); z: thickness; w: max radius in pixels
    float4 _F45AoSize;     // x, y: half-resolution size; z, w: blur direction

    float InterleavedNoise(float2 p)
    {
        return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
    }

    float Obscurance(int2 p, float z, float radius, float angle)
    {
        float rpx = radius * _F45AoSetup.x / z;
        if (rpx < 1.0) return 1.0;
        rpx = min(rpx, _F45AoSetup.w);
        float thickness = _F45AoSetup.z * radius;
        float occupied = 0.0, total = 0.0;
        [unroll] for (int k = 0; k < 8; k++)
        {
            float rr = sqrt((k + 0.5) / 8.0);
            float a = angle + k * 2.39996323;
            float2 o = float2(cos(a), sin(a)) * (rr * rpx);
            float zs = F45EyeDepth(F45RawDepth(p + int2(round(o))));
            float h = sqrt(saturate(1.0 - rr * rr)) * radius;
            float front = z - h, back = z + h;
            float len = min(back, zs + thickness) - max(front, zs);
            occupied += clamp(len, 0.0, 2.0 * h);
            total += 2.0 * h;
        }
        float frac01 = total > 0.0 ? occupied / total : 0.5;
        return saturate(2.0 - 2.0 * frac01);
    }

    float4 FragAo(F45V i) : SV_Target
    {
        int2 q = int2(i.pos.xy);
        int2 p = q * 2;
        float raw = F45RawDepth(p);
        if (F45IsFar(raw)) return float4(1.0, 1e6, 0.0, 0.0);
        float z = F45EyeDepth(raw);
        float angle = InterleavedNoise(float2(q)) * 6.28318531;
        float r = _F45AoSetup.y;
        float v = Obscurance(p, z, r, angle) * Obscurance(p, z, 4.0 * r, angle + 1.2);
        return float4(v, z, 0.0, 0.0);
    }

    float4 FragBlur(F45V i) : SV_Target
    {
        int2 q = int2(i.pos.xy);
        int2 lim = int2(_F45AoSize.xy) - 1;
        float2 c = LOAD_TEXTURE2D(_F45AoSrc, q).rg;
        if (c.y > 1e5) return float4(1.0, c.y, 0.0, 0.0);
        int2 dir = int2(_F45AoSize.zw);
        float tol = 0.03 * c.y + 0.02;
        float sumA = c.x * 2.0, sumW = 2.0;
        [unroll] for (int k = -2; k <= 2; k++)
        {
            if (k == 0) continue;
            float2 t = LOAD_TEXTURE2D(_F45AoSrc, clamp(q + dir * k, int2(0, 0), lim)).rg;
            float w = (abs(k) == 1 ? 1.5 : 1.0) * saturate(1.0 - abs(t.y - c.y) / tol);
            sumA += t.x * w;
            sumW += w;
        }
        return float4(sumA / sumW, c.y, 0.0, 0.0);
    }
    ENDHLSL

    SubShader
    {
        // no RenderPipeline tag: the subshader is valid in the build editor (no pipeline asset) and in the game's URP
        ZTest Always
        ZWrite Off
        Cull Off
        Blend Off

        Pass
        {
            Name "F45AoCompute"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex F45FullscreenVert
            #pragma fragment FragAo
            ENDHLSL
        }
        Pass
        {
            Name "F45AoBlur"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex F45FullscreenVert
            #pragma fragment FragBlur
            ENDHLSL
        }
    }
    Fallback Off
}
