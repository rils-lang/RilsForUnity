#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Rils.Unity.Editor
{
    /// UI Toolkit dropdown popup for selecting a `RilsProjectAsset` crate by its dynamic
    /// `[project].name` and real asset path, with live search and keyboard navigation.
    internal sealed class RilsCratePickerPopup : EditorWindow
    {
        private readonly struct CrateEntry
        {
            internal readonly RilsProjectAsset? Asset;
            internal readonly string DisplayName;
            internal readonly string AssetPath;
            internal readonly string Badge;
            internal readonly bool IsNone;

            internal CrateEntry(
                RilsProjectAsset? asset,
                string displayName,
                string assetPath,
                string badge,
                bool isNone)
            {
                Asset = asset;
                DisplayName = displayName;
                AssetPath = assetPath;
                Badge = badge;
                IsNone = isNone;
            }
        }

        private readonly List<CrateEntry> _allEntries = new List<CrateEntry>();
        private readonly List<CrateEntry> _filteredEntries = new List<CrateEntry>();
        private readonly List<VisualElement> _rowElements = new List<VisualElement>();

        private RilsProjectAsset? _current;
        private Action<RilsProjectAsset?>? _onSelected;
        private ToolbarSearchField? _searchField;
        private ScrollView? _scrollView;
        private Label? _emptyLabel;
        private Label? _countLabel;
        private int _highlightedIndex = -1;
        private int _hoveredIndex = -1;
        private bool _uiBuilt;

        internal static void Show(
            Rect activatorScreenRect,
            RilsProjectAsset? current,
            bool allowNone,
            string? excludeAssetPath,
            Action<RilsProjectAsset?> onSelected)
        {
            var popup = CreateInstance<RilsCratePickerPopup>();
            popup.Initialize(current, allowNone, excludeAssetPath, onSelected);

            float width = Mathf.Clamp(activatorScreenRect.width, 320f, 480f);
            float contentHeight = 40f + popup._allEntries.Count * 42f + 26f;
            float height = Mathf.Clamp(contentHeight, 130f, 340f);
            popup.ShowAsDropDown(activatorScreenRect, new Vector2(width, height));
        }

        private void Initialize(
            RilsProjectAsset? current,
            bool allowNone,
            string? excludeAssetPath,
            Action<RilsProjectAsset?> onSelected)
        {
            _current = current;
            _onSelected = onSelected;
            _allEntries.Clear();

            if (allowNone)
            {
                _allEntries.Add(new CrateEntry(
                    asset: null,
                    displayName: "None",
                    assetPath: "Clear crate reference",
                    badge: string.Empty,
                    isNone: true));
            }

            List<RilsProjectAsset> crates = RilsProjectAssetDrawer.FindAllCrateAssets();
            foreach (RilsProjectAsset crate in crates)
            {
                string assetPath = AssetDatabase.GetAssetPath(crate);
                if (!string.IsNullOrEmpty(excludeAssetPath)
                    && string.Equals(assetPath, excludeAssetPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string displayName = RilsProjectAssetDrawer.GetDisplayName(crate);
                string badge = crate.HasEntries
                    ? "entry"
                    : !string.IsNullOrEmpty(crate.EntrySourcePath)
                        ? "library"
                        : "config";
                _allEntries.Add(new CrateEntry(
                    asset: crate,
                    displayName: displayName,
                    assetPath: assetPath,
                    badge: badge,
                    isNone: false));
            }

            if (_uiBuilt)
            {
                ApplyFilter(_searchField?.value);
            }
        }

        private void CreateGUI()
        {
            if (_uiBuilt) return;
            _uiBuilt = true;

            bool dark = EditorGUIUtility.isProSkin;
            Color bgColor = dark ? new Color(0.17f, 0.17f, 0.17f) : new Color(0.91f, 0.91f, 0.91f);
            Color headerColor = dark ? new Color(0.14f, 0.14f, 0.14f) : new Color(0.84f, 0.84f, 0.84f);
            Color borderColor = dark ? new Color(0.09f, 0.09f, 0.09f) : new Color(0.62f, 0.62f, 0.62f);
            Color mutedText = dark ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.36f, 0.36f, 0.36f);

            VisualElement root = rootVisualElement;
            root.style.flexGrow = 1f;
            root.style.flexDirection = FlexDirection.Column;
            root.style.backgroundColor = bgColor;
            root.style.borderTopWidth = 1f;
            root.style.borderBottomWidth = 1f;
            root.style.borderLeftWidth = 1f;
            root.style.borderRightWidth = 1f;
            root.style.borderTopColor = borderColor;
            root.style.borderBottomColor = borderColor;
            root.style.borderLeftColor = borderColor;
            root.style.borderRightColor = borderColor;

            // Search header
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.paddingLeft = 6f;
            header.style.paddingRight = 6f;
            header.style.paddingTop = 6f;
            header.style.paddingBottom = 6f;
            header.style.backgroundColor = headerColor;
            header.style.borderBottomWidth = 1f;
            header.style.borderBottomColor = borderColor;

            _searchField = new ToolbarSearchField();
            _searchField.style.flexGrow = 1f;
            _searchField.style.width = StyleKeyword.Auto;
            _searchField.RegisterValueChangedCallback(evt => ApplyFilter(evt.newValue));
            header.Add(_searchField);
            root.Add(header);

            // Scrollable crate list
            _scrollView = new ScrollView(ScrollViewMode.Vertical);
            _scrollView.style.flexGrow = 1f;
            _scrollView.style.paddingTop = 3f;
            _scrollView.style.paddingBottom = 3f;
            root.Add(_scrollView);

            _emptyLabel = new Label("No matching Rils crates found");
            _emptyLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _emptyLabel.style.color = mutedText;
            _emptyLabel.style.paddingTop = 18f;
            _emptyLabel.style.paddingBottom = 18f;
            _emptyLabel.style.display = DisplayStyle.None;
            _scrollView.Add(_emptyLabel);

            // Footer hint bar
            var footer = new VisualElement();
            footer.style.flexDirection = FlexDirection.Row;
            footer.style.justifyContent = Justify.SpaceBetween;
            footer.style.alignItems = Align.Center;
            footer.style.paddingLeft = 8f;
            footer.style.paddingRight = 8f;
            footer.style.paddingTop = 3f;
            footer.style.paddingBottom = 4f;
            footer.style.backgroundColor = headerColor;
            footer.style.borderTopWidth = 1f;
            footer.style.borderTopColor = borderColor;

            _countLabel = new Label();
            _countLabel.style.fontSize = 10f;
            _countLabel.style.color = mutedText;
            footer.Add(_countLabel);

            var keyHint = new Label("↑↓ Navigate  ·  Enter Select  ·  Esc Close");
            keyHint.style.fontSize = 10f;
            keyHint.style.color = mutedText;
            footer.Add(keyHint);
            root.Add(footer);

            root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);

            ApplyFilter(string.Empty);
            root.schedule.Execute(() => _searchField?.Focus());
        }

        private void ApplyFilter(string? query)
        {
            string trimmed = query?.Trim() ?? string.Empty;
            _filteredEntries.Clear();
            foreach (CrateEntry entry in _allEntries)
            {
                if (trimmed.Length == 0
                    || entry.DisplayName.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0
                    || entry.AssetPath.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _filteredEntries.Add(entry);
                }
            }

            _hoveredIndex = -1;
            _highlightedIndex = FindInitialHighlightIndex();
            RebuildRows();
        }

        private int FindInitialHighlightIndex()
        {
            if (_filteredEntries.Count == 0) return -1;
            for (int i = 0; i < _filteredEntries.Count; i++)
            {
                CrateEntry entry = _filteredEntries[i];
                if (_current == null ? entry.IsNone : entry.Asset == _current)
                {
                    return i;
                }
            }
            return 0;
        }

        private void RebuildRows()
        {
            if (_scrollView == null || _emptyLabel == null || _countLabel == null) return;

            foreach (VisualElement row in _rowElements)
            {
                row.RemoveFromHierarchy();
            }
            _rowElements.Clear();

            bool empty = _filteredEntries.Count == 0;
            _emptyLabel.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;

            int crateCount = 0;
            for (int i = 0; i < _filteredEntries.Count; i++)
            {
                CrateEntry entry = _filteredEntries[i];
                if (!entry.IsNone) crateCount++;

                VisualElement row = CreateRowElement(entry, i);
                _rowElements.Add(row);
                _scrollView.Add(row);
            }

            _countLabel.text = crateCount == 1 ? "1 crate" : $"{crateCount} crates";
            UpdateRowVisualStates();
        }

        private VisualElement CreateRowElement(CrateEntry entry, int index)
        {
            bool dark = EditorGUIUtility.isProSkin;
            Color primaryText = dark ? new Color(0.88f, 0.88f, 0.88f) : new Color(0.12f, 0.12f, 0.12f);
            Color secondaryText = dark ? new Color(0.60f, 0.60f, 0.60f) : new Color(0.38f, 0.38f, 0.38f);
            Color badgeBg = dark ? new Color(0.17f, 0.29f, 0.42f, 0.9f) : new Color(0.76f, 0.85f, 0.95f, 0.95f);
            Color badgeText = dark ? new Color(0.68f, 0.85f, 1.0f) : new Color(0.10f, 0.30f, 0.50f);

            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Column;
            row.style.paddingLeft = 8f;
            row.style.paddingRight = 8f;
            row.style.paddingTop = 5f;
            row.style.paddingBottom = 5f;
            row.style.marginLeft = 3f;
            row.style.marginRight = 3f;
            row.style.marginTop = 1f;
            row.style.marginBottom = 1f;
            row.style.borderTopLeftRadius = 3f;
            row.style.borderTopRightRadius = 3f;
            row.style.borderBottomLeftRadius = 3f;
            row.style.borderBottomRightRadius = 3f;
            row.tooltip = entry.AssetPath;

            var topLine = new VisualElement();
            topLine.style.flexDirection = FlexDirection.Row;
            topLine.style.alignItems = Align.Center;
            topLine.style.justifyContent = Justify.SpaceBetween;

            bool isSelected = _current == null ? entry.IsNone : entry.Asset == _current;
            var nameLabel = new Label(isSelected ? $"✓  {entry.DisplayName}" : entry.DisplayName);
            nameLabel.style.unityFontStyleAndWeight = entry.IsNone ? FontStyle.Italic : FontStyle.Bold;
            nameLabel.style.fontSize = 12f;
            nameLabel.style.color = primaryText;
            nameLabel.style.overflow = Overflow.Hidden;
            nameLabel.style.textOverflow = TextOverflow.Ellipsis;
            nameLabel.style.whiteSpace = WhiteSpace.NoWrap;
            nameLabel.style.flexShrink = 1f;
            topLine.Add(nameLabel);

            if (!string.IsNullOrEmpty(entry.Badge))
            {
                var badgeLabel = new Label(entry.Badge);
                badgeLabel.style.fontSize = 10f;
                badgeLabel.style.paddingLeft = 5f;
                badgeLabel.style.paddingRight = 5f;
                badgeLabel.style.paddingTop = 1f;
                badgeLabel.style.paddingBottom = 1f;
                badgeLabel.style.marginLeft = 6f;
                badgeLabel.style.borderTopLeftRadius = 3f;
                badgeLabel.style.borderTopRightRadius = 3f;
                badgeLabel.style.borderBottomLeftRadius = 3f;
                badgeLabel.style.borderBottomRightRadius = 3f;
                badgeLabel.style.backgroundColor = badgeBg;
                badgeLabel.style.color = badgeText;
                badgeLabel.style.flexShrink = 0f;
                topLine.Add(badgeLabel);
            }

            var pathLabel = new Label(entry.AssetPath);
            pathLabel.style.fontSize = 10f;
            pathLabel.style.color = secondaryText;
            pathLabel.style.marginTop = 1f;
            pathLabel.style.overflow = Overflow.Hidden;
            pathLabel.style.textOverflow = TextOverflow.Ellipsis;
            pathLabel.style.whiteSpace = WhiteSpace.NoWrap;

            row.Add(topLine);
            row.Add(pathLabel);

            int capturedIndex = index;
            row.RegisterCallback<MouseEnterEvent>(_ =>
            {
                _hoveredIndex = capturedIndex;
                UpdateRowVisualStates();
            });
            row.RegisterCallback<MouseLeaveEvent>(_ =>
            {
                if (_hoveredIndex == capturedIndex)
                {
                    _hoveredIndex = -1;
                    UpdateRowVisualStates();
                }
            });
            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.button == 0)
                {
                    evt.StopPropagation();
                    CommitSelection(capturedIndex);
                }
            });

            return row;
        }

        private void UpdateRowVisualStates()
        {
            bool dark = EditorGUIUtility.isProSkin;
            Color highlightBg = dark ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.23f, 0.45f, 0.70f, 0.25f);
            Color hoverBg = dark ? new Color(0.24f, 0.24f, 0.24f) : new Color(0.82f, 0.82f, 0.82f);

            for (int i = 0; i < _rowElements.Count; i++)
            {
                VisualElement row = _rowElements[i];
                if (i == _highlightedIndex)
                {
                    row.style.backgroundColor = highlightBg;
                }
                else if (i == _hoveredIndex)
                {
                    row.style.backgroundColor = hoverBg;
                }
                else
                {
                    row.style.backgroundColor = Color.clear;
                }
            }
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            switch (evt.keyCode)
            {
                case KeyCode.Escape:
                    evt.StopPropagation();
                    evt.PreventDefault();
                    Close();
                    break;

                case KeyCode.DownArrow:
                    if (_filteredEntries.Count > 0)
                    {
                        _highlightedIndex = (_highlightedIndex + 1) % _filteredEntries.Count;
                        UpdateRowVisualStates();
                        ScrollHighlightedIntoView();
                    }
                    evt.StopPropagation();
                    evt.PreventDefault();
                    break;

                case KeyCode.UpArrow:
                    if (_filteredEntries.Count > 0)
                    {
                        _highlightedIndex = _highlightedIndex <= 0
                            ? _filteredEntries.Count - 1
                            : _highlightedIndex - 1;
                        UpdateRowVisualStates();
                        ScrollHighlightedIntoView();
                    }
                    evt.StopPropagation();
                    evt.PreventDefault();
                    break;

                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (_highlightedIndex >= 0 && _highlightedIndex < _filteredEntries.Count)
                    {
                        evt.StopPropagation();
                        evt.PreventDefault();
                        CommitSelection(_highlightedIndex);
                    }
                    break;
            }
        }

        private void ScrollHighlightedIntoView()
        {
            if (_scrollView != null && _highlightedIndex >= 0 && _highlightedIndex < _rowElements.Count)
            {
                _scrollView.ScrollTo(_rowElements[_highlightedIndex]);
            }
        }

        private void CommitSelection(int index)
        {
            if (index < 0 || index >= _filteredEntries.Count) return;
            RilsProjectAsset? selected = _filteredEntries[index].Asset;
            Action<RilsProjectAsset?>? callback = _onSelected;
            Close();
            callback?.Invoke(selected);
        }
    }
}
