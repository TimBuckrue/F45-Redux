// The plugin's Harmony patches. They do nothing unless the scene in question is one of this plugin's levels, or (4.2)
// the item in question is the Thing Flinger, or a Thing Flinger is in the scene (its kit, see VendoFlinger.cs).
using System;
using System.Reflection;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using TMPro;

namespace F45Redux
{
    internal static class Patches
    {
        internal static int Applied;

        internal static void Apply(Harmony h)
        {
            // 1. start reading the cache files from disk as soon as the player picks one of these levels (the scene
            //    bundle loads meanwhile), so building the level waits on as little disk time as possible
            var transition = AccessTools.Method(typeof(FLSceneManager), nameof(FLSceneManager.SceneTransitionAsync),
                new[] { typeof(SceneDef), typeof(SceneTransitionPlayerState), typeof(bool) });
            if (transition == null) throw new MissingMethodException("FLSceneManager.SceneTransitionAsync(SceneDef, SceneTransitionPlayerState, bool)");
            h.Patch(transition, prefix: new HarmonyMethod(typeof(Patches), nameof(BeforeTransition)));
            Applied++;
            // 2. the sandbox grid shows "Sandbox Scene" under the other levels' names; H3VR's long description goes on
            //    the level's own page (SandboxPanelSceneDefPage reads SceneDef.Description)
            // explosions: their fragments reach H3VR's damage rules as explosive damage (see Bin.cs, Explosions)
            var frag = AccessTools.Method(typeof(FragExplosion), nameof(FragExplosion.Explode));
            if (frag != null) { h.Patch(frag, prefix: new HarmonyMethod(typeof(Patches), nameof(BeforeFrag))); Applied++; }
            // distance grab: bring this level's props into the hand (see Grab.cs, DistanceGrabFix)
            var dg = AccessTools.Method(typeof(InteractionHand), nameof(InteractionHand.DistanceGrab));
            if (dg != null) { h.Patch(dg, prefix: new HarmonyMethod(typeof(Patches), nameof(BeforeDistanceGrab)), postfix: new HarmonyMethod(typeof(Patches), nameof(AfterDistanceGrab))); Applied++; }
            var setScene = AccessTools.Method(typeof(SandboxGridItem), nameof(SandboxGridItem.SetScene));
            if (setScene != null)
            {
                h.Patch(setScene, postfix: new HarmonyMethod(typeof(Patches), nameof(AfterGridSetScene)));
                Applied++;
            }
            // 4.2: the Thing Flinger in the Vendo (VendoFlinger.cs); when these cannot be patched, it is simply not listed
            VendoFlinger.Patch(h);
            if (VendoFlinger.Patched) Applied += 5;
        }

        // 3.1: the disc's back-face grips and the pots' wall grips are not offered to a distance grab (today's behavior)
        static void BeforeDistanceGrab(Throwable target)
        {
            try { if (LevelBuilder.Active != null) F45Grips.SuspendNearOnly(target); } catch (Exception) { }
        }

        static void AfterDistanceGrab(InteractionHand __instance)
        {
            try { F45Grips.ResumeNearOnly(); } catch (Exception) { }
            if (LevelBuilder.Active != null) DistanceGrabFix.After(__instance);
        }

        static void BeforeFrag(FragExplosion __instance)
        {
            try { if (LevelBuilder.Active != null && __instance != null) Explosions.Note(__instance.transform.position); } catch (Exception) { }
        }

        static void BeforeTransition(SceneDef sceneDef)
        {
            try
            {
                string v = Registration.VariantOf(sceneDef);
                if (v != null)
                {
                    Plugin.Log.LogInfo($"[F45] {v}: scene transition requested; reading the cache");
                    CacheFiles.BeginPreload(v);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[F45] " + e);
            }
        }

        static readonly FieldInfo DescField = AccessTools.Field(typeof(SandboxGridItem), "_descriptionText");

        static void AfterGridSetScene(SandboxGridItem __instance, SceneDef sceneDef)
        {
            try
            {
                if (Plugin.CfgShortGridText.Value && Registration.VariantOf(sceneDef) != null && DescField != null)
                {
                    var t = DescField.GetValue(__instance) as TMP_Text;
                    if (t != null) t.text = "Sandbox Scene";
                }
#if !RELEASE
                Autotest.NoteGridItem(sceneDef);
#endif
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[F45] " + e);
            }
        }
    }
}
