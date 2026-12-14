// H3VR2's "Shader Graphs/Footlong Standard" materials for the cache's material table. The keyword sets and the
// render-state floats are copied from H3VR2's own materials (notes/analysis/h2_template_materials.json: Modern1911 for
// opaque, SosigGibs_Infected Billboard and BulletTrailEventMaterial for alpha-tested), so every material uses a shader
// variant that exists in the game's content.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Friendly45Range
{
    internal static class Materials
    {
        internal const string ShaderName = "Shader Graphs/Footlong Standard";

        static readonly Dictionary<string, string[]> Keywords = new Dictionary<string, string[]>
        {
            { "PBR", new[] { "_BASEALPHAMODE_PBRMAP" } },
            { "PBR_N", new[] { "_BASEALPHAMODE_PBRMAP", "_NORMALMAP" } },
            { "PBR_EMIT", new[] { "_BASEALPHAMODE_PBRMAP", "_EMISSION" } },
            { "PBR_N_EMIT", new[] { "_BASEALPHAMODE_PBRMAP", "_EMISSION", "_NORMALMAP" } },
            { "CUT_PBR_N", new[] { "_ALPHATEST_ON", "_BASEALPHAMODE_PBRMAP", "_NORMALMAP" } },
            { "CUT_ROUGH", new[] { "_ALPHATEST_ON", "_BASEALPHAMODE_ALPHAROUGH" } },
        };

        // floats shared by H3VR2's opaque Footlong Standard materials (Modern1911)
        static readonly Dictionary<string, float> Opaque = new Dictionary<string, float>
        {
            { "_AddPrecomputedVelocity", 0 }, { "_AlphaClip", 0 }, { "_AlphaToMask", 0 }, { "_BASEALPHAMODE", 2 }, { "_Blend", 0 },
            { "_BlendMode", 0 }, { "_BlendModePreserveSpecular", 1 }, { "_BumpScale", 1 }, { "_CastShadows", 1 }, { "_Cull", 2 },
            { "_CustomQueue", 0 }, { "_Cutoff", 0.5f }, { "_DecalUseUV1", 1 }, { "_DetailScale", 2 }, { "_DetailUseUV1", 0 },
            { "_DstBlend", 0 }, { "_DstBlendAlpha", 0 }, { "_EMISSION", 0 }, { "_ENVIRONMENTREFLECTIONS_OFF", 0 },
            { "_EmissionIntensity", 0 }, { "_EnableAdditiveFog", 0 }, { "_EnablePremultiplyFog", 0 }, { "_EnvironmentReflections", 1 },
            { "_QueueControl", -1 }, { "_QueueOffset", 0 }, { "_ReceiveShadows", 1 }, { "_SPECULARHIGHLIGHTS_OFF", 0 },
            { "_SimpleShade", 0 }, { "_SpecularHighlights", 1 }, { "_SrcBlend", 1 }, { "_SrcBlendAlpha", 1 }, { "_Surface", 0 },
            { "_USECUSTOMLIGHTMAP", 0 }, { "_USEDECALMAP", 0 }, { "_USEDETAILMAP", 0 }, { "_USERGBTINTMAP", 0 },
            { "_VertexColorStrength", 0 }, { "_WorkflowMode", 1 }, { "_XRMotionVectorsPass", 1 }, { "_ZTest", 4 }, { "_ZWrite", 1 },
            { "_ZWriteControl", 0 },
        };

        static Shader _shader;
        internal static int Created, Fallbacks, Details, VertexTinted, FlatNormals, Upgraded, SpecOff, SpecOffSkipped;

        // Revision 2.5: every renderer whose material took Footlong Standard's no-normal-map path (the PBR keyword set,
        // used in H3VR2's content only by 19 debug materials) or the normal-map path with no map assigned (the shader's
        // default "bump" texture) rendered wrongly lit (the dark ground beyond the range's center, the clay-thrower pad's
        // dark top and sides), while every material with a real normal map rendered right. Such materials now take the
        // normal-map keyword set (H3VR2's most used: 556 materials) with an explicit flat normal map in H3VR2's own layout
        // (y in RGB, x in alpha; 128 = 0), which yields exactly the mesh normal.
        static readonly Dictionary<string, string> WithNormalMap = new Dictionary<string, string>
        {
            { "PBR", "PBR_N" }, { "PBR_EMIT", "PBR_N_EMIT" },
        };

        internal static Shader FootlongStandard()
        {
            if (_shader != null) return _shader;
            _shader = GameShaders.FootlongStandard();
            return _shader;
        }

        internal static Material Make(MatInfo m, Texture2D[] textures, Texture2D white, Texture2D flatNormal = null)
        {
            var shader = FootlongStandard();
            if (shader == null) return null;
            var mat = new Material(shader) { name = "F45 " + m.name };
            foreach (var kv in Opaque) if (mat.HasProperty(kv.Key)) mat.SetFloat(kv.Key, kv.Value);
            string tpl = Keywords.ContainsKey(m.template) ? m.template : "PBR";
            if (flatNormal != null && Plugin.CfgFlatNormals.Value && WithNormalMap.TryGetValue(tpl, out var up)) { tpl = up; Upgraded++; }
            bool cut = tpl.StartsWith("CUT_");
            mat.shaderKeywords = Keywords[tpl];
            mat.SetFloat("_BASEALPHAMODE", tpl == "CUT_ROUGH" ? 0 : 2);
            if (cut)
            {
                mat.SetFloat("_AlphaClip", 1);
                mat.SetFloat("_AlphaToMask", 1);
                mat.SetFloat("_QueueControl", 1);
                mat.SetFloat("_Cutoff", m.cutoff);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)RenderQueue.AlphaTest + m.queue;
            }
            else
            {
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
            // 3.7: H3VR drew its terrain (both vertex-blend rings, the outer ring, the weighted-blend grass) and some bark
            // without specular highlights or glossy reflections (_SPECULARHIGHLIGHTS_OFF, _GLOSSYREFLECTIONS_OFF). In URP the
            // highlight and the sky's reflection add a nearly neutral term that grays the dark, saturated grass (its blue
            // channel most: notes\DESIGN.md 3.7, "Color"). Footlong Standard has the matching variant (_ENVIRONMENTREFLECTIONS_OFF
            // _SPECULARHIGHLIGHTS_OFF) for opaque materials with or without a normal map and with emission alone, the keyword
            // sets H3VR2's own materials use (notes/analysis/h2_fs_variants.txt); none with alpha test, so H3VR's ground
            // overlays (alpha-tested) keep theirs
            if (m.specOff)
            {
                if (!cut && (tpl == "PBR" || tpl == "PBR_N" || tpl == "PBR_EMIT"))
                {
                    mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                    mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                    if (mat.HasProperty("_ENVIRONMENTREFLECTIONS_OFF")) mat.SetFloat("_ENVIRONMENTREFLECTIONS_OFF", 1f);
                    if (mat.HasProperty("_SPECULARHIGHLIGHTS_OFF")) mat.SetFloat("_SPECULARHIGHLIGHTS_OFF", 1f);
                    if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 0f);
                    if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
                    SpecOff++;
                }
                else SpecOffSkipped++;
            }
            mat.SetFloat("_Cull", m.cull);
            mat.SetShaderPassEnabled("MotionVectors", false);
            var c = m.color ?? new[] { 1f, 1f, 1f, 1f };
            mat.SetColor("_BaseColor", new Color(c[0], c[1], c[2], c.Length > 3 ? c[3] : 1f));
            Texture2D baseTex = m.@base >= 0 && m.@base < textures.Length ? textures[m.@base] : null;
            mat.SetTexture("_BaseMap", baseTex != null ? baseTex : white);
            var st = m.st ?? new[] { 1f, 1f, 0f, 0f };
            mat.SetTextureScale("_BaseMap", new Vector2(st[0], st[1]));
            mat.SetTextureOffset("_BaseMap", new Vector2(st[2], st[3]));
            if (tpl.Contains("_N") && m.normal >= 0 && m.normal < textures.Length && textures[m.normal] != null)
            {
                mat.SetTexture("_BumpMap", textures[m.normal]);
                mat.SetFloat("_BumpScale", m.bump);
            }
            else if (tpl.Contains("_N") && flatNormal != null && Plugin.CfgFlatNormals.Value)
            {
                mat.SetTexture("_BumpMap", flatNormal);
                mat.SetFloat("_BumpScale", 1f);
                FlatNormals++;
            }
            if (m.pbr >= 0 && m.pbr < textures.Length && textures[m.pbr] != null)
                mat.SetTexture("_PbrMap", textures[m.pbr]);
            var orm = m.orm ?? new[] { 1f, 0.9f, 0f };
            mat.SetColor("_OccRoughMetal", new Color(orm[0], orm[1], orm[2], 1f));
            if (tpl.EndsWith("_EMIT") && m.emission != null)
            {
                mat.SetColor("_EmissionColor", new Color(m.emission[0], m.emission[1], m.emission[2], 1f));
                mat.SetFloat("_EmissionIntensity", m.emissionIntensity);
                // H3VR's emission map limits the glow to the lit parts (the clay thrower's lamps); without it the
                // whole surface glows
                if (m.emissionMap >= 0 && m.emissionMap < textures.Length && textures[m.emissionMap] != null)
                    mat.SetTexture("_EmissionMap", textures[m.emissionMap]);
            }
            if (m.detail >= 0 && m.detail < textures.Length && textures[m.detail] != null)
            {
                // Footlong Standard's detail map, as H3VR2's own walls use it (HallOffice_Wallpaper: a gray map tiled
                // by its _ST, _DetailScale about 2, _DetailUseUV1 0)
                mat.EnableKeyword("_USEDETAILMAP");
                mat.SetFloat("_USEDETAILMAP", 1f);
                mat.SetTexture("_DetailMap", textures[m.detail]);
                var ds = m.detailSt ?? new[] { 1f, 1f, 0f, 0f };
                mat.SetTextureScale("_DetailMap", new Vector2(ds[0], ds[1]));
                mat.SetTextureOffset("_DetailMap", new Vector2(ds[2], ds[3]));
                mat.SetFloat("_DetailScale", m.detailScale);
                mat.SetFloat("_DetailUseUV1", m.detailUV1 ? 1f : 0f);
                Details++;
            }
            if (m.vertexTint && mat.HasProperty("_VertexColorStrength")) { mat.SetFloat("_VertexColorStrength", 1f); VertexTinted++; }
            if (m.fallback) Fallbacks++;
            Created++;
            return mat;
        }
    }
}
