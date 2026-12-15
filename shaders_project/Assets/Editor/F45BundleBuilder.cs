// F45-Redux: builds the mod's own shader bundle (f45redux_shaders.bundle) in batch mode. The namespace, the folder
// Assets/Friendly45, and the shader names (Hidden/Friendly45/*) keep the mod's old name: the plugin finds the shaders by
// those names. Before 4.2 the bundle file was friendly45_shaders.bundle, and only the file's name changed.
//
//   "<Unity 6000.3.3f1>\Editor\Unity.exe" -batchmode -nographics -quit -buildTarget Win64
//       -projectPath "<MOD>\shaders_project" -executeMethod Friendly45.EditorTools.F45BundleBuilder.Build
//       -logFile "<MOD>\shaders_project\BundleBuild\unity_build.log"
//
// What it does (notes\DESIGN.md 3.1, "The shader bundle"):
//   1. Player settings for the target the game uses: StandaloneWindows64, Vulkan first (Direct3D 11 as a second
//      program set), linear color space.
//   2. Compiles every pass of every shader in Assets/Friendly45/Shaders for Vulkan and Direct3D 11 with every keyword
//      combination the plugin uses (the same list as the shaders' multi_compile lines), and collects every error and
//      warning (ShaderUtil.GetShaderMessages and each variant's own compiler messages).
//   3. Builds the AssetBundle (all variants of multi_compile keywords are always kept; nothing is stripped by use).
//   4. Copies the bundle next to the plugin (MOD\build\f45redux_shaders.bundle) and writes a report
//      (MOD\build\f45redux_shaders_report.txt and BundleBuild\f45redux_shaders_report.txt).
//   Exit code 0 only when every shader compiled without errors and the bundle was built; otherwise 1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Friendly45.EditorTools
{
    public static class F45BundleBuilder
    {
        const string ShaderFolder = "Assets/Friendly45/Shaders";
        const string BundleName = "f45redux_shaders.bundle";
        const string WantedUnity = "6000.3.3f1";

        // the shaders the plugin loads, and the keyword sets it uses with each (must match the multi_compile lines)
        static readonly Dictionary<string, string[][]> Expected = new Dictionary<string, string[][]>
        {
            { "Hidden/Friendly45/ShadowCaster", new[] { new string[0] } },
            { "Hidden/Friendly45/Resolve", Combos(new[] { "", "F45_CASCADES2", "F45_CASCADES4" }, new[] { "", "F45_NOSHADOWS" }, new[] { "", "F45_AO" }) },
            { "Hidden/Friendly45/AmbientOcclusion", new[] { new string[0] } },
            { "Hidden/Friendly45/Grade", new[] { new string[0] } },
            { "Hidden/Friendly45/Normals", new[] { new string[0] } },
        };

        /// <summary>sees every variant list after all other strippers (largest callback order): round 1 lost the caster's
        /// only variant to Shader Graph's built-in-pipeline stripper without any message, so the build now counts what
        /// survives for each of the mod's passes and fails when a pass keeps nothing</summary>
        public class SurvivingVariants : UnityEditor.Build.IPreprocessShaders
        {
            internal static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
            public int callbackOrder => int.MaxValue;
            public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<UnityEditor.Rendering.ShaderCompilerData> data)
            {
                if (shader == null || !shader.name.StartsWith("Hidden/Friendly45/", StringComparison.Ordinal)) return;
                string key = $"{shader.name} | pass '{snippet.passName}' | {snippet.shaderType}";
                Counts.TryGetValue(key, out var n);
                Counts[key] = n + (data != null ? data.Count : 0);
            }
        }

        static readonly ShaderCompilerPlatform[] Platforms = { ShaderCompilerPlatform.Vulkan, ShaderCompilerPlatform.D3D };

        static string[][] Combos(params string[][] groups)
        {
            IEnumerable<string[]> acc = new[] { new string[0] };
            foreach (var g in groups)
                acc = acc.SelectMany(a => g.Select(k => k.Length == 0 ? a : a.Concat(new[] { k }).ToArray())).ToList();
            return acc.ToArray();
        }

        public static void Build()
        {
            var report = new StringBuilder();
            int errors = 0, warnings = 0;
            var logLines = new List<string>();
            Application.LogCallback grab = (msg, stack, type) =>
            {
                if (msg != null && (msg.IndexOf("Shader", StringComparison.OrdinalIgnoreCase) >= 0 || type == LogType.Error || type == LogType.Exception))
                    logLines.Add($"[{type}] {msg}");
            };
            Application.logMessageReceived += grab;
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outDir = Path.Combine(project, "BundleBuild");
            string modBuild = Path.GetFullPath(Path.Combine(project, "..", "build"));
            try
            {
                Directory.CreateDirectory(outDir);
                report.AppendLine("F45-Redux shader bundle report");
                report.AppendLine($"made {DateTime.Now:yyyy-MM-dd HH:mm:ss} by Unity {Application.unityVersion} ({(Application.unityVersion == WantedUnity ? "the game's version" : "WARNING: the game uses " + WantedUnity)})");
                if (Application.unityVersion != WantedUnity) warnings++;

                // 1. player settings for the game's target
                PlayerSettings.colorSpace = ColorSpace.Linear;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.Direct3D11 });
                AssetDatabase.SaveAssets();
                report.AppendLine($"target StandaloneWindows64, graphics APIs {string.Join(", ", PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64))}, color space {PlayerSettings.colorSpace}");
                AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

                // 2. the shaders and their compile results
                var paths = AssetDatabase.FindAssets("t:Shader", new[] { ShaderFolder }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p).ToArray();
                var shaders = paths.Select(p => AssetDatabase.LoadAssetAtPath<Shader>(p)).ToArray();
                report.AppendLine($"shaders in {ShaderFolder}: {paths.Length}");
                foreach (var name in Expected.Keys)
                    if (!shaders.Any(s => s != null && s.name == name)) { errors++; report.AppendLine($"ERROR: expected shader '{name}' not found"); }

                for (int i = 0; i < shaders.Length; i++)
                {
                    var s = shaders[i];
                    report.AppendLine();
                    if (s == null) { errors++; report.AppendLine($"ERROR: {paths[i]} did not import as a shader"); continue; }
                    report.AppendLine($"SHADER {s.name} ({paths[i]})");
                    bool hasErr = ShaderUtil.ShaderHasError(s);
                    foreach (var m in ShaderUtil.GetShaderMessages(s))
                    {
                        bool err = m.severity == ShaderCompilerMessageSeverity.Error;
                        if (err) errors++; else warnings++;
                        report.AppendLine($"  {(err ? "ERROR" : "warning")} [{m.platform}] {m.file}:{m.line}: {m.message} {m.messageDetails}".TrimEnd());
                    }
                    if (hasErr) report.AppendLine("  ShaderUtil.ShaderHasError: true");
                    var keywords = s.keywordSpace.keywordNames;
                    report.AppendLine($"  keywords ({keywords.Length}): {string.Join(" ", keywords)}");
                    var data = ShaderUtil.GetShaderData(s);
                    if (data == null || data.SubshaderCount == 0) { errors++; report.AppendLine("  ERROR: no subshader"); continue; }
                    Expected.TryGetValue(s.name, out var combos);
                    combos = combos ?? new[] { new string[0] };
                    for (int si = 0; si < data.SubshaderCount; si++)
                    for (int pi = 0; pi < data.GetSubshader(si).PassCount; pi++)
                    {
                        var pass = data.GetSubshader(si).GetPass(pi);
                        report.AppendLine($"  SUBSHADER {si} PASS {pi} '{pass.Name}'");
                        foreach (var platform in Platforms)
                        {
                            int ok = 0, bad = 0;
                            foreach (var kw in combos)
                                foreach (var stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                                {
                                    if (!pass.HasShaderStage(stage)) continue;
                                    var r = pass.CompileVariant(stage, kw, platform, BuildTarget.StandaloneWindows64);
                                    if (r.Success) ok++; else bad++;
                                    foreach (var m in r.Messages)
                                    {
                                        bool err = m.severity == ShaderCompilerMessageSeverity.Error;
                                        if (err) errors++; else warnings++;
                                        report.AppendLine($"    {(err ? "ERROR" : "warning")} {platform} {stage} [{string.Join(" ", kw)}] {m.file}:{m.line}: {m.message} {m.messageDetails}".TrimEnd());
                                    }
                                    if (!r.Success && !r.Messages.Any(m => m.severity == ShaderCompilerMessageSeverity.Error))
                                    {
                                        errors++;
                                        report.AppendLine($"    ERROR {platform} {stage} [{string.Join(" ", kw)}]: compile failed without a message");
                                    }
                                }
                            report.AppendLine($"    {platform}: {ok} programs compiled, {bad} failed ({combos.Length} keyword set(s))");
                        }
                    }
                }

                // 3. the bundle
                if (errors == 0)
                {
                    SurvivingVariants.Counts.Clear();
                    var build = new AssetBundleBuild { assetBundleName = BundleName, assetNames = paths };
                    var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { build },
                        BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                        BuildTarget.StandaloneWindows64);
                    string built = Path.Combine(outDir, BundleName);
                    report.AppendLine();
                    // variants kept in the bundle after every stripper, summed over the graphics APIs
                    report.AppendLine("variants kept in the bundle (after all strippers, all APIs together):");
                    foreach (var s in shaders.Where(x => x != null))
                    {
                        var data = ShaderUtil.GetShaderData(s);
                        for (int si = 0; data != null && si < data.SubshaderCount; si++)
                            for (int pi = 0; pi < data.GetSubshader(si).PassCount; pi++)
                            {
                                var pass = data.GetSubshader(si).GetPass(pi);
                                foreach (var stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                                {
                                    if (!pass.HasShaderStage(stage)) continue;
                                    string key = $"{s.name} | pass '{pass.Name}' | {stage}";
                                    SurvivingVariants.Counts.TryGetValue(key, out var n);
                                    Expected.TryGetValue(s.name, out var combos);
                                    // the vertex stage is processed once per API; the fragment stage only for D3D11,
                                    // because Vulkan links both stages into one program (round 2's build log)
                                    int sets = combos?.Length ?? 1;
                                    int want = stage == ShaderType.Vertex ? sets * Platforms.Length : sets;
                                    bool ok = n >= want;
                                    if (!ok) errors++;
                                    report.AppendLine($"  {(ok ? "ok" : "ERROR")} {key}: {n} (at least {want}: {sets} keyword set(s){(stage == ShaderType.Vertex ? $" x {Platforms.Length} APIs" : ", D3D11 only: Vulkan links the stages")})");
                                }
                            }
                    }
                    if (manifest == null || !File.Exists(built)) { errors++; report.AppendLine("ERROR: BuildAssetBundles failed (see the log lines below)"); }
                    else if (errors > 0) report.AppendLine($"ERROR: the bundle was built ({built}) but not copied next to the plugin: a pass lost its variants");
                    else
                    {
                        Directory.CreateDirectory(modBuild);
                        string dest = Path.Combine(modBuild, BundleName);
                        File.Copy(built, dest, true);
                        string sha;
                        using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(dest))).Replace("-", "").ToLowerInvariant();
                        report.AppendLine($"BUNDLE {dest}: {new FileInfo(dest).Length:N0} bytes, SHA-256 {sha}, Unity hash {manifest.GetAssetBundleHash(BundleName)}");
                        // what the built bundle holds, as the plugin will see it
                        var ab = AssetBundle.LoadFromFile(built);
                        if (ab == null) { errors++; report.AppendLine("ERROR: the built bundle does not load"); }
                        else
                        {
                            foreach (var s in ab.LoadAllAssets<Shader>())
                                report.AppendLine($"  in the bundle: {s.name}, {s.passCount} pass(es), keywords {string.Join(" ", s.keywordSpace.keywordNames)}, supported in this editor {s.isSupported} (the editor runs without a GPU in batch mode: the game checks this itself)");
                            ab.Unload(true);
                        }
                    }
                }
                else report.AppendLine("\nbundle NOT built: fix the errors above first");
            }
            catch (Exception e)
            {
                errors++;
                report.AppendLine("ERROR: exception " + e);
            }
            finally
            {
                Application.logMessageReceived -= grab;
            }
            if (logLines.Count > 0)
            {
                report.AppendLine();
                report.AppendLine($"log lines about shaders, errors, or exceptions during the build ({logLines.Count}):");
                foreach (var l in logLines.Take(400)) report.AppendLine("  " + l);
            }
            report.AppendLine();
            report.AppendLine($"RESULT: {(errors == 0 ? "OK" : "FAILED")}, {errors} error(s), {warnings} warning(s)");
            string text = report.ToString();
            try { File.WriteAllText(Path.Combine(outDir, "f45redux_shaders_report.txt"), text); } catch (Exception) { }
            try { Directory.CreateDirectory(modBuild); File.WriteAllText(Path.Combine(modBuild, "f45redux_shaders_report.txt"), text); } catch (Exception) { }
            Debug.Log("[F45BundleBuilder]\n" + text);
            EditorApplication.Exit(errors == 0 ? 0 : 1);
        }
    }
}
