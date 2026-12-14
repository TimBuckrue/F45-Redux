// Lighting, fog, sky and reflections for the level, and putting back what was there before.
//
// H3VR2 facts this relies on (RETUBED's source and the game's URP settings):
//   - FogManager rewrites RenderSettings.fog every frame from the FogVolumes it knows (none = no fog), so fog is a
//     FogVolume (Footlong.Volume box over the whole level), as the game's Sniper Range does it.
//   - URP: main light per pixel, no main-light shadows, additional lights per pixel (Forward+): an unshadowed sun and
//     the night's spot light work; realtime shadows do not.
//   - The borrowed scene's light probes hold the Indoor Range's baked lighting; they are overwritten with the level's
//     ambient (and put back on exit) so guns, hands, Sosigs and the Vendo are lit like the level.
using System;
using System.Collections.Generic;
using Footlong;
using UnityEngine;
using UnityEngine.Rendering;

namespace Friendly45Range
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

        internal void Restore()
        {
            if (!Saved || Restored) return;
            Restored = true;
            RenderSettings.fog = fog; RenderSettings.fogMode = fogMode; RenderSettings.fogColor = fogColor;
            RenderSettings.fogDensity = fogDensity; RenderSettings.fogStartDistance = fogStart; RenderSettings.fogEndDistance = fogEnd;
            RenderSettings.ambientMode = ambientMode; RenderSettings.ambientSkyColor = ambSky; RenderSettings.ambientEquatorColor = ambEq;
            RenderSettings.ambientGroundColor = ambGround; RenderSettings.ambientIntensity = ambIntensity; RenderSettings.ambientProbe = ambProbe;
            RenderSettings.skybox = skybox; RenderSettings.defaultReflectionMode = reflMode; RenderSettings.customReflectionTexture = reflTex;
            RenderSettings.reflectionIntensity = reflIntensity; RenderSettings.reflectionBounces = reflBounces; RenderSettings.sun = sun;
            if (probes != null && probeSH != null)
            {
                try { probes.bakedProbes = probeSH; } catch (Exception) { }
            }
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
