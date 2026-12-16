// 4.3: while the first start converts the levels, the Hub's sandbox panel shows one placeholder tile, so a player who
// walks over to it sees that the mod is working. It is the panel's own grid item (its prefab, so the size and style
// match the levels next to it) with a black picture and two lines of text on it, "F45-Redux building," and "please
// wait...". It is not a level: no SceneDef, nothing registered, nothing saved. It cannot be selected: its
// SandboxGridItem (whose OnClick would open a level page for no level) is removed, and every button, event handler,
// and raycast target in it is switched off. A panel built later (the Hub loaded again) gets one too. When the conversion
// is done the tile goes and FirstRun.Activate adds the two levels in its place, in the same frame. When the conversion
// fails, the tile goes and the error line stays as it was.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Footlong;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace F45Redux
{
    internal static class BuildingTile
    {
        internal const string TileName = "F45 building tile";
        internal const string Text = "F45-Redux building,\nplease wait...";

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly FieldInfo prefabF = typeof(SandboxPanel).GetField("_sandboxGridItemPrefab", Any);
        static readonly FieldInfo contF = typeof(SandboxPanel).GetField("_sandboxGridContainer", Any);
        static readonly FieldInfo titleF = typeof(BackgroundZoomButton).GetField("TitleText", Any);
        static readonly FieldInfo bgF = typeof(BackgroundZoomButton).GetField("Background", Any);
        static readonly FieldInfo descF = typeof(SandboxGridItem).GetField("_descriptionText", Any);

        static bool active, warned;
        static readonly List<GameObject> tiles = new List<GameObject>();
        static Sprite black;
        internal static int Shown, Removed;      // read by the self-test

        /// <summary>the conversion has started: keep a tile in every sandbox panel until End</summary>
        internal static void Begin(MonoBehaviour host)
        {
            if (active || host == null) return;
            active = true;
            host.StartCoroutine(Keep());
        }

        /// <summary>the conversion is over (done or failed): every tile goes at once</summary>
        internal static void End()
        {
            active = false;
            int n = 0;
            foreach (var t in tiles)
            {
                if (t == null) continue;
                try { t.SetActive(false); Object.Destroy(t); n++; } catch (Exception) { }
            }
            tiles.Clear();
            Removed += n;
            if (n > 0) Plugin.Log.LogInfo($"[F45] the placeholder tile left the sandbox panel ({n})");
        }

        static IEnumerator Keep()
        {
            while (active)
            {
                try { AddWhereMissing(); }
                catch (Exception e)
                {
                    if (!warned) Plugin.Log.LogWarning("[F45] the sandbox panel's placeholder tile: " + e.Message);
                    warned = true;
                }
                yield return new WaitForSecondsRealtime(0.5f);
            }
        }

        static void AddWhereMissing()
        {
            if (prefabF == null || contF == null || titleF == null || bgF == null) return;
            foreach (var panel in Object.FindObjectsByType<SandboxPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (panel == null || !panel.gameObject.scene.IsValid()) continue;
                var prefab = prefabF.GetValue(panel) as SandboxGridItem;
                var container = contF.GetValue(panel) as Transform;
                if (prefab == null || container == null) continue;
                // the panel's Awake fills the grid with the game's levels; a tile put in before would stand first
                bool filled = false, has = false;
                foreach (Transform c in container)
                {
                    if (c == null) continue;
                    if (c.name == TileName) has = true;
                    else if (c.GetComponent<SandboxGridItem>() != null) filled = true;
                }
                if (has || !filled) continue;
                var tile = Make(prefab, container);
                if (tile == null) continue;
                tiles.Add(tile);
                if (Shown++ == 0) Plugin.Log.LogInfo("[F45] the Hub's sandbox panel shows a placeholder tile until the levels are converted");
            }
        }

        static GameObject Make(SandboxGridItem prefab, Transform container)
        {
            var item = Object.Instantiate(prefab, container);
            var go = item.gameObject;
            go.name = TileName;
            try
            {
                var title = titleF.GetValue(item) as TMP_Text;
                var bg = bgF.GetValue(item) as Image;
                var desc = descF != null ? descF.GetValue(item) as TMP_Text : null;
                // not selectable: the grid item's OnClick would open a page for no level, so it goes, and nothing in the
                // tile takes a pointer (buttons and event handlers off, no raycast targets, no colliders)
                try { Object.DestroyImmediate(item); } catch (Exception) { item.enabled = false; }
                foreach (var b in go.GetComponentsInChildren<Behaviour>(true))
                    if (b is Selectable || b is EventTrigger || b is IEventSystemHandler) b.enabled = false;
                foreach (var g in go.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false;
                if (title != null) title.text = "";
                if (desc != null) desc.text = "";
                if (bg != null)
                {
                    bg.sprite = BlackSprite();
                    bg.color = Color.black;
                    // the two lines on the picture, in the tile's own font
                    var tgo = new GameObject("F45 building text", typeof(RectTransform));
                    tgo.layer = bg.gameObject.layer;
                    var rt = (RectTransform)tgo.transform;
                    rt.SetParent(bg.transform, false);
                    rt.anchorMin = new Vector2(0.06f, 0.06f); rt.anchorMax = new Vector2(0.94f, 0.94f);
                    rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                    var t = tgo.AddComponent<TextMeshProUGUI>();
                    if (title != null)
                    {
                        if (title.font != null) t.font = title.font;
                        if (title.fontSharedMaterial != null) t.fontSharedMaterial = title.fontSharedMaterial;
                        t.fontStyle = title.fontStyle;
                    }
                    float size = title != null && title.fontSize > 1f ? title.fontSize : 36f;
                    t.enableAutoSizing = true;
                    t.fontSizeMax = size;
                    t.fontSizeMin = size * 0.25f;
                    t.fontSize = size;
                    t.textWrappingMode = TextWrappingModes.NoWrap;
                    t.alignment = TextAlignmentOptions.Center;
                    t.color = Color.white;
                    t.raycastTarget = false;
                    t.text = Text;
                }
                go.transform.SetAsLastSibling();
                return go;
            }
            catch (Exception)
            {
                Object.Destroy(go);
                throw;
            }
        }

        static Sprite BlackSprite()
        {
            if (black != null) return black;
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "F45 building tile" };
            var px = new Color32[16];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(0, 0, 0, 255);
            tex.SetPixels32(px);
            tex.Apply(false, true);
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            black = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            black.name = "F45 building tile";
            black.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return black;
        }
    }
}
