#nullable enable
using System;
using System.IO;
using Rils.Unity;
using RilsForUnity.Demo;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RilsForUnity.Tools
{
    /// One-click generator for the minimal `mini_game` UI textures, prefabs, and playable scene.
    internal static class MiniGameDemoBuilder
    {
        private const string ManifestPath = "Assets/RilsCrates/mini_game/rils.toml";
        private const string TexturesDir = "Assets/Res/Textures";
        private const string PrefabsDir = "Assets/Res/Prefabs";
        private const string ScenePath = "Assets/Scenes/MiniGameDemo.unity";

        [MenuItem("Rils/Internal/Build MiniGame Demo Assets & Scene", priority = 210)]
        internal static void BuildAll()
        {
            EnsureFolder("Assets/Res");
            EnsureFolder(TexturesDir);
            EnsureFolder(PrefabsDir);
            EnsureFolder("Assets/Scenes");

            Sprite cardSprite = GenerateRoundedRectSprite($"{TexturesDir}/ui_card.png", 64, 14f, 16);
            Sprite buttonSprite = GenerateRoundedRectSprite($"{TexturesDir}/ui_button.png", 64, 12f, 14);
            Sprite barSprite = GenerateRoundedRectSprite($"{TexturesDir}/ui_bar.png", 32, 8f, 8);
            Sprite orbSprite = GenerateGlowOrbSprite($"{TexturesDir}/ui_orb.png", 128);

            AssetDatabase.ImportAsset(ManifestPath, ImportAssetOptions.ForceUpdate);
            RilsEntryAsset? gameFlowEntry = FindEntry(ManifestPath, "GameFlow");
            RilsEntryAsset? uiPanelsEntry = FindEntry(ManifestPath, "UiPanels");
            if (gameFlowEntry == null || uiPanelsEntry == null)
            {
                Debug.LogError(
                    $"[MiniGameDemo] Could not load RilsEntryAsset 'GameFlow'/'UiPanels' from '{ManifestPath}'. " +
                    "Ensure Assets/RilsCrates/mini_game imported cleanly first.");
                return;
            }

            Font? uiFont = LoadDefaultFont();

            GameObject titlePrefab = SavePanelPrefab(
                $"{PrefabsDir}/UI_TitlePanel.prefab",
                () => BuildTitlePanel(cardSprite, buttonSprite, uiFont));
            GameObject hudPrefab = SavePanelPrefab(
                $"{PrefabsDir}/UI_HudPanel.prefab",
                () => BuildHudPanel(cardSprite, barSprite, orbSprite, uiFont));
            GameObject resultPrefab = SavePanelPrefab(
                $"{PrefabsDir}/UI_ResultPanel.prefab",
                () => BuildResultPanel(cardSprite, buttonSprite, uiFont));

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.10f, 0.15f, 1f);
            cam.orthographic = true;

            // EventSystem
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            esGo.AddComponent<StandaloneInputModule>();

            // Root Canvas
            var canvasGo = new GameObject("MiniGameCanvas");
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            var titleInstance = (GameObject)PrefabUtility.InstantiatePrefab(titlePrefab, canvasGo.transform);
            var hudInstance = (GameObject)PrefabUtility.InstantiatePrefab(hudPrefab, canvasGo.transform);
            var resultInstance = (GameObject)PrefabUtility.InstantiatePrefab(resultPrefab, canvasGo.transform);

            // Attach RilsBehaviours on Canvas root
            RilsBehaviour flowBehaviour = canvasGo.AddComponent<RilsBehaviour>();
            BindEntry(flowBehaviour, gameFlowEntry);

            RilsBehaviour uiBehaviour = canvasGo.AddComponent<RilsBehaviour>();
            BindEntry(uiBehaviour, uiPanelsEntry);
            SetObjectOverrides(uiBehaviour, new (string Name, UnityEngine.Object? Target)[]
            {
                ("title_panel", titleInstance),
                ("hud_panel", hudInstance),
                ("result_panel", resultInstance),
                ("title_start_btn", FindChild<RectTransform>(titleInstance, "Card/StartButton")),
                ("orb_rect", FindChild<RectTransform>(hudInstance, "PlayArea/OrbButton")),
                ("orb_image", FindChild<Image>(hudInstance, "PlayArea/OrbButton")),
                ("score_rect", FindChild<RectTransform>(hudInstance, "TopBar/ScoreText")),
                ("score_text", FindChild<Text>(hudInstance, "TopBar/ScoreText")),
                ("combo_text", FindChild<Text>(hudInstance, "TopBar/ComboText")),
                ("timer_text", FindChild<Text>(hudInstance, "TopBar/TimerText")),
                ("timer_slider", FindChild<Slider>(hudInstance, "TopBar/TimerSlider")),
                ("result_card", FindChild<RectTransform>(resultInstance, "Card")),
                ("result_score_text", FindChild<Text>(resultInstance, "Card/ResultScoreText")),
                ("result_best_text", FindChild<Text>(resultInstance, "Card/ResultBestText")),
            });

            hudInstance.SetActive(false);
            resultInstance.SetActive(false);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[MiniGameDemo] Built textures, prefabs, and playable scene at '{ScenePath}'. Press Play to test!");
        }

        private static GameObject BuildTitlePanel(Sprite cardSprite, Sprite buttonSprite, Font? font)
        {
            var root = CreateStretchPanel("UI_TitlePanel", new Color(0f, 0f, 0f, 0f));

            var card = CreateImage("Card", root.transform, cardSprite, new Color(0.14f, 0.17f, 0.24f, 0.96f), Image.Type.Sliced);
            var cardRect = card.GetComponent<RectTransform>();
            cardRect.sizeDelta = new Vector2(460f, 300f);

            var title = CreateText("TitleText", card.transform, "PULSE ORB", 44, FontStyle.Bold, Color.white, font);
            title.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 64f);
            title.GetComponent<RectTransform>().sizeDelta = new Vector2(400f, 64f);

            var btn = CreateEventButton(
                "StartButton",
                card.transform,
                "START",
                "mini_game/ui_start",
                buttonSprite,
                new Color(0.22f, 0.62f, 0.98f, 1f),
                new Vector2(220f, 60f),
                new Vector2(0f, -48f),
                font);
            btn.GetComponent<Image>().type = Image.Type.Sliced;

            return root;
        }

        private static GameObject BuildHudPanel(Sprite cardSprite, Sprite barSprite, Sprite orbSprite, Font? font)
        {
            var root = CreateStretchPanel("UI_HudPanel", new Color(0f, 0f, 0f, 0f));

            // Top bar
            var topBar = CreateImage("TopBar", root.transform, cardSprite, new Color(0.12f, 0.15f, 0.21f, 0.90f), Image.Type.Sliced);
            var topRect = topBar.GetComponent<RectTransform>();
            topRect.anchorMin = new Vector2(0.5f, 1f);
            topRect.anchorMax = new Vector2(0.5f, 1f);
            topRect.pivot = new Vector2(0.5f, 1f);
            topRect.anchoredPosition = new Vector2(0f, -20f);
            topRect.sizeDelta = new Vector2(760f, 88f);

            var scoreText = CreateText("ScoreText", topBar.transform, "0", 36, FontStyle.Bold, Color.white, font);
            scoreText.alignment = TextAnchor.MiddleLeft;
            var scoreRect = scoreText.GetComponent<RectTransform>();
            scoreRect.anchoredPosition = new Vector2(-260f, 8f);
            scoreRect.sizeDelta = new Vector2(200f, 48f);

            var comboText = CreateText("ComboText", topBar.transform, "", 20, FontStyle.Bold, new Color(1f, 0.86f, 0.35f, 1f), font);
            comboText.alignment = TextAnchor.MiddleCenter;
            var comboRect = comboText.GetComponent<RectTransform>();
            comboRect.anchoredPosition = new Vector2(0f, 12f);
            comboRect.sizeDelta = new Vector2(220f, 36f);

            var timerText = CreateText("TimerText", topBar.transform, "15.0s", 26, FontStyle.Bold, new Color(0.75f, 0.86f, 1f, 1f), font);
            timerText.alignment = TextAnchor.MiddleRight;
            var timerRect = timerText.GetComponent<RectTransform>();
            timerRect.anchoredPosition = new Vector2(260f, 8f);
            timerRect.sizeDelta = new Vector2(180f, 40f);

            // Timer Slider
            var sliderGo = new GameObject("TimerSlider", typeof(RectTransform), typeof(Slider));
            sliderGo.transform.SetParent(topBar.transform, false);
            var sliderRect = sliderGo.GetComponent<RectTransform>();
            sliderRect.anchoredPosition = new Vector2(0f, -24f);
            sliderRect.sizeDelta = new Vector2(700f, 14f);

            var bg = CreateImage("Background", sliderGo.transform, barSprite, new Color(0.20f, 0.24f, 0.32f, 1f), Image.Type.Sliced);
            StretchFull(bg.GetComponent<RectTransform>());

            var fillArea = new GameObject("Fill Area", typeof(RectTransform));
            fillArea.transform.SetParent(sliderGo.transform, false);
            StretchFull(fillArea.GetComponent<RectTransform>());

            var fill = CreateImage("Fill", fillArea.transform, barSprite, new Color(0.26f, 0.78f, 0.98f, 1f), Image.Type.Sliced);
            StretchFull(fill.GetComponent<RectTransform>());

            var slider = sliderGo.GetComponent<Slider>();
            slider.interactable = false;
            slider.transition = Selectable.Transition.None;
            slider.fillRect = fill.GetComponent<RectTransform>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 1f;

            // Play area with interactive orb
            var playArea = new GameObject("PlayArea", typeof(RectTransform));
            playArea.transform.SetParent(root.transform, false);
            StretchFull(playArea.GetComponent<RectTransform>());

            var orbGo = new GameObject("OrbButton", typeof(RectTransform), typeof(Image), typeof(Button), typeof(RilsUiButtonBridge));
            orbGo.transform.SetParent(playArea.transform, false);
            var orbRect = orbGo.GetComponent<RectTransform>();
            orbRect.sizeDelta = new Vector2(132f, 132f);
            orbRect.anchoredPosition = Vector2.zero;

            var orbImg = orbGo.GetComponent<Image>();
            orbImg.sprite = orbSprite;
            orbImg.color = new Color(0.24f, 0.72f, 1f, 1f);

            var orbBtn = orbGo.GetComponent<Button>();
            orbBtn.targetGraphic = orbImg;
            orbBtn.transition = Selectable.Transition.None;
            orbGo.GetComponent<RilsUiButtonBridge>().EventName = "mini_game/ui_orb_hit";

            return root;
        }

        private static GameObject BuildResultPanel(Sprite cardSprite, Sprite buttonSprite, Font? font)
        {
            var root = CreateStretchPanel("UI_ResultPanel", new Color(0f, 0f, 0f, 0.45f));

            var card = CreateImage("Card", root.transform, cardSprite, new Color(0.14f, 0.17f, 0.24f, 0.98f), Image.Type.Sliced);
            card.GetComponent<RectTransform>().sizeDelta = new Vector2(460f, 320f);

            var heading = CreateText("HeadingText", card.transform, "ROUND COMPLETE", 28, FontStyle.Bold, new Color(0.75f, 0.86f, 1f, 1f), font);
            heading.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 96f);
            heading.GetComponent<RectTransform>().sizeDelta = new Vector2(400f, 44f);

            var scoreText = CreateText("ResultScoreText", card.transform, "SCORE  0", 40, FontStyle.Bold, Color.white, font);
            scoreText.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, 30f);
            scoreText.GetComponent<RectTransform>().sizeDelta = new Vector2(400f, 54f);

            var bestText = CreateText("ResultBestText", card.transform, "BEST  0", 22, FontStyle.Normal, new Color(1f, 0.86f, 0.35f, 1f), font);
            bestText.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -18f);
            bestText.GetComponent<RectTransform>().sizeDelta = new Vector2(400f, 34f);

            CreateEventButton(
                "RetryButton",
                card.transform,
                "RETRY",
                "mini_game/ui_retry",
                buttonSprite,
                new Color(0.22f, 0.68f, 0.44f, 1f),
                new Vector2(170f, 52f),
                new Vector2(-98f, -92f),
                font);

            CreateEventButton(
                "TitleButton",
                card.transform,
                "TITLE",
                "mini_game/ui_title",
                buttonSprite,
                new Color(0.32f, 0.36f, 0.46f, 1f),
                new Vector2(170f, 52f),
                new Vector2(98f, -92f),
                font);

            return root;
        }

        private static GameObject SavePanelPrefab(string assetPath, Func<GameObject> create)
        {
            GameObject go = create();
            try
            {
                return PrefabUtility.SaveAsPrefabAsset(go, assetPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static GameObject CreateStretchPanel(string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            StretchFull(go.GetComponent<RectTransform>());
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = color.a > 0.01f;
            return go;
        }

        private static GameObject CreateImage(
            string name,
            Transform parent,
            Sprite sprite,
            Color color,
            Image.Type type)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.type = type;
            return go;
        }

        private static Text CreateText(
            string name,
            Transform parent,
            string content,
            int fontSize,
            FontStyle style,
            Color color,
            Font? font)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.text = content;
            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = color;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            if (font != null) text.font = font;
            return text;
        }

        private static GameObject CreateEventButton(
            string name,
            Transform parent,
            string label,
            string eventName,
            Sprite sprite,
            Color color,
            Vector2 size,
            Vector2 pos,
            Font? font)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(RilsUiButtonBridge));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = size;
            rect.anchoredPosition = pos;

            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
            img.color = color;

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            go.GetComponent<RilsUiButtonBridge>().EventName = eventName;

            var txt = CreateText("Label", go.transform, label, 22, FontStyle.Bold, Color.white, font);
            StretchFull(txt.GetComponent<RectTransform>());

            return go;
        }

        private static void StretchFull(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static T? FindChild<T>(GameObject root, string relativePath) where T : Component
        {
            Transform? t = root.transform.Find(relativePath);
            return t != null ? t.GetComponent<T>() : null;
        }

        private static RilsEntryAsset? FindEntry(string manifestAssetPath, string entryId)
        {
            foreach (UnityEngine.Object obj in AssetDatabase.LoadAllAssetsAtPath(manifestAssetPath))
            {
                if (obj is RilsEntryAsset entry &&
                    (string.Equals(entry.EntryId, entryId, StringComparison.Ordinal)
                     || entry.EntryId.EndsWith("::" + entryId, StringComparison.Ordinal)))
                {
                    return entry;
                }
            }
            return null;
        }

        private static void BindEntry(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            var so = new SerializedObject(behaviour);
            so.FindProperty("_entry").objectReferenceValue = entry;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetObjectOverrides(
            RilsBehaviour behaviour,
            (string Name, UnityEngine.Object? Target)[] overrides)
        {
            var so = new SerializedObject(behaviour);
            SerializedProperty list = so.FindProperty("_serializedFields");
            list.ClearArray();
            for (int i = 0; i < overrides.Length; i++)
            {
                list.InsertArrayElementAtIndex(i);
                SerializedProperty item = list.GetArrayElementAtIndex(i);
                item.FindPropertyRelative("Name").stringValue = overrides[i].Name;
                item.FindPropertyRelative("HasOverride").boolValue = true;
                item.FindPropertyRelative("IsOptionNone").boolValue = overrides[i].Target == null;
                item.FindPropertyRelative("ObjectValue").objectReferenceValue = overrides[i].Target;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Sprite GenerateRoundedRectSprite(string assetPath, int size, float radius, int sliceBorder)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float half = (size - 1) * 0.5f;
            float inner = half - radius;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(x - half) - inner);
                    float dy = Mathf.Max(0f, Mathf.Abs(y - half) - inner);
                    float dist = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float alpha = Mathf.Clamp01(0.5f - dist);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            tex.Apply();
            File.WriteAllBytes(Path.GetFullPath(assetPath), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spriteBorder = new Vector4(sliceBorder, sliceBorder, sliceBorder, sliceBorder);
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
        }

        private static Sprite GenerateGlowOrbSprite(string assetPath, int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = (x - half) / half;
                    float ny = (y - half) / half;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float core = Mathf.Clamp01((0.72f - d) * 14f);
                    float glow = Mathf.Pow(Mathf.Clamp01(1f - d), 2.2f) * 0.65f;
                    float highlight = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Sqrt((nx + 0.22f) * (nx + 0.22f) + (ny - 0.22f) * (ny - 0.22f)) * 1.8f), 2.0f) * 0.45f;
                    float alpha = Mathf.Clamp01(Mathf.Max(core, glow));
                    float lum = Mathf.Clamp01(0.88f + highlight);
                    tex.SetPixel(x, y, new Color(lum, lum, lum, alpha));
                }
            }
            tex.Apply();
            File.WriteAllBytes(Path.GetFullPath(assetPath), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
        }

        private static Font? LoadDefaultFont()
        {
            Font? font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null)
            {
                font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            return font;
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/') ?? "Assets";
            string name = Path.GetFileName(assetPath);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
