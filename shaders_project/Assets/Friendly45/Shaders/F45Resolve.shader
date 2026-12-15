// Friendly 45 Range: sun shadows and ambient occlusion applied to the already-lit opaque image (notes\DESIGN.md 3.1).
//
// The game's shaders cannot receive shadows, so after the opaques (and the sky) this full-screen pass multiplies each
// pixel by
//     f = ao * (A + S * vis) / (A + S)          per color channel, A = ambient(n), S = sunColor * saturate(n . l)
// A is the level's ambient irradiance along the surface normal n (the level's spherical harmonics, fitted by the plugin
// into the 9 polynomial terms below), S the sun's direct irradiance, vis the sun's visibility from the cascaded shadow
// map, ao the occlusion factor. For a diffuse surface lit as albedo * (A + S) this is exact: a shadowed surface keeps
// exactly its ambient term. Ambient occlusion multiplies the whole color, as H3VR's does in forward rendering (PPv2
// applies "ambient only" in deferred rendering alone). The errors for
// other surfaces are listed in DESIGN.md (specular, reflections, normal maps, emission). The normal comes from the depth
// buffer. Shadows fade out over the last 10 % of the shadow distance, as Unity 5.6's do; what the fog hides is not
// darkened. The sky (far depth) is untouched.
Shader "Hidden/Friendly45/Resolve"
{
    SubShader
    {
        // no RenderPipeline tag: the subshader is valid in the build editor (no pipeline asset) and in the game's URP
        Pass
        {
            Name "F45Resolve"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend DstColor Zero

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex F45FullscreenVert
            #pragma fragment Frag
            #pragma multi_compile_local _ F45_CASCADES2 F45_CASCADES4
            #pragma multi_compile_local _ F45_NOSHADOWS
            #pragma multi_compile_local _ F45_AO
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "F45Common.hlsl"

            TEXTURE2D_SHADOW(_F45ShadowMap);
            SAMPLER_CMP(sampler_F45ShadowMap);
            TEXTURE2D_FLOAT(_F45AoTex);
            TEXTURE2D_FLOAT(_F45FoliageN);   // 3.7: the foliage's mesh normals (rgb) and eye depth (a), F45Normals.shader

            float4x4 _F45WorldToShadow[4];   // per cascade: world -> (atlas u, atlas v, depth in the map's convention)
            float4 _F45Spheres[4];           // per cascade: xyz center, w radius squared
            float4 _F45ShadowTexel;          // x, y: 1 / atlas size; z, w: fade = saturate(distance * z + w)
            float4 _F45SunColor;             // rgb: the main light's color x intensity (linear)
            float4 _F45SunDir;               // xyz: toward the sun; w: shadow strength
            float4 _F45SH[9];                // rgb: ambient(n) = [0] + [1] x + [2] y + [3] z + [4] xy + [5] yz + [6] xz + [7] z^2 + [8] (x^2 - y^2)
            float4 _F45AoParams;             // x: intensity; y, z: AO texture size; w: unused
            float4 _F45Fog;                  // x: exponential-squared fog density (0: none); y: the color target's MSAA sample count

            float3 Ambient(float3 n)
            {
                return _F45SH[0].rgb + _F45SH[1].rgb * n.x + _F45SH[2].rgb * n.y + _F45SH[3].rgb * n.z
                     + _F45SH[4].rgb * (n.x * n.y) + _F45SH[5].rgb * (n.y * n.z) + _F45SH[6].rgb * (n.x * n.z)
                     + _F45SH[7].rgb * (n.z * n.z) + _F45SH[8].rgb * (n.x * n.x - n.y * n.y);
            }

            #if !defined(F45_NOSHADOWS)
            int Cascade(float3 w)
            {
                float3 d0 = w - _F45Spheres[0].xyz;
                if (dot(d0, d0) < _F45Spheres[0].w) return 0;
                #if defined(F45_CASCADES2) || defined(F45_CASCADES4)
                    float3 d1 = w - _F45Spheres[1].xyz;
                    if (dot(d1, d1) < _F45Spheres[1].w) return 1;
                #endif
                #if defined(F45_CASCADES4)
                    float3 d2 = w - _F45Spheres[2].xyz;
                    if (dot(d2, d2) < _F45Spheres[2].w) return 2;
                    float3 d3 = w - _F45Spheres[3].xyz;
                    if (dot(d3, d3) < _F45Spheres[3].w) return 3;
                #endif
                return 4;
            }

            // soft shadows: nine bilinear depth-compare taps one texel apart with weights 1-2-1 in each direction, a
            // filter about five texels wide with a tent-like falloff
            half ShadowAt(float3 w, float dist)
            {
                float fade = saturate(dist * _F45ShadowTexel.z + _F45ShadowTexel.w);
                if (fade >= 1.0) return 1.0;
                int c = Cascade(w);
                if (c > 3) return 1.0;
                float4 s = mul(_F45WorldToShadow[c], float4(w, 1.0));
                float2 t = _F45ShadowTexel.xy;
                half v = 0.0;
                v += 1.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(-t.x, -t.y), s.z));
                v += 2.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(0.0, -t.y), s.z));
                v += 1.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(t.x, -t.y), s.z));
                v += 2.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(-t.x, 0.0), s.z));
                v += 4.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy, s.z));
                v += 2.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(t.x, 0.0), s.z));
                v += 1.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(-t.x, t.y), s.z));
                v += 2.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(0.0, t.y), s.z));
                v += 1.0 * SAMPLE_TEXTURE2D_SHADOW(_F45ShadowMap, sampler_F45ShadowMap, float3(s.xy + float2(t.x, t.y), s.z));
                v *= 1.0 / 16.0;
                v = lerp(1.0, v, _F45SunDir.w);
                return lerp(v, 1.0, fade);
            }
            #endif

            #if defined(F45_AO)
            // the half-resolution ambient visibility, upsampled with weights for both distance and depth likeness so
            // that it does not bleed across object edges; ao = 1 - intensity * (1 - visibility)
            half AoAt(float2 pix, float z)
            {
                float2 h = pix * 0.5 - 0.5;
                int2 b = int2(floor(h));
                float2 fr = h - float2(b);
                int2 lim = int2(_F45AoParams.yz) - 1;
                float sumW = 0.0, sumA = 0.0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    int2 o = int2(k & 1, k >> 1);
                    float2 t = LOAD_TEXTURE2D(_F45AoTex, clamp(b + o, int2(0, 0), lim)).rg;
                    float bw = (o.x == 1 ? fr.x : 1.0 - fr.x) * (o.y == 1 ? fr.y : 1.0 - fr.y);
                    float dw = 1.0 / (1e-3 + 40.0 * abs(t.y - z) / z);
                    float wgt = bw * dw + 1e-6;
                    sumW += wgt;
                    sumA += t.x * wgt;
                }
                half vis = saturate(sumA / sumW);
                return 1.0 - _F45AoParams.x * (1.0 - vis);
            }
            #endif

            float3 FactorAt(int2 p);

            // MSAA: URP's depth copy keeps the farthest sample of each pixel, while the color holds the average of its
            // samples. At an object's silhouette the depth is then the background's, and a sunlit background left the
            // edge pixels of a shadowed leaf at full sun (round 2: bright 1-pixel outlines). Where a 4-neighbor is much
            // nearer (or the center is the sky), the edge pixel takes the mean of its own factor and that neighbor's.
            half4 Frag(F45V i) : SV_Target
            {
                int2 p = int2(i.pos.xy);
                float3 f = FactorAt(p);
                [branch] if (_F45Fog.y > 1.0)
                {
                    float rawC = F45RawDepth(p);
                    float zc = F45IsFar(rawC) ? 1e7 : F45EyeDepth(rawC);
                    int2 best = p;
                    float zb = zc;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        int2 q = p + int2(k == 0 ? -1 : k == 1 ? 1 : 0, k == 2 ? -1 : k == 3 ? 1 : 0);
                        float rq = F45RawDepth(q);
                        if (F45IsFar(rq)) continue;
                        float zq = F45EyeDepth(rq);
                        if (zq < zb) { zb = zq; best = q; }
                    }
                    if (zb < zc * 0.97) f = 0.5 * (f + FactorAt(best));
                }
                return half4(f, 1.0);
            }

            float3 FactorAt(int2 p)
            {
                float raw = F45RawDepth(p);
                if (F45IsFar(raw)) return float3(1.0, 1.0, 1.0);
                float2 pix = float2(p) + 0.5;
                float z = F45EyeDepth(raw);
                float3 rel = F45ViewRay(pix) * z;
                float3 n = F45Normal(p, rel, z);
                bool meshNormal = false;
                // 3.7: on foliage, the normal the game lit it with (its mesh normal, as drawn into _F45FoliageN), where that
                // target holds the surface the camera sees at this pixel (its eye depth within 3 % or 5 cm of the camera's)
                [branch] if (_F45NormalMode.y > 0.5 && _F45NormalMode.x < 1.5)
                {
                    float4 fn = LOAD_TEXTURE2D(_F45FoliageN, p);
                    if (fn.w > 0.0 && abs(fn.w - z) < max(0.05, 0.03 * z) && dot(fn.xyz, fn.xyz) > 0.25) { n = normalize(fn.xyz); meshNormal = true; }
                }
                // self-test (mode 2): the pixels whose normal fell back to 3.1's pixel normal show magenta
                if (abs(_F45NormalMode.x - 2.0) < 0.5 && g_F45Fallback) return float3(1.0, 0.0, 1.0);
                float3 w = _F45Eye.xyz + rel;
                float dist = length(rel);
                float ndl = saturate(dot(n, _F45SunDir.xyz));

                half vis = 1.0;
                #if !defined(F45_NOSHADOWS)
                    // 3.8.11: a prop's faces are flat but the game lights them with smooth normals. A face turned just past
                    // the sun's edge is in the prop's own shadow in the map while its smooth normal still catches the sun,
                    // so whole faces went dark next to lit ones. Looking the shadow up 2 cm out along the smooth normal
                    // clears the prop's own faces; shadows from anything else are that far off at most.
                    float3 ws = meshNormal && _F45NormalMode.x > 0.5 ? w + n * 0.02 : w;
                    if (ndl > 0.0) vis = ShadowAt(ws, dist);
                #endif
                half ao = 1.0;
                #if defined(F45_AO)
                    ao = AoAt(pix, z);
                #endif

                float3 a = max(Ambient(n), 0.0);
                float3 s = _F45SunColor.rgb * ndl;
                // H3VR renders forward, where PPv2's "ambient only" does not apply: its AO multiplies the whole opaque
                // color after the opaques, so ao scales everything here too (round 2; round 1 scaled the ambient only)
                float3 f = saturate((a + s * vis) / max(a + s, 1e-5)) * ao;
                float fd = _F45Fog.x * dist;
                return lerp(1.0, f, exp(-fd * fd));
            }
            ENDHLSL
        }
    }
    Fallback Off
}
