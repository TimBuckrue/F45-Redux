// Lighting, fog, sky and reflections for the level, and putting back what was there before.
//
// H3VR2 facts this relies on (RETUBED's source and the game's URP settings):
//   - FogManager rewrites RenderSettings.fog every frame from the FogVolumes it knows (none = no fog), so fog is a
//     FogVolume (Footlong.Volume box over the whole level), as the game's Sniper Range does it.
//   - URP: main light per pixel, no main-light shadows, additional lights per pixel (Forward+): an unshadowed sun and
//     the night's spot light work; realtime shadows do not.
//   - The borrowed scene's light probes hold the Indoor Range's baked lighting; they are overwritten with the level's
//     ambient so guns, hands, Sosigs and the Vendo are lit like the level. 4.3: they go with the scene's bundle, which
//     the game unloads as soon as the next scene has loaded; put back only if they are still loaded then
//     (src\Teardown.cs).
using System;
using System.Collections.Generic;
using Footlong;
using UnityEngine;
using UnityEngine.Rendering;

namespace F45Redux
{
    internal class EnvironmentState
    {
        // snapshot of the global state the level changes
        bool fog; FogMode fogMode; Color fogColor; float fogDensity, fogStart, fogEnd;
        AmbientMode ambientMode; Color ambSky, ambEq, ambGround; float ambIntensity; SphericalHarmonicsL2 ambProbe;
        Material skybox; DefaultReflectionMode reflMode; Texture reflTex; float reflIntensity; int reflBounces; Light sun;
        LightProbes probes; SphericalHarmonicsL2[] probeSH;
        internal bool Saved, Restored;

        internal void Save()
        {
            fog = RenderSettings.fog; fogMode = RenderSettings.fogMode; fogColor = RenderSettings.fogColor;
            fogDensity = RenderSettings.fogDensity; fogStart = RenderSettings.fogStartDistance; fogEnd = RenderSettings.fogEndDistance;
            ambientMode = RenderSettings.ambientMode; ambSky = RenderSettings.ambientSkyColor; ambEq = RenderSettings.ambientEquatorColor;
            ambGround = RenderSettings.ambientGroundColor; ambIntensity = RenderSettings.ambientIntensity; ambProbe = RenderSettings.ambientProbe;
            skybox = RenderSettings.skybox; reflMode = RenderSettings.defaultReflectionMode; reflTex = RenderSettings.customReflectionTexture;
            reflIntensity = RenderSettings.reflectionIntensity; reflBounces = RenderSettings.reflectionBounces; sun = RenderSettings.sun;
            probes = LightmapSettings.lightProbes;
            probeSH = probes != null ? probes.bakedProbes : null;
            Saved = true;
        }

        /// <summary>everything saved, into the scene's RenderSettings and (with probes) its LightProbes asset. 4.3: only
        /// with the developer build's leave switches (src\Teardown.cs)</summary>
        internal void Restore(bool withProbes = true)
        {
            if (!Saved || Restored) return;
            Restored = true;
            RenderSettings.fog = fog; RenderSettings.fogMode = fogMode; RenderSettings.fogColor = fogColor;
            RenderSettings.fogDensity = fogDensity; RenderSettings.fogStartDistance = fogStart; RenderSettings.fogEndDistance = fogEnd;
            RenderSettings.ambientMode = ambientMode; RenderSettings.ambientSkyColor = ambSky; RenderSettings.ambientEquatorColor = ambEq;
            RenderSettings.ambientGroundColor = ambGround; RenderSettings.ambientIntensity = ambIntensity; RenderSettings.ambientProbe = ambProbe;
            RenderSettings.skybox = skybox; RenderSettings.defaultReflectionMode = reflMode; RenderSettings.customReflectionTexture = reflTex;
            RenderSettings.reflectionIntensity = reflIntensity; RenderSettings.reflectionBounces = reflBounces; RenderSettings.sun = sun;
            if (withProbes && probes != null && probeSH != null)
            {
                try { probes.bakedProbes = probeSH; } catch (Exception) { }
            }
        }

        /// <summary>4.3: after the borrowed scene unloaded. Its RenderSettings went with it, so only its LightProbes asset
        /// can still be there, and only when something kept the scene's bundle loaded: then the saved probes go back into
        /// it, so the next visit to the game's Indoor Range does not start with the level's. Says what happened</summary>
        internal string RestoreProbesAfter()
        {
            if (!Saved) return "not saved";
            Restored = true;
            if (ReferenceEquals(probes, null) || probeSH == null) return "left to the next scene (the borrowed scene had no light probes)";
            if (probes == null) return "left to the next scene (its light probes were unloaded with it)";
            try
            {
                probes.bakedProbes = probeSH;
                return "left to the next scene, its light probes put back after the unload (they were still loaded)";
            }
            catch (Exception e) { return "left to the next scene (its light probes, still loaded, could not be put back: " + e.Message + ")"; }
        }
    }

    internal static class Env
    {
        // the ambient SH of H3VR's trilight ambient (sky / equator / ground colors), projected numerically
        internal static SphericalHarmonicsL2 Trilight(Color sky, Color eq, Color ground, float scale)
        {
            var sh = new SphericalHarmonicsL2();
            const int N = 512;
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < N; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / N;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                float th = golden * i;
                var d = new Vector3(Mathf.Cos(th) * r, y, Mathf.Sin(th) * r);
                Color c = y >= 0 ? Color.Lerp(eq, sky, y) : Color.Lerp(eq, ground, -y);
                // each sample is a light of radiance c over 4pi/N steradians; Unity's SH holds irradiance/pi
                sh.AddDirectionalLight(d, c, 4f / N * scale);
            }
            return sh;
        }

