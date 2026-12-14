// Editor script for the lead (Unity 6000.3.3f1, the same URP package version as RETUBED): builds the mod's shader bundle
// `friendly45_shaders.bundle`. Steps: DESIGN.md 3.0, "What the lead builds". Put this file in an Editor folder of a URP
// project (port\unity_test_kit works: it already has RETUBED's URP), put F45ShadowCaster.shader and
// F45ShadowResolve.shader (and the SSAO shaders, see DESIGN.md) in Assets/Friendly45Shaders, and run
// Tools > Friendly 45 > Build shader bundle. The output goes to <project>/Friendly45Bundle/friendly45_shaders.bundle.
#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildF45Shaders
{
    [MenuItem("Tools/Friendly 45/Build shader bundle")]
    public static void Build()
    {
        const string dir = "Assets/Friendly45Shaders";
        var guids = AssetDatabase.FindAssets("t:Shader t:ComputeShader", new[] { dir });
        var names = new string[guids.Length];
        for (int i = 0; i < guids.Length; i++) names[i] = AssetDatabase.GUIDToAssetPath(guids[i]);
        // every variant the plugin can ask for, mono and stereo, so nothing is stripped: a ShaderVariantCollection is
        // not needed because the bundle holds the shaders themselves with their multi_compile_local variants
        var build = new AssetBundleBuild { assetBundleName = "friendly45_shaders.bundle", assetNames = names };
        Directory.CreateDirectory("Friendly45Bundle");
        BuildPipeline.BuildAssetBundles("Friendly45Bundle", new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        Debug.Log("Friendly 45 shader bundle: " + string.Join(", ", names));
    }
}
#endif
