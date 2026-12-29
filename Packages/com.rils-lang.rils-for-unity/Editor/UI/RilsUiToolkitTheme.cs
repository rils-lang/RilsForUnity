#nullable enable
using UnityEditor;
using UnityEngine.UIElements;

namespace Rils.Unity.Editor
{
    /// Loads and applies the shared UI Toolkit stylesheet and dark/light theme class
    /// for all RilsForUnity editor windows (`RilsDashboardWindow`, `RilsSettingsWindow`).
    internal static class RilsUiToolkitTheme
    {
        private const string StylesheetAssetPath =
            "Packages/com.rils-lang.rils-for-unity/Editor/UI/RilsWorkbench.uss";

        internal static void Apply(VisualElement root)
        {
            root.AddToClassList("rils-root");
            root.RemoveFromClassList("rils-dark");
            root.RemoveFromClassList("rils-light");
            root.AddToClassList(EditorGUIUtility.isProSkin ? "rils-dark" : "rils-light");

            StyleSheet? sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylesheetAssetPath);
            if (sheet != null && !root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }
        }

        internal static Label CreateBadge(string text, string? variantClass = null)
        {
            var badge = new Label(text);
            badge.AddToClassList("rils-badge");
            if (!string.IsNullOrEmpty(variantClass))
            {
                badge.AddToClassList(variantClass!);
            }
            return badge;
        }
    }
}
