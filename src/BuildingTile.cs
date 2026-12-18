// 4.3: while the first start converts the levels, the Hub's sandbox panel shows one placeholder tile, so a player who
// walks over to it sees that the mod is working. It is the panel's own grid item (its prefab, so the size and style
// match the levels next to it) on a black picture. It is not a level: no SceneDef, nothing registered, nothing saved.
// It cannot be selected: its SandboxGridItem (whose OnClick would open a level page for no level) is removed, and every
// button, event handler, and raycast target in it is switched off. A panel built later (the Hub loaded again) gets one
// too. When the conversion is done the tile goes and FirstRun.Activate adds the two levels in its place, in the same
// frame, so the player does not have to leave the Hub.
// 4.3.1: the tile says what is going on, in the grid item's own title and text (where a level shows its name and its
// grid description):
//   - converting: "Building F45-Redux" and the step the converter is on ("Step 3 of 10, Friendly 45", with a percent
//     only where the converter counts items, the textures), and a thin bar along the picture's bottom edge for the
//     steps done. Both change only when the converter reports something new.
//   - the levels are off (src\TileText.cs, Problem): a title that names the problem and a text that says the fix. It
//     stays until the game ends (or, for a registration that failed, until one succeeds).
// The tile goes only into panels of the Sandbox game mode, the panel the levels are listed in (4.3 put it into every
// SandboxPanel with levels, the Challenges Range's too).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Footlong;
using Footlong.Content;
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

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly FieldInfo prefabF = typeof(SandboxPanel).GetField("_sandboxGridItemPrefab", Any);
        static readonly FieldInfo contF = typeof(SandboxPanel).GetField("_sandboxGridContainer", Any);
        static readonly FieldInfo modeF = typeof(SandboxPanel).GetField("_sandboxGameMode", Any);
        static readonly FieldInfo titleF = typeof(BackgroundZoomButton).GetField("TitleText", Any);
        static readonly FieldInfo bgF = typeof(BackgroundZoomButton).GetField("Background", Any);
        static readonly FieldInfo descF = typeof(SandboxGridItem).GetField("_descriptionText", Any);

        /// <summary>one tile in one panel: its texts (the grid item's own, or one text on the picture when the grid
        /// item has no description field), and the progress bar</summary>
        internal sealed class Tile
        {
            internal GameObject Go;
            internal TMP_Text Title, Desc, Overlay;
            internal GameObject Bar;
            internal Image Backing;
            internal RectTransform Fill;
            internal int Shown = -1;          // the state version drawn
        }

        static bool running, warned;
        static int generation;
        static readonly List<Tile> tiles = new List<Tile>();
        static Sprite black;
        internal static int Shown, Removed;      // read by the self-test
        internal static IList<Tile> Tiles => tiles;

        // what the tiles say: written by the conversion and the failures, drawn by the poll when the version moved
        internal static Problem Problem { get; private set; }
        internal static string TitleNow = TileText.BuildingTitle, TextNow = TileText.LookingText;
        internal static float DoneNow;
        static int version, step, steps, done, total;
        static bool waiting;
        static Problem logged;

        /// <summary>the conversion has started: keep a tile in every sandbox panel until End</summary>
        internal static void Begin(MonoBehaviour host)
        {
            Problem = Problem.None;
            step = steps = done = total = 0;
            waiting = false;
            Set(TileText.BuildingTitle, TileText.LookingText, 0f);
            Run(host);
        }

        /// <summary>4.3.1: the converter's counted progress (FirstRun, every quarter second): the tile changes only when
        /// one of these did</summary>
        internal static void Progress(int step_, int steps_, string name, int done_, int total_)
        {
            if (Problem != Problem.None) return;
            if (step_ == step && steps_ == steps && done_ == done && total_ == total && !waiting) return;
            step = step_; steps = steps_; done = done_; total = total_; waiting = false;
            Set(TileText.BuildingTitle, TileText.Step(step, steps, name, done, total), TileText.Done(step, steps, done, total));
        }

        /// <summary>4.3.1: another copy of the game is converting, and this one waits for it</summary>
        internal static void Waiting()
        {
            if (Problem != Problem.None || waiting) return;
            waiting = true;
            Set(TileText.BuildingTitle, TileText.WaitingText, 0f);
        }

        /// <summary>4.3.1: the levels are off: every tile, the ones there and the ones to come, says why and how to fix
        /// it, until the game ends. The log's error line stays as it is.</summary>
        internal static void Fail(Problem p)
        {
            if (p == Problem.None) return;
            Problem = p;
            Set(TileText.Title(p), TileText.Text(p), 0f);
            Run(Plugin.Instance);
            if (tiles.Exists(t => t.Go != null)) LogProblem();
        }

        static void Set(string title, string text, float doneFraction)
        {
            TitleNow = title;
            TextNow = text;
            DoneNow = doneFraction;
            version++;
        }

        static void Run(MonoBehaviour host)
        {
            if (running || host == null) return;
            running = true;
            host.StartCoroutine(Keep(++generation));
        }

        /// <summary>the conversion is over (done), or the levels are registered after all: every tile goes at once</summary>
        internal static void End()
        {
            running = false;
            Problem = Problem.None;
            int n = 0;
            foreach (var t in tiles)
            {
                if (t.Go == null) continue;
                try { t.Go.SetActive(false); Object.Destroy(t.Go); n++; } catch (Exception) { }
            }
            tiles.Clear();
            Removed += n;
            if (n > 0) Plugin.Log.LogInfo($"[F45] the placeholder tile left the sandbox panel ({n})");
        }

        static void LogProblem()
        {
            if (logged == Problem) return;
            logged = Problem;
            Plugin.Log.LogInfo($"[F45] the Hub's sandbox panel shows a tile that says why the levels are off: {TitleNow}");
        }

        static IEnumerator Keep(int gen)
        {
            var wait = new WaitForSecondsRealtime(0.25f);
            int poll = 0;
            while (running && gen == generation)
            {
                try
                {
                    if (poll++ % 2 == 0) AddWhereMissing();      // new panels twice a second
                    foreach (var t in tiles) Draw(t);            // the text four times a second, when it changed
                }
                catch (Exception e)
                {
                    if (!warned) Plugin.Log.LogWarning("[F45] the sandbox panel's placeholder tile: " + e.Message);
                    warned = true;
                }
                wait.Reset();
                yield return wait;
            }
        }

        /// <summary>the panels the levels are listed in: the Sandbox game mode's (any panel, when that cannot be read)</summary>
        internal static bool IsSandboxPanel(SandboxPanel panel)
        {
            try
            {
                if (modeF == null) return true;
                if (!(modeF.GetValue(panel) is ExternalReference<GameModeDef> mode)) return true;
                var sandbox = ExternalReference<GameModeDef>.Create(Registration.SandboxModeRef).GetAsset();
                var own = mode.GetAsset();
                return sandbox == null || own == null || own == sandbox;
            }
            catch (Exception) { return true; }
        }

        static void AddWhereMissing()
        {
            tiles.RemoveAll(t => t.Go == null);
            if (prefabF == null || contF == null || titleF == null || bgF == null) return;
            foreach (var panel in Object.FindObjectsByType<SandboxPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (panel == null || !panel.gameObject.scene.IsValid() || !IsSandboxPanel(panel)) continue;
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
                Draw(tile);
                if (Shown++ == 0 && Problem == Problem.None) Plugin.Log.LogInfo("[F45] the Hub's sandbox panel shows a placeholder tile until the levels are converted");
                if (Problem != Problem.None) LogProblem();
            }
        }

        static void Draw(Tile t)
        {
            if (t.Go == null || t.Shown == version) return;
            t.Shown = version;
            if (t.Title != null && t.Desc != null)
            {
                t.Title.text = TitleNow;
                t.Desc.text = NoBreak(TextNow);
            }
            else if (t.Overlay != null) t.Overlay.text = TitleNow + "\n" + NoBreak(TextNow);
            if (t.Bar != null)
            {
                bool on = Problem == Problem.None && DoneNow > 0f;
                if (t.Bar.activeSelf != on) t.Bar.SetActive(on);
                if (on && t.Fill != null) t.Fill.anchorMax = new Vector2(Mathf.Clamp01(DoneNow), 1f);
            }
        }

        /// <summary>one line, shrunk to fit: the title of a level fills the tile's width with about 16 letters</summary>
        static void FitTitle(TMP_Text t)
        {
            float max = t.enableAutoSizing ? t.fontSizeMax : t.fontSize;
            if (max <= 1f) max = 36f;
            // 4.3.1 game run: the prefab's title autosizes from 72 and the tile's height holds it near 27 (a level's
            // name), so a floor at 40% of 72 (28.8) was above what the game's own titles use and a long title ran past both
            // edges. The floor is now 20% of the maximum (14.4), half of a level's title size: a title that fits is drawn
            // as large as a level's, a longer one shrinks to the width
            float min = max * 0.2f;
            if (t.enableAutoSizing && t.fontSizeMin > 0f) min = Mathf.Min(min, t.fontSizeMin);
            t.enableAutoSizing = true;
            t.fontSizeMax = max;
            t.fontSizeMin = min;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
        }

        /// <summary>wrapped, shrunk to fit: the game's own grid texts are one or two lines</summary>
        static void FitText(TMP_Text t)
        {
            float max = t.enableAutoSizing ? t.fontSizeMax : t.fontSize;
            if (max <= 1f) max = 24f;
            t.enableAutoSizing = true;
            t.fontSizeMax = max;
            t.fontSizeMin = max * 0.4f;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.richText = true;          // for <nobr>
        }

        /// <summary>4.3.1: "F45-Redux" is never broken at its hyphen (the game run showed "drop the F45-" / "Redux zip");
        /// TextMeshPro's no-break tag, since the font may have no non-breaking hyphen</summary>
        internal static string NoBreak(string text) => text?.Replace("F45-Redux", "<nobr>F45-Redux</nobr>");

        static Tile Make(SandboxGridItem prefab, Transform container)
        {
            var item = Object.Instantiate(prefab, container);
            var go = item.gameObject;
            go.name = TileName;
            var tile = new Tile { Go = go };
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
                if (title != null && desc != null)
                {
                    FitTitle(title);
                    FitText(desc);
                    tile.Title = title;
                    tile.Desc = desc;
                }
                else
                {
                    if (title != null) title.text = "";
                    if (desc != null) desc.text = "";
                }
                if (bg != null)
                {
                    bg.sprite = BlackSprite();
                    bg.color = Color.black;
                    // 4.3.1 game run: the tile still showed a light gray gradient behind white text (the grid item draws more
                    // than its Background). Every other picture in it is switched off (a Mask's own graphic stays, or its
                    // children would vanish), and a dark backing in the panel's look fills the picture's area under the
                    // texts and the bar
                    foreach (var g in go.GetComponentsInChildren<Graphic>(true))
                        if (g != bg && g != title && g != desc && !(g is TMP_Text) && g.GetComponent<Mask>() == null) g.enabled = false;
                    tile.Backing = MakeBacking(bg);
                    if (tile.Title == null)
                        tile.Overlay = OverlayText(bg, title);
                    MakeBar(tile, bg, go.transform);
                }
                go.transform.SetAsLastSibling();
                return tile;
            }
            catch (Exception)
            {
                Object.Destroy(go);
                throw;
            }
        }

        /// <summary>the grid item has no description field: both lines on the picture, in the title's font (as 4.3)</summary>
        static TMP_Text OverlayText(Image bg, TMP_Text title)
        {
            var tgo = new GameObject("F45 building text", typeof(RectTransform));
            tgo.layer = bg.gameObject.layer;
            var rt = (RectTransform)tgo.transform;
            rt.SetParent(bg.transform, false);
            rt.anchorMin = new Vector2(0.06f, 0.1f); rt.anchorMax = new Vector2(0.94f, 0.94f);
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
            t.textWrappingMode = TextWrappingModes.Normal;
            t.alignment = TextAlignmentOptions.Center;
            t.color = Color.white;
            t.raycastTarget = false;
            return t;
        }

        /// <summary>the tile's dark backing, darker than the panel around it (the panel is about 0.24 gray), so white
        /// letters read clearly: the first child of the picture, filling it, drawn before the texts and the bar</summary>
        internal static readonly Color BackingColor = new Color(0.11f, 0.11f, 0.11f, 1f);

        static Image MakeBacking(Image bg)
        {
            var bgo = new GameObject("F45 backing", typeof(RectTransform));
            bgo.layer = bg.gameObject.layer;
            var rt = (RectTransform)bgo.transform;
            rt.SetParent(bg.transform, false);
            rt.SetAsFirstSibling();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var im = bgo.AddComponent<Image>();
            im.color = BackingColor;
            im.raycastTarget = false;
            return im;
        }

        /// <summary>a thin bar along the tile's bottom edge: a dark track and a light part for the steps done. 4.3.1 game
        /// run: on the picture's own bottom edge it was never seen. The picture is larger than the tile and clipped by a
        /// mask above it (it zooms on hover), so its bottom edge is outside what the tile shows. The bar now hangs from
        /// that mask's object (else the tile itself), the area the player sees, drawn last in it</summary>
        static void MakeBar(Tile tile, Image bg, Transform root)
        {
            Transform area = root;
            for (var x = bg.transform; x != null; x = x.parent)
            {
                if (x.GetComponent<RectMask2D>() != null || x.GetComponent<Mask>() != null) { area = x; break; }
                if (x == root) break;
            }
            var track = new GameObject("F45 progress", typeof(RectTransform));
            track.layer = bg.gameObject.layer;
            var rt = (RectTransform)track.transform;
            rt.SetParent(area, false);
            rt.SetAsLastSibling();
            rt.anchorMin = new Vector2(0f, 0f); rt.anchorMax = new Vector2(1f, 0.04f);
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var ti = track.AddComponent<Image>();
            ti.color = new Color(0.22f, 0.22f, 0.22f, 1f);
            ti.raycastTarget = false;
            var fill = new GameObject("F45 progress done", typeof(RectTransform));
            fill.layer = bg.gameObject.layer;
            var frt = (RectTransform)fill.transform;
            frt.SetParent(rt, false);
            frt.anchorMin = Vector2.zero; frt.anchorMax = new Vector2(0f, 1f);
            frt.offsetMin = Vector2.zero; frt.offsetMax = Vector2.zero;
            var fi = fill.AddComponent<Image>();
            fi.color = new Color(0.85f, 0.85f, 0.85f, 1f);
            fi.raycastTarget = false;
            track.SetActive(false);
            tile.Bar = track;
            tile.Fill = frt;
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