        /// <summary>3.1: H3VR's trilight ambient as Unity shades it: the convention in which a flat ambient color c
        /// shades every surface as c, i.e. each normal receives the cosine-weighted average of the gradient (for the day:
        /// facing up (equator + 2 sky) / 3). The projection above has the right shape, but its scale was a guess (the old
        /// "4/N assumes irradiance/pi" note); measured in the game it came out about 1.9 x too strong, which made shadows
        /// 2.3 x too bright and everything bluer than in H3VR (notes\DESIGN.md 3.1, "Lighting"). So the projection is
        /// scaled per channel until Unity's own SphericalHarmonicsL2.Evaluate returns that average: no SH convention is
        /// assumed. `factor` is the scale applied (green), for the log.</summary>
        internal static SphericalHarmonicsL2 TrilightAsUnity(Color sky, Color eq, Color ground, float scale, out Vector3 factor)
        {
            var sh = Trilight(sky, eq, ground, 1f);
            const int N = 2048, M = 96;
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            var src = new Vector3[N]; var col = new Color[N];
            for (int i = 0; i < N; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / N, r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), t = golden * i;
                src[i] = new Vector3(Mathf.Cos(t) * r, y, Mathf.Sin(t) * r);
                col[i] = y >= 0 ? Color.Lerp(eq, sky, y) : Color.Lerp(eq, ground, -y);
            }
            var dirs = new Vector3[M]; var got = new Color[M];
            for (int i = 0; i < M; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / M, r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), t = golden * i * 7f;
                dirs[i] = new Vector3(Mathf.Cos(t) * r, y, Mathf.Sin(t) * r);
            }
            sh.Evaluate(dirs, got);
            double[] num = new double[3], den = new double[3];
            for (int i = 0; i < M; i++)
            {
                // (1/pi) x integral of c(w) max(n.w, 0) dw over the sphere, by the same uniform samples (4 pi / N each)
                double tr = 0, tg = 0, tb = 0;
                for (int j = 0; j < N; j++)
                {
                    float c = Vector3.Dot(dirs[i], src[j]);
                    if (c <= 0f) continue;
                    tr += col[j].r * c; tg += col[j].g * c; tb += col[j].b * c;
                }
                tr *= 4.0 / N; tg *= 4.0 / N; tb *= 4.0 / N;
                num[0] += tr * got[i].r; den[0] += got[i].r * got[i].r;
                num[1] += tg * got[i].g; den[1] += got[i].g * got[i].g;
                num[2] += tb * got[i].b; den[2] += got[i].b * got[i].b;
            }
            factor = new Vector3((float)(num[0] / System.Math.Max(den[0], 1e-12)), (float)(num[1] / System.Math.Max(den[1], 1e-12)), (float)(num[2] / System.Math.Max(den[2], 1e-12)));
            for (int k = 0; k < 9; k++)
            {
                sh[0, k] *= factor.x * scale; sh[1, k] *= factor.y * scale; sh[2, k] *= factor.z * scale;
            }
            return sh;
        }

        /// <summary>the cosine-weighted average of H3VR's gradient seen by a surface facing `n` (what Unity shades it with)</summary>
        internal static Color TrilightExpected(Color sky, Color eq, Color ground, Vector3 n)
        {
            const int N = 2048;
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            double r = 0, g = 0, b = 0;
            for (int j = 0; j < N; j++)
            {
                float y = 1f - 2f * (j + 0.5f) / N, rr = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), t = golden * j;
                var w = new Vector3(Mathf.Cos(t) * rr, y, Mathf.Sin(t) * rr);
                float c = Vector3.Dot(n, w);
                if (c <= 0f) continue;
                var col = y >= 0 ? Color.Lerp(eq, sky, y) : Color.Lerp(eq, ground, -y);
                r += col.r * c; g += col.g * c; b += col.b * c;
            }
            return new Color((float)(r * 4.0 / N), (float)(g * 4.0 / N), (float)(b * 4.0 / N));
        }

        internal static SphericalHarmonicsL2 FromArray(float[] a, float scale)
        {
            var sh = new SphericalHarmonicsL2();
            if (a == null || a.Length < 27) return sh;
            for (int c = 0; c < 3; c++)
                for (int k = 0; k < 9; k++)
                    sh[c, k] = a[c * 9 + k] * scale;
            return sh;
        }

        internal static Color Eval(SphericalHarmonicsL2 sh, Vector3 dir)
        {
            var res = new Color[1];
            sh.Evaluate(new[] { dir }, res);
            return res[0];
        }

        internal static Color Col(float[] a, float alpha = 1f) =>
            a == null ? Color.white : new Color(a[0], a[1], a[2], a.Length > 3 ? a[3] : alpha);

        internal static Vector3 V3(float[] a) => a == null ? Vector3.zero : new Vector3(a[0], a[1], a[2]);
        internal static Vector2 V2(float[] a) => a == null || a.Length < 2 ? Vector2.zero : new Vector2(a[0], a[1]);

        internal static Quaternion Q(float[] a) => a == null ? Quaternion.identity : new Quaternion(a[0], a[1], a[2], a[3]);

        internal static Shader FindShader(string name)
        {
            var s = Shader.Find(name);
            if (s != null) return s;
            foreach (var x in Resources.FindObjectsOfTypeAll<Shader>())
                if (x != null && x.name == name) return x;
            return null;
        }
    }
}
