// Friendly 45 Range: H3VR's particle effects (dust puffs, clay and wood chips, soda spray and mist) rebuilt with Unity's
// ParticleSystem from the modules the extractor read (curves and gradients as data). Mesh particles use the level's own
// Footlong Standard materials (the chips are lit like the pots and standees); billboards use a particle shader the game
// has loaded (see ParticleShader), tinted as H3VR's legacy particle shaders tint (2 x tint x vertex color x texture).
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Friendly45Range
{
    internal static class F45Fx
    {
        internal static Material[] LevelMaterials;
        internal static Texture2D[] Textures;
        internal static Func<int, Mesh> MeshOf;
        internal static Func<UnityEngine.Object, UnityEngine.Object> Track;
        internal static Transform Root;
        internal static int Spawned;
        internal static readonly List<string> Notes = new List<string>();
        internal static readonly Dictionary<int, GameObject> LastSpawned = new Dictionary<int, GameObject>();
        static readonly Dictionary<string, Material> billboardMats = new Dictionary<string, Material>();
        /// <summary>the blend each billboard material was made for (alpha or additive; for the self-test)</summary>
        internal static readonly Dictionary<Material, string> BlendOf = new Dictionary<Material, string>();
        static Shader _particleShader;
        internal static Material Template;
        internal static string ParticleShaderName = "none";

        internal static void Reset()
        {
            billboardMats.Clear();
            BlendOf.Clear();
            _particleShader = null; Template = null;
            Notes.Clear();
            LastSpawned.Clear();
            Spawned = 0;
        }

        /// <summary>an unlit, vertex-colored, alpha-blended particle shader the game has loaded (first found)</summary>
        internal static Shader ParticleShader()
        {
            if (_particleShader != null) return _particleShader;
            // a particle material the game itself renders with (loaded ParticleSystemRenderers), preferably an
            // alpha-blended transparent one (URP: _Surface 1, _Blend 0): cloned, its keywords and blend state are a
            // variant the player has
            // score: transparent alpha-blended, without alpha test and emission (2.7.1 cloned the game's sparks, whose
            // _ALPHATEST_ON cut the soft dust away and whose _EMISSION made it glow)
            // 2.9.3: also scored down, any keyword that makes the result depend on the view or on other render targets.
            // The game's always-loaded gloomParticle and emberParticle (footlong.base) carry _FADING_ON with camera fade
            // near 3 m, far 1.5 m (_CameraFadeParams (3, -0.667)): visible only within 1.5 m of the eye, gone past 3 m.
            // Which equal-scoring material came first depended on load order; with one of these the clouds showed in the
            // self-test's 1.2-1.6 m pictures and never at shooting distance. Ties go by name, so the choice is stable.
            Material best = null; int bestScore = -1; string from = null;
            foreach (var pr in Resources.FindObjectsOfTypeAll<ParticleSystemRenderer>())
            {
                var mm = pr != null ? pr.sharedMaterial : null;
                if (mm == null || mm.shader == null || !mm.shader.isSupported || !mm.shader.name.StartsWith("Universal Render Pipeline/Particles/Unlit")) continue;
                int sc = 0;
                if (mm.HasProperty("_Surface") && mm.GetFloat("_Surface") == 1f) sc += 4;
                if (mm.HasProperty("_Blend") && mm.GetFloat("_Blend") == 0f) sc += 4;
                if (!mm.IsKeywordEnabled("_ALPHATEST_ON")) sc += 2;
                if (!mm.IsKeywordEnabled("_EMISSION")) sc += 2;
                bool viewDependent = false;
                foreach (var k in ViewKeywords) viewDependent |= mm.IsKeywordEnabled(k);
                if (!viewDependent) sc += 8;
                if (sc > bestScore || (sc == bestScore && best != null && string.CompareOrdinal(mm.name, best.name) < 0)) { bestScore = sc; best = mm; from = pr.name; }
            }
            Template = best;
            Material alpha = bestScore >= 8 ? best : null;
            if (Template != null)
            {
                _particleShader = Template.shader;
                ParticleShaderName = $"{Template.shader.name} (material '{Template.name}' of the game's '{from}' cloned; {(alpha != null ? "alpha-blended" : "not alpha-blended")}; keywords [{string.Join(" ", Template.shaderKeywords)}]; camera fade, soft particles, distortion, flipbook blending, and color modes switched off in the copies)";
                Plugin.Log.LogInfo("[Friendly45] particle shader: " + ParticleShaderName);
                return _particleShader;
            }
            // the render pipeline's own default particle material (what H3VR2's ParticleSystems fall back to)
            try
            {
                var rp = GraphicsSettings.currentRenderPipeline;
                var dm = rp != null ? rp.defaultParticleMaterial : null;
                if (dm != null && dm.shader != null && dm.shader.isSupported) { _particleShader = dm.shader; ParticleShaderName = dm.shader.name + " (pipeline default particle material)"; return _particleShader; }
            }
            catch (Exception) { }
            foreach (var n in ParticleShaderNames)
            {
                var s = Shader.Find(n);
                if (s != null && s.isSupported) { _particleShader = s; ParticleShaderName = n + " (Shader.Find)"; return s; }
            }
            foreach (var s in Resources.FindObjectsOfTypeAll<Shader>())
                if (s != null && s.isSupported && Array.IndexOf(ParticleShaderNames, s.name) >= 0) { _particleShader = s; ParticleShaderName = s.name + " (loaded)"; return s; }
            return null;
        }

        /// <summary>URP particle keywords whose result depends on the view distance, the depth or opaque texture, or
        /// extra vertex streams: switched off in every copy (the plain `_SURFACE_TYPE_TRANSPARENT` variant ships: 53 of the
        /// game's Particles/Unlit materials use exactly that set), and their parameters made neutral as well</summary>
        internal static readonly string[] ViewKeywords =
        {
            "_FADING_ON", "_SOFTPARTICLES_ON", "_DISTORTION_ON", "_FLIPBOOKBLENDING_ON", "_COLORADDSUBDIFF_ON",
            "_COLOROVERLAY_ON", "_COLORCOLOR_ON", "_NORMALMAP",
        };

        /// <summary>what URP's Particles/Unlit multiplies a particle's alpha by at eye distance z with this material:
        /// CameraFade (when _FADING_ON) = saturate((z - near) * invRange) from _CameraFadeParams; soft particles are
        /// off when both _SoftParticleFadeParams are 0 (they then need no depth texture); distortion blends toward the
        /// opaque texture. Used by the self-test.</summary>
        internal static float Visibility(Material m, float z)
        {
            if (m == null) return 0f;
            float v = 1f;
            if (m.IsKeywordEnabled("_FADING_ON") && m.HasProperty("_CameraFadeParams"))
            {
                var p = m.GetVector("_CameraFadeParams");
                v *= Mathf.Clamp01((z - p.x) * p.y);
            }
            if (m.IsKeywordEnabled("_SOFTPARTICLES_ON") && m.HasProperty("_SoftParticleFadeParams"))
            {
                var p = m.GetVector("_SoftParticleFadeParams");
                if (p.x > 0f || p.y > 0f) v *= 0.5f;          // depends on the scene depth: counted as not guaranteed
            }
            if (m.IsKeywordEnabled("_DISTORTION_ON")) v *= 0.5f;
            return v;
        }

        internal static readonly string[] ParticleShaderNames =
        {
            "Universal Render Pipeline/Particles/Unlit", "Universal Render Pipeline/Particles/Simple Lit",
            "Universal Render Pipeline/Particles/Lit", "Universal Render Pipeline/Unlit", "Sprites/Default",
        };

        static Material Billboard(FxRenderer r)
        {
            string key = r.texture + "|" + r.blend + "|" + string.Join(",", r.tint ?? new float[0]);
            if (billboardMats.TryGetValue(key, out var m) && m != null) return m;
            var sh = ParticleShader();
            if (sh == null) { Notes.Add("no particle shader loaded: billboard effects skipped"); return null; }
            m = Template != null && Template.shader == sh ? new Material(Template) : new Material(sh);
            m.name = "F45 particles " + r.materialName;
            Track?.Invoke(m);
            var tex = r.texture >= 0 && Textures != null && r.texture < Textures.Length ? Textures[r.texture] : null;
            var t = r.tint ?? new[] { 1f, 1f, 1f, 1f };
            // Unity's legacy particle shaders (H3VR's Alloy particle shaders follow them): 2 x tint x vertex color x texture
            var c = new Color(t[0] * r.tintScale, t[1] * r.tintScale, t[2] * r.tintScale, Mathf.Clamp01(t[3] * r.tintScale));
            if (tex != null) { m.mainTexture = tex; if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex); }
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (r.st != null && r.st.Length == 4) { m.mainTextureScale = new Vector2(r.st[0], r.st[1]); m.mainTextureOffset = new Vector2(r.st[2], r.st[3]); }
            bool add = r.blend == "additive";
            // URP particle shaders: transparent surface, blend mode (0 alpha, 2 additive), vertex color on
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", add ? 2f : 0f);
            if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)(add ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)(add ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON"); m.DisableKeyword("_ALPHAMODULATE_ON");
            // H3VR's dust is soft alpha-blended smoke: no alpha test, no emission (whatever the cloned template had)
            m.DisableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_EMISSION");
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0f);
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
            if (m.HasProperty("_EmissionMap")) m.SetTexture("_EmissionMap", null);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_ColorMode")) m.SetFloat("_ColorMode", 0f);
            // no camera fade, soft particles, distortion, or flipbook blending (2.9.3: the cloned gloomParticle faded the
            // clouds out beyond 1.5-3 m); the parameters are made neutral too, should a nearby variant keep a keyword
            foreach (var k in ViewKeywords) m.DisableKeyword(k);
            if (m.HasProperty("_CameraFadingEnabled")) m.SetFloat("_CameraFadingEnabled", 0f);
            if (m.HasProperty("_CameraNearFadeDistance")) m.SetFloat("_CameraNearFadeDistance", 0f);
            if (m.HasProperty("_CameraFarFadeDistance")) m.SetFloat("_CameraFarFadeDistance", 0f);
            if (m.HasProperty("_CameraFadeParams")) m.SetVector("_CameraFadeParams", new Vector4(0f, 1e6f, 0f, 0f));
            if (m.HasProperty("_SoftParticlesEnabled")) m.SetFloat("_SoftParticlesEnabled", 0f);
            if (m.HasProperty("_SoftParticleFadeParams")) m.SetVector("_SoftParticleFadeParams", Vector4.zero);
            if (m.HasProperty("_DistortionEnabled")) m.SetFloat("_DistortionEnabled", 0f);
            if (m.HasProperty("_FlipbookBlending")) m.SetFloat("_FlipbookBlending", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            billboardMats[key] = m;
            BlendOf[m] = add ? "additive" : "alpha";
            return m;
        }

        /// <summary>what each particle system of a spawned effect shows (for the self-test log)</summary>
        internal static string Describe(GameObject root)
        {
            if (root == null) return "gone";
            var sb = new System.Text.StringBuilder();
            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var r = ps.GetComponent<ParticleSystemRenderer>();
                var mat = r != null ? r.sharedMaterial : null;
                var m = ps.main;
                var sc = m.startColor;
                Color c0 = sc.mode == ParticleSystemGradientMode.TwoColors ? sc.colorMin : sc.color, c1 = sc.mode == ParticleSystemGradientMode.TwoColors ? sc.colorMax : sc.color;
                if (sc.mode == ParticleSystemGradientMode.TwoGradients && sc.gradientMin != null && sc.gradientMax != null) { c0 = sc.gradientMin.Evaluate(0f); c1 = sc.gradientMax.Evaluate(0f); }
                else if ((sc.mode == ParticleSystemGradientMode.Gradient || sc.mode == ParticleSystemGradientMode.RandomColor) && sc.gradient != null) { c0 = sc.gradient.Evaluate(0f); c1 = sc.gradient.Evaluate(1f); }
                sb.Append($"[{ps.name}: {ps.particleCount} particles, bounds {(r != null ? r.bounds.center + " size " + r.bounds.size : "-")}, start size {m.startSize.constantMin:F3}-{m.startSize.constantMax:F3}, start color {c0}..{c1} (mode {sc.mode}), " +
                          $"renderer {(r != null ? r.enabled + " mode " + r.renderMode : "none")}, material {(mat != null ? mat.name : "none")}, shader {(mat != null ? mat.shader.name : "-")}, keywords [{(mat != null ? string.Join(" ", mat.shaderKeywords) : "")}], " +
                          $"base {(mat != null && mat.HasProperty("_BaseMap") && mat.GetTexture("_BaseMap") != null ? mat.GetTexture("_BaseMap").name : mat != null && mat.mainTexture != null ? mat.mainTexture.name : "none")}, color {(mat != null && mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor").ToString() : "-")}, queue {(mat != null ? mat.renderQueue : 0)}, layer {ps.gameObject.layer}, " +
                          $"blend {(mat != null && mat.HasProperty("_SrcBlend") ? (BlendMode)(int)mat.GetFloat("_SrcBlend") + "/" + (BlendMode)(int)mat.GetFloat("_DstBlend") : "-")}, visibility at 1/3/10/50 m {Visibility(mat, 1f):F2}/{Visibility(mat, 3f):F2}/{Visibility(mat, 10f):F2}/{Visibility(mat, 50f):F2}] ");
            }
            return sb.ToString();
        }

        /// <summary>instantiate H3VR's effect prefab `fx` at a pose (as UberShatterable / SodaCan do); returns its root</summary>
        internal static GameObject Spawn(int fx, Vector3 pos, Quaternion rot, Transform parent = null)
        {
            var list = Plugin.Scene?.breakables?.fx;
            if (list == null || fx < 0 || fx >= list.Count) return null;
            var info = list[fx];
            var root = new GameObject("F45 fx " + info.name);
            root.SetActive(false);
            root.transform.SetParent(parent != null ? parent : Root, false);
            root.transform.SetPositionAndRotation(pos, rot);
            float longest = 0f;
            foreach (var s in info.systems)
            {
                GameObject go;
                if (string.IsNullOrEmpty(s.node)) go = root;
                else
                {
                    go = new GameObject(s.node);
                    go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = V3(s.pos);
                    go.transform.localRotation = Q(s.rot);
                    go.transform.localScale = V3(s.scale, 1f);
                }
                try { longest = Mathf.Max(longest, Build(go, s)); }
                catch (Exception e) { Notes.Add($"{info.name}/{s.node}: {e.Message}"); }
            }
            if (info.audio != null && info.audio.clip >= 0 && F45Sfx.Clips != null && info.audio.clip < F45Sfx.Clips.Length && F45Sfx.Clips[info.audio.clip] != null)
            {
                var a = root.AddComponent<AudioSource>();
                a.clip = F45Sfx.Clips[info.audio.clip];
                a.volume = info.audio.volume * Plugin.CfgEffectsVolume.Value;
                a.pitch = info.audio.randomPitch != null && info.audio.randomPitch.Length == 2 ? UnityEngine.Random.Range(info.audio.randomPitch[0], info.audio.randomPitch[1]) : info.audio.pitch;
                a.loop = info.audio.loop;
                a.playOnAwake = info.audio.playOnAwake;
                a.spatialBlend = 1f;
                F45Sfx.Apply(a, info.audio);              // H3VR's own AudioSource settings on the effect prefab
                if (a.playOnAwake) { F45Sfx.Played++; F45Sfx.Last = a.clip.name + " (effect " + info.name + ")"; }
                longest = Mathf.Max(longest, a.clip.length);
            }
            root.SetActive(true);
            // H3VR's KillAfter on the prefab (or the longest system) removes it
            float life = info.killAfter.HasValue && info.killAfter.Value > 0 ? info.killAfter.Value : longest + 0.5f;
            bool loops = false;
            foreach (var s in info.systems) loops |= s.looping;
            if (!loops || info.killAfter.HasValue) UnityEngine.Object.Destroy(root, Mathf.Max(life, 0.5f));
            Spawned++;
            LastSpawned[fx] = root;
            return root;
        }

        static float Build(GameObject go, FxSystem s)
        {
            var ps = go.AddComponent<ParticleSystem>();
            var psr = go.GetComponent<ParticleSystemRenderer>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = Mathf.Max(0.05f, s.duration);
            main.loop = s.looping;
            main.prewarm = s.prewarm;
            main.playOnAwake = true;
            main.simulationSpeed = s.simulationSpeed > 0 ? s.simulationSpeed : 1f;
            main.simulationSpace = s.worldSpace ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
            main.scalingMode = (ParticleSystemScalingMode)Mathf.Clamp(s.scalingMode, 0, 2);
            if (s.startDelay != null) main.startDelay = Curve(s.startDelay);
            var mods = s.modules ?? new Dictionary<string, JObject>();
            float maxLife = 1f;
            if (mods.TryGetValue("InitialModule", out var im))
            {
                main.startLifetime = Curve(O(im, "startLifetime"));
                maxLife = Max(O(im, "startLifetime"));
                main.startSpeed = Curve(O(im, "startSpeed"));
                main.startColor = Grad(O(im, "startColor"));
                if (B(im, "size3D"))
                {
                    main.startSize3D = true;
                    main.startSizeX = Curve(O(im, "startSize")); main.startSizeY = Curve(O(im, "startSizeY")); main.startSizeZ = Curve(O(im, "startSizeZ"));
                }
                else main.startSize = Curve(O(im, "startSize"));
                if (B(im, "rotation3D"))
                {
                    main.startRotation3D = true;
                    main.startRotationX = Curve(O(im, "startRotationX")); main.startRotationY = Curve(O(im, "startRotationY")); main.startRotationZ = Curve(O(im, "startRotation"));
                }
                else main.startRotation = Curve(O(im, "startRotation"));
                main.flipRotation = F(im, "randomizeRotationDirection");
                main.maxParticles = (int)F(im, "maxNumParticles", 1000);
                var g = im["gravityModifier"];
                if (g is JObject gj) main.gravityModifier = Curve(gj); else if (g != null) main.gravityModifier = g.Value<float>();
            }
            var em = ps.emission;
            em.enabled = mods.TryGetValue("EmissionModule", out var emm);
            if (em.enabled)
            {
                em.rateOverTime = Curve(O(emm, "rateOverTime"));
                if (O(emm, "rateOverDistance") != null) em.rateOverDistance = Curve(O(emm, "rateOverDistance"));
                var bursts = new List<ParticleSystem.Burst>();
                if (emm["bursts"] is JArray ba)
                    foreach (JObject b in ba)
                    {
                        var cnt = b["count"] as JObject;
                        var burst = new ParticleSystem.Burst(b.Value<float>("time"), cnt != null ? Curve(cnt) : new ParticleSystem.MinMaxCurve(b.Value<float?>("min") ?? 0, b.Value<float?>("max") ?? 0));
                        burst.cycleCount = Math.Max(1, b.Value<int?>("cycles") ?? 1);
                        burst.repeatInterval = Mathf.Max(0.0001f, b.Value<float?>("interval") ?? 0.01f);
                        bursts.Add(burst);
                    }
                em.SetBursts(bursts.ToArray());
            }
            var sh = ps.shape;
            sh.enabled = mods.TryGetValue("ShapeModule", out var shm);
            if (sh.enabled)
            {
                int type = (int)F(shm, "type");
                float thick = 1f;
                switch (type)        // H3VR's (Unity 5.x) shell shapes: the shape with zero thickness
                {
                    case 1: type = 0; thick = 0f; break;    // SphereShell
                    case 3: type = 2; thick = 0f; break;    // HemisphereShell
                    case 7: type = 4; thick = 0f; break;    // ConeShell
                    case 9: type = 8; thick = 0f; break;    // ConeVolumeShell
                    case 11: type = 10; thick = 0f; break;  // CircleEdge
                }
                if (shm["radiusThickness"] != null) thick = type == 0 || type == 2 || type == 4 || type == 8 || type == 10 ? (thick == 0f ? 0f : F(shm, "radiusThickness", 1f)) : thick;
                sh.shapeType = type == 15 || type == 16 ? ParticleSystemShapeType.Box : (ParticleSystemShapeType)type;
                if (type == 15) sh.boxThickness = Vector3.zero;           // BoxShell: the faces
                sh.radius = MM(shm, "radius", 1f);
                sh.radiusThickness = thick;
                sh.angle = F(shm, "angle", 25f);
                sh.length = F(shm, "length", 5f);
                sh.arc = MM(shm, "arc", 360f);
                if (shm["boxX"] != null) sh.scale = new Vector3(F(shm, "boxX", 1), F(shm, "boxY", 1), F(shm, "boxZ", 1));
                sh.randomDirectionAmount = F(shm, "randomDirectionAmount");
                sh.sphericalDirectionAmount = F(shm, "sphericalDirectionAmount");
                sh.alignToDirection = B(shm, "alignToDirection");
            }
            if (mods.TryGetValue("SizeModule", out var sm))
            {
                var sz = ps.sizeOverLifetime; sz.enabled = true;
                if (B(sm, "separateAxes")) { sz.separateAxes = true; sz.x = Curve(O(sm, "curve")); sz.y = Curve(O(sm, "y")); sz.z = Curve(O(sm, "z")); }
                else sz.size = Curve(O(sm, "curve"));
            }
            if (mods.TryGetValue("RotationModule", out var rm))
            {
                var ro = ps.rotationOverLifetime; ro.enabled = true;
                if (B(rm, "separateAxes")) { ro.separateAxes = true; ro.x = Curve(O(rm, "x")); ro.y = Curve(O(rm, "y")); ro.z = Curve(O(rm, "curve")); }
                else ro.z = Curve(O(rm, "curve"));
            }
            if (mods.TryGetValue("ColorModule", out var cm)) { var co = ps.colorOverLifetime; co.enabled = true; co.color = Grad(O(cm, "gradient")); }
            if (mods.TryGetValue("UVModule", out var uv))
            {
                var ts = ps.textureSheetAnimation; ts.enabled = true;
                ts.numTilesX = Math.Max(1, (int)F(uv, "tilesX", 1)); ts.numTilesY = Math.Max(1, (int)F(uv, "tilesY", 1));
                ts.animation = (ParticleSystemAnimationType)(int)F(uv, "animationType");
                ts.frameOverTime = Curve(O(uv, "frameOverTime"));
                if (O(uv, "startFrame") != null) ts.startFrame = Curve(O(uv, "startFrame"));
                ts.cycleCount = Math.Max(1, (int)F(uv, "cycles", 1));
                ts.rowIndex = (int)F(uv, "rowIndex");
                ts.rowMode = B(uv, "randomRow") ? ParticleSystemAnimationRowMode.Random : ParticleSystemAnimationRowMode.Custom;
            }
            if (mods.TryGetValue("VelocityModule", out var vm))
            {
                var v = ps.velocityOverLifetime; v.enabled = true;
                v.x = Curve(O(vm, "x")); v.y = Curve(O(vm, "y")); v.z = Curve(O(vm, "z"));
                v.space = B(vm, "inWorldSpace") ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
            }
            if (mods.TryGetValue("ForceModule", out var fm))
            {
                var f = ps.forceOverLifetime; f.enabled = true;
                f.x = Curve(O(fm, "x")); f.y = Curve(O(fm, "y")); f.z = Curve(O(fm, "z"));
                f.space = B(fm, "inWorldSpace") ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
                f.randomized = B(fm, "randomizePerFrame");
            }
            if (mods.TryGetValue("ClampVelocityModule", out var cv))
            {
                var l = ps.limitVelocityOverLifetime; l.enabled = true;
                if (B(cv, "separateAxis")) { l.separateAxes = true; l.limitX = Curve(O(cv, "x")); l.limitY = Curve(O(cv, "y")); l.limitZ = Curve(O(cv, "z")); }
                else l.limit = Curve(O(cv, "magnitude"));
                l.dampen = F(cv, "dampen");
                l.space = B(cv, "inWorldSpace") ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
            }
            if (mods.TryGetValue("InheritVelocityModule", out var iv))
            {
                var i = ps.inheritVelocity; i.enabled = true;
                i.mode = (ParticleSystemInheritVelocityMode)(int)F(iv, "m_Mode");
                i.curve = Curve(O(iv, "m_Curve"));
            }
            if (mods.TryGetValue("CollisionModule", out var col))
            {
                var c = ps.collision; c.enabled = true;
                c.type = (int)F(col, "type") == 1 ? ParticleSystemCollisionType.World : ParticleSystemCollisionType.Planes;
                c.mode = (int)F(col, "collisionMode") == 1 ? ParticleSystemCollisionMode.Collision2D : ParticleSystemCollisionMode.Collision3D;
                if (c.mode == ParticleSystemCollisionMode.Collision2D) c.mode = ParticleSystemCollisionMode.Collision3D;
                if (O(col, "m_Dampen") != null) c.dampen = Curve(O(col, "m_Dampen"));
                if (O(col, "m_Bounce") != null) c.bounce = Curve(O(col, "m_Bounce"));
                if (O(col, "m_EnergyLossOnCollision") != null) c.lifetimeLoss = Curve(O(col, "m_EnergyLossOnCollision"));
                c.minKillSpeed = F(col, "minKillSpeed");
                c.maxKillSpeed = F(col, "maxKillSpeed", 10000f);
                c.radiusScale = F(col, "radiusScale", 1f);
                c.quality = (ParticleSystemCollisionQuality)(int)F(col, "quality");
                c.enableDynamicColliders = B(col, "collidesWithDynamic");
                c.collidesWith = ~((1 << 2) | (1 << 7));   // everything but Ignore Raycast and the grab volumes (InteractionTrigger)
            }
            // renderer
            var r = s.renderer;
            psr.renderMode = (ParticleSystemRenderMode)Mathf.Clamp(r.mode, 0, 4);
            psr.sortMode = (ParticleSystemSortMode)Mathf.Clamp(r.sortMode, 0, 3);
            psr.minParticleSize = r.minSize;
            psr.maxParticleSize = r.maxSize > 0 ? r.maxSize : 0.5f;
            psr.lengthScale = r.lengthScale;
            psr.velocityScale = r.velocityScale;
            psr.cameraVelocityScale = r.cameraVelocityScale;
            psr.normalDirection = r.normalDirection;
            psr.sortingFudge = r.sortingFudge;
            psr.alignment = (ParticleSystemRenderSpace)Mathf.Clamp(r.alignment, 0, 4);
            psr.shadowCastingMode = ShadowCastingMode.Off;
            psr.receiveShadows = false;
            if (r.mode == 4)
            {
                var ms = new List<Mesh>();
                if (r.meshes != null) foreach (var id in r.meshes) { var m = MeshOf?.Invoke(id); if (m != null) ms.Add(m); }
                if (ms.Count > 0) psr.SetMeshes(ms.ToArray());
                psr.sharedMaterial = r.material >= 0 && LevelMaterials != null && r.material < LevelMaterials.Length ? LevelMaterials[r.material] : null;
            }
            else psr.sharedMaterial = Billboard(r);
            if (psr.sharedMaterial == null) psr.enabled = false;
            return s.duration + maxLife;
        }

        // ---------------------------------------------------------------- JSON helpers (the extractor's compact forms)
        static JObject O(JObject o, string k) => o?[k] as JObject;
        static float F(JObject o, string k, float d = 0f)
        {
            var t = o?[k];
            if (t == null) return d;
            if (t.Type == JTokenType.Boolean) return t.Value<bool>() ? 1f : 0f;
            if (t is JObject j) return j["value"] != null ? j.Value<float>("value") : j["s"] != null ? j.Value<float>("s") : d;
            return t.Value<float>();
        }
        static float MM(JObject o, string k, float d) => F(o, k, d);
        static bool B(JObject o, string k) => F(o, k) != 0f;

        static float Max(JObject c)
        {
            if (c == null) return 1f;
            float s = c.Value<float?>("s") ?? 1f;
            int m = c.Value<int?>("m") ?? 0;
            if (m == 3) return Mathf.Max(s, c.Value<float?>("n") ?? s);
            return s;
        }

        static AnimationCurve Anim(JToken t)
        {
            var ac = new AnimationCurve();
            if (t is JArray a)
                foreach (JArray k in a) ac.AddKey(new Keyframe(k[0].Value<float>(), k[1].Value<float>(), k[2].Value<float>(), k[3].Value<float>()));
            if (ac.length == 0) { ac.AddKey(0, 1); ac.AddKey(1, 1); }
            return ac;
        }

        /// <summary>MinMaxCurve: m 0 constant, 1 curve, 2 two curves, 3 two constants</summary>
        static ParticleSystem.MinMaxCurve Curve(JObject c)
        {
            if (c == null) return new ParticleSystem.MinMaxCurve(0f);
            int m = c.Value<int?>("m") ?? 0;
            float s = c.Value<float?>("s") ?? 0f, n = c.Value<float?>("n") ?? s;
            switch (m)
            {
                case 1: return new ParticleSystem.MinMaxCurve(s, Anim(c["c"]));
                case 2: return new ParticleSystem.MinMaxCurve(s, Anim(c["d"]), Anim(c["c"]));
                case 3: return new ParticleSystem.MinMaxCurve(n, s);
                default: return new ParticleSystem.MinMaxCurve(s);
            }
        }

        static Gradient G(JObject g)
        {
            var gr = new Gradient();
            if (g == null) return gr;
            var cs = new List<GradientColorKey>(); var al = new List<GradientAlphaKey>();
            if (g["c"] is JArray ca) foreach (JArray k in ca) cs.Add(new GradientColorKey(new Color(k[1].Value<float>(), k[2].Value<float>(), k[3].Value<float>()), k[0].Value<float>()));
            if (g["a"] is JArray aa) foreach (JArray k in aa) al.Add(new GradientAlphaKey(k[1].Value<float>(), k[0].Value<float>()));
            gr.SetKeys(cs.ToArray(), al.ToArray());
            gr.mode = (g.Value<int?>("mode") ?? 0) == 1 ? GradientMode.Fixed : GradientMode.Blend;
            return gr;
        }

        static Color C(JToken t) => t is JArray a && a.Count >= 4 ? new Color(a[0].Value<float>(), a[1].Value<float>(), a[2].Value<float>(), a[3].Value<float>()) : Color.white;

        /// <summary>MinMaxGradient: m 0 color, 1 gradient, 2 two gradients, 3 two colors, 4 random color</summary>
        static ParticleSystem.MinMaxGradient Grad(JObject g)
        {
            if (g == null) return new ParticleSystem.MinMaxGradient(Color.white);
            int m = g.Value<int?>("m") ?? 0;
            switch (m)
            {
                case 1: return new ParticleSystem.MinMaxGradient(G(g["g"] as JObject));
                case 2: return new ParticleSystem.MinMaxGradient(G(g["h"] as JObject), G(g["g"] as JObject));
                case 3: return new ParticleSystem.MinMaxGradient(C(g["b"]), C(g["a"]));
                case 4: { var r = new ParticleSystem.MinMaxGradient(G(g["g"] as JObject)); r.mode = ParticleSystemGradientMode.RandomColor; return r; }
                default: return new ParticleSystem.MinMaxGradient(C(g["a"]));
            }
        }

        static Vector3 V3(float[] a, float d = 0f) => a != null && a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : new Vector3(d, d, d);
        static Quaternion Q(float[] a) => a != null && a.Length >= 4 ? new Quaternion(a[0], a[1], a[2], a[3]) : Quaternion.identity;
    }
}
