#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Custom Unity Inspector for `RilsBehaviour` supporting serde-style `#[unity(...)]`
    /// attributes (`serialize`, `skip`, `hide`, `read_only`, `rename`, `header`, `tooltip`,
    /// `range` on all integer/float types, `space`, `multiline`, `text_area`), nested
    /// `#[unity(serializable)]` structs, unit & complex algebraic `enum`s, `Vec<T>`,
    /// `HashSet<T>`, `HashMap<K, V>`, `Option<T>`, non-nullable reference validation,
    /// and live PlayMode read/write.
    [CustomEditor(typeof(RilsBehaviour))]
    internal sealed class RilsBehaviourEditor : UnityEditor.Editor
    {
        private const int MaxInspectorDepth = 8;
        private const int MaxDebugInspectDepth = 4;
        private const int MaxDebugCollectionPreview = 16;

        private static readonly Dictionary<string, bool> Foldouts =
            new Dictionary<string, bool>(StringComparer.Ordinal);

        private static readonly Dictionary<(string Key, int Gen), RilsEventTypeSchema?> DebugSchemaCache =
            new Dictionary<(string Key, int Gen), RilsEventTypeSchema?>();

        private SerializedProperty? _entryProp;
        private SerializedProperty? _disableOnErrorProp;

        private void OnEnable()
        {
            _entryProp = serializedObject.FindProperty("_entry");
            _disableOnErrorProp = serializedObject.FindProperty("_disableOnError");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(_entryProp, new GUIContent("Rils Entry"));
            EditorGUILayout.PropertyField(_disableOnErrorProp, new GUIContent("Disable On Error"));

            serializedObject.ApplyModifiedProperties();

            var behaviour = (RilsBehaviour)target;
            RilsEntryAsset? entry = behaviour.Entry;
            if (entry == null)
            {
                EditorGUILayout.HelpBox(
                    "Assign a RilsEntryAsset (or drag a .rils script / RilsEntryAsset onto this GameObject) to configure fields and run this behaviour.",
                    MessageType.Info);
                return;
            }

            DrawBehaviourHeaderToolbar(behaviour, entry);
            DrawLifecyclePills(entry.LifecycleFlags);
            DrawErrorBanner(behaviour, entry);

            if (entry.MissingDefaultTypes != null && entry.MissingDefaultTypes.Count > 0)
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.HelpBox(
                    $"#[unity(serializable)] type(s) missing `Default`: {string.Join(", ", entry.MissingDefaultTypes)}.\n" +
                    "Types marked with #[unity(serializable)] must implement Default (add #[derive(Default)] or `impl Default for ...`).",
                    MessageType.Error);
            }

            IReadOnlyList<RilsSerializedFieldSchema> schemas = entry.SerializedFields;
            bool isLive = Application.isPlaying && behaviour.HasLiveState;
            if (schemas != null && schemas.Count > 0)
            {
                EditorGUILayout.Space(6f);
                var missingRequiredPaths = new List<string>();
                var segPrefix = new List<RilsPathSegment>(4);

                DrawStructFields(
                    behaviour,
                    entry,
                    schemas,
                    keyPrefix: string.Empty,
                    segPrefix,
                    isLive,
                    missingRequiredPaths,
                    depth: 0);

                if (missingRequiredPaths.Count > 0)
                {
                    EditorGUILayout.Space(4f);
                    string preview = missingRequiredPaths.Count <= 4
                        ? string.Join(", ", missingRequiredPaths)
                        : string.Join(", ", missingRequiredPaths.GetRange(0, 4)) + $" (+{missingRequiredPaths.Count - 4} more)";
                    EditorGUILayout.HelpBox(
                        $"Missing {missingRequiredPaths.Count} required reference field(s): {preview}.\n" +
                        "Non-Option Unity object fields cannot be left empty. Assign a reference or wrap the type in Option<...>.",
                        MessageType.Error);
                }
            }

            if (isLive)
            {
                DrawRuntimeDebugStateSection(behaviour, entry);
                Repaint();
            }
        }

        private void DrawStructFields(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            IReadOnlyList<RilsSerializedFieldSchema> schemas,
            string keyPrefix,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            int depth)
        {
            if (depth > MaxInspectorDepth)
            {
                EditorGUILayout.HelpBox("Maximum serialized nesting depth reached.", MessageType.Warning);
                return;
            }

            for (int i = 0; i < schemas.Count; i++)
            {
                RilsSerializedFieldSchema schema = schemas[i];
                if (schema.IsHidden)
                {
                    ValidateHiddenRequired(behaviour, entry, schema, keyPrefix, missingRequiredPaths, depth);
                    continue;
                }

                if (schema.Space > 0f)
                {
                    EditorGUILayout.Space(schema.Space);
                }

                if (!string.IsNullOrEmpty(schema.Header))
                {
                    EditorGUILayout.Space(4f);
                    EditorGUILayout.LabelField(schema.Header, EditorStyles.boldLabel);
                }

                string fieldKey = string.IsNullOrEmpty(keyPrefix)
                    ? schema.Name
                    : keyPrefix + "." + schema.Name;

                string labelText = !string.IsNullOrEmpty(schema.DisplayName)
                    ? schema.DisplayName
                    : ObjectNames.NicifyVariableName(schema.Name);
                var label = new GUIContent(labelText, schema.Tooltip);

                segPrefix.Add(RilsPathSegment.Field(checked((uint)schema.FieldIndex)));
                try
                {
                    bool mapKeyUnsupported = schema.EffectiveCollectionKind == RilsCollectionKind.HashMap
                        && schema.KeyKind == RilsSerializedFieldKind.Unsupported;
                    if (schema.Kind == RilsSerializedFieldKind.Unsupported || mapKeyUnsupported)
                    {
                        using (new EditorGUI.DisabledScope(true))
                        {
                            EditorGUILayout.TextField(
                                label,
                                $"({schema.RilsType} — mark #[unity(serializable)] or #[unity(skip)])");
                        }
                        continue;
                    }

                    if (schema.IsCollection)
                    {
                        DrawCollectionField(behaviour, entry, schema, fieldKey, label, segPrefix, isLive, missingRequiredPaths, depth);
                        continue;
                    }

                    DrawSingleValueField(
                        behaviour,
                        entry,
                        schema,
                        fieldKey,
                        label,
                        segPrefix,
                        isLive,
                        missingRequiredPaths,
                        isCollectionElement: false,
                        depth);
                }
                finally
                {
                    segPrefix.RemoveAt(segPrefix.Count - 1);
                }
            }
        }

        private void DrawSingleValueField(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            GUIContent label,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            bool isCollectionElement,
            int depth)
        {
            if (schema.Kind == RilsSerializedFieldKind.UserStruct)
            {
                DrawNestedStructField(behaviour, entry, schema, fieldKey, label, segPrefix, isLive, missingRequiredPaths, depth);
                return;
            }

            if (schema.Kind == RilsSerializedFieldKind.UserEnum)
            {
                DrawEnumField(behaviour, entry, schema, fieldKey, label, segPrefix, isLive, missingRequiredPaths, isCollectionElement, depth);
                return;
            }

            DrawLeafField(behaviour, entry, schema, fieldKey, label, segPrefix, isLive, missingRequiredPaths, isCollectionElement);
        }

        private void ValidateHiddenRequired(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string keyPrefix,
            List<string> missingRequiredPaths,
            int depth)
        {
            if (depth > MaxInspectorDepth) return;
            string fieldKey = string.IsNullOrEmpty(keyPrefix) ? schema.Name : keyPrefix + "." + schema.Name;
            if (schema.IsRequiredReference)
            {
                RilsSerializedFieldValue? stored = behaviour.FindSerializedField(fieldKey);
                if (stored == null || stored.ObjectValue == null)
                {
                    missingRequiredPaths.Add(fieldKey);
                }
            }
            else if (!schema.IsCollection && schema.Kind == RilsSerializedFieldKind.UserStruct)
            {
                RilsSerializedStructSchema? nested = entry.FindNestedStruct(schema.InnerTypeName);
                if (nested?.Fields != null)
                {
                    for (int i = 0; i < nested.Fields.Length; i++)
                    {
                        ValidateHiddenRequired(behaviour, entry, nested.Fields[i], fieldKey, missingRequiredPaths, depth + 1);
                    }
                }
            }
        }

        private void DrawNestedStructField(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            GUIContent label,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            int depth)
        {
            RilsSerializedStructSchema? nested = entry.FindNestedStruct(schema.InnerTypeName);
            if (nested == null)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextField(label, $"({schema.RilsType} — struct schema missing)");
                }
                return;
            }

            string foldoutKey = behaviour.GetInstanceID() + ":" + fieldKey;
            bool expanded = GetFoldout(foldoutKey, defaultValue: depth == 0);
            expanded = EditorGUILayout.Foldout(expanded, label, toggleOnLabelClick: true);
            Foldouts[foldoutKey] = expanded;

            if (expanded)
            {
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(schema.IsReadOnly))
                {
                    DrawStructFields(
                        behaviour,
                        entry,
                        nested.Fields,
                        fieldKey,
                        segPrefix,
                        isLive,
                        missingRequiredPaths,
                        depth + 1);
                }
                EditorGUI.indentLevel--;
            }
            else
            {
                for (int i = 0; i < nested.Fields.Length; i++)
                {
                    ValidateHiddenRequired(behaviour, entry, nested.Fields[i], fieldKey, missingRequiredPaths, depth + 1);
                }
            }
        }

        private void DrawEnumField(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            GUIContent label,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            bool isCollectionElement,
            int depth)
        {
            // Draw the variant selector (including Option<Enum> toggle if applicable)
            DrawLeafField(behaviour, entry, schema, fieldKey, label, segPrefix, isLive, missingRequiredPaths, isCollectionElement);

            RilsSerializedEnumSchema? enumSchema = entry.FindNestedEnum(schema.InnerTypeName);
            if (enumSchema == null || enumSchema.IsAllUnit)
            {
                return;
            }

            // Determine active variant index & Option state
            RilsPathSegment[] path = segPrefix.ToArray();
            int activeVariantIdx = 0;
            bool isOptionNone = schema.IsOption;
            if (isLive)
            {
                var probe = CreateDefaultDisplayValue(schema, fieldKey);
                if (behaviour.TryReadLivePath(path, schema, probe))
                {
                    isOptionNone = probe.IsOptionNone;
                    activeVariantIdx = probe.EnumVariantIndex;
                }
            }
            else
            {
                RilsSerializedFieldValue? stored = behaviour.FindSerializedField(fieldKey);
                if (stored != null && stored.HasOverride)
                {
                    isOptionNone = schema.IsOption && stored.IsOptionNone;
                    activeVariantIdx = stored.EnumVariantIndex;
                }
                else
                {
                    isOptionNone = schema.IsOption;
                    activeVariantIdx = 0;
                }
            }

            if (isOptionNone) return;

            RilsSerializedEnumVariantSchema? variant = enumSchema.GetVariant(activeVariantIdx);
            if (variant == null || variant.PayloadFields == null || variant.PayloadFields.Length == 0)
            {
                return;
            }

            // Render active variant's tuple/record payload fields indented directly underneath!
            string variantKeyPrefix = fieldKey + ".$v" + activeVariantIdx;
            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(schema.IsReadOnly))
            {
                DrawStructFields(
                    behaviour,
                    entry,
                    variant.PayloadFields,
                    variantKeyPrefix,
                    segPrefix,
                    isLive,
                    missingRequiredPaths,
                    depth + 1);
            }
            EditorGUI.indentLevel--;
        }

        private void DrawCollectionField(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            GUIContent label,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            int depth)
        {
            RilsCollectionKind colKind = schema.EffectiveCollectionKind;
            string lenKey = fieldKey + ".$len";
            RilsSerializedFieldValue? storedLen = behaviour.FindSerializedField(lenKey);
            RilsPathSegment[] colSegs = segPrefix.ToArray();

            int currentLen;
            if (isLive && behaviour.TryReadLiveVecLength(colSegs, out int liveLen))
            {
                currentLen = liveLen;
            }
            else
            {
                currentLen = storedLen != null && storedLen.HasOverride ? Math.Max(0, storedLen.VecLength) : 0;
            }

            string foldoutKey = behaviour.GetInstanceID() + ":" + fieldKey;
            bool expanded = GetFoldout(foldoutKey, defaultValue: false);

            string badge = colKind switch
            {
                RilsCollectionKind.HashMap => $"Map ({currentLen})",
                RilsCollectionKind.HashSet => $"Set ({currentLen})",
                _ => $"({currentLen})",
            };

            EditorGUILayout.BeginHorizontal();
            expanded = EditorGUILayout.Foldout(
                expanded,
                new GUIContent($"{label.text}  {badge}", label.tooltip),
                toggleOnLabelClick: true);
            Foldouts[foldoutKey] = expanded;

            int nextLen = currentLen;
            using (new EditorGUI.DisabledScope(schema.IsReadOnly))
            {
                EditorGUI.BeginChangeCheck();
                int typedLen = EditorGUILayout.DelayedIntField(currentLen, GUILayout.Width(48f));
                if (EditorGUI.EndChangeCheck())
                {
                    nextLen = Math.Max(0, Math.Min(typedLen, 1024));
                }
                if (GUILayout.Button("+", EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                {
                    nextLen = Math.Min(currentLen + 1, 1024);
                    Foldouts[foldoutKey] = true;
                    expanded = true;
                }
                using (new EditorGUI.DisabledScope(currentLen <= 0))
                {
                    if (GUILayout.Button("-", EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        nextLen = Math.Max(0, currentLen - 1);
                    }
                }
            }
            EditorGUILayout.EndHorizontal();

            if (nextLen != currentLen && !schema.IsReadOnly)
            {
                if (isLive)
                {
                    behaviour.TryResizeLiveVec(colSegs, nextLen);
                }
                else
                {
                    Undo.RecordObject(behaviour, $"Resize Rils collection '{fieldKey}'");
                    behaviour.SetSerializedFieldOverride(new RilsSerializedFieldValue
                    {
                        Name = lenKey,
                        HasOverride = true,
                        VecLength = nextLen,
                    });
                    EditorUtility.SetDirty(behaviour);
                }
                currentLen = nextLen;
            }

            if (!expanded)
            {
                if (!isLive && !schema.IsOption && schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    string suffix = colKind == RilsCollectionKind.HashMap ? ".$v" : string.Empty;
                    for (int elem = 0; elem < currentLen; elem++)
                    {
                        string elemKey = fieldKey + "[" + elem + "]" + suffix;
                        RilsSerializedFieldValue? storedElem = behaviour.FindSerializedField(elemKey);
                        if (storedElem == null || storedElem.ObjectValue == null)
                        {
                            missingRequiredPaths.Add(elemKey);
                        }
                    }
                }
                return;
            }

            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(schema.IsReadOnly))
            {
                RilsSerializedFieldSchema? mapKeySchema = colKind == RilsCollectionKind.HashMap
                    ? schema.CreateMapKeySchema()
                    : null;
                RilsSerializedFieldSchema? mapValSchema = colKind == RilsCollectionKind.HashMap
                    ? schema.CreateMapValueSchema()
                    : null;

                HashSet<string>? seenKeys = (colKind == RilsCollectionKind.HashMap || colKind == RilsCollectionKind.HashSet) && !isLive
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : null;
                bool hasDuplicateKey = false;

                for (int elem = 0; elem < currentLen; elem++)
                {
                    string elemKey = fieldKey + "[" + elem + "]";
                    segPrefix.Add(RilsPathSegment.Element(checked((uint)elem)));
                    try
                    {
                        if (colKind == RilsCollectionKind.HashMap)
                        {
                            string entryFoldoutKey = behaviour.GetInstanceID() + ":" + elemKey;
                            bool entryExpanded = GetFoldout(entryFoldoutKey, defaultValue: true);
                            entryExpanded = EditorGUILayout.Foldout(
                                entryExpanded,
                                new GUIContent($"Entry {elem}"),
                                toggleOnLabelClick: true);
                            Foldouts[entryFoldoutKey] = entryExpanded;

                            if (seenKeys != null)
                            {
                                string sig = ComputeKeySignature(behaviour.FindSerializedField(elemKey + ".$k"), mapKeySchema!);
                                if (!seenKeys.Add(sig)) hasDuplicateKey = true;
                            }

                            if (entryExpanded)
                            {
                                EditorGUI.indentLevel++;
                                segPrefix.Add(RilsPathSegment.Field(0));
                                try
                                {
                                    DrawSingleValueField(
                                        behaviour,
                                        entry,
                                        mapKeySchema!,
                                        elemKey + ".$k",
                                        new GUIContent("Key"),
                                        segPrefix,
                                        isLive,
                                        missingRequiredPaths,
                                        isCollectionElement: true,
                                        depth + 1);
                                }
                                finally
                                {
                                    segPrefix.RemoveAt(segPrefix.Count - 1);
                                }

                                segPrefix.Add(RilsPathSegment.Field(1));
                                try
                                {
                                    DrawSingleValueField(
                                        behaviour,
                                        entry,
                                        mapValSchema!,
                                        elemKey + ".$v",
                                        new GUIContent("Value"),
                                        segPrefix,
                                        isLive,
                                        missingRequiredPaths,
                                        isCollectionElement: true,
                                        depth + 1);
                                }
                                finally
                                {
                                    segPrefix.RemoveAt(segPrefix.Count - 1);
                                }
                                EditorGUI.indentLevel--;
                            }
                        }
                        else
                        {
                            if (seenKeys != null)
                            {
                                string sig = ComputeKeySignature(behaviour.FindSerializedField(elemKey), schema);
                                if (!seenKeys.Add(sig)) hasDuplicateKey = true;
                            }

                            string elemLabelText = colKind == RilsCollectionKind.HashSet
                                ? $"Item {elem}"
                                : $"Element {elem}";
                            DrawSingleValueField(
                                behaviour,
                                entry,
                                schema,
                                elemKey,
                                new GUIContent(elemLabelText),
                                segPrefix,
                                isLive,
                                missingRequiredPaths,
                                isCollectionElement: true,
                                depth + 1);
                        }
                    }
                    finally
                    {
                        segPrefix.RemoveAt(segPrefix.Count - 1);
                    }
                }

                if (hasDuplicateKey)
                {
                    EditorGUILayout.HelpBox(
                        $"Duplicate key detected in '{label.text}'. Keys in HashMap/HashSet should be unique.",
                        MessageType.Warning);
                }
            }
            EditorGUI.indentLevel--;
        }

        private static string ComputeKeySignature(RilsSerializedFieldValue? v, RilsSerializedFieldSchema schema)
        {
            if (v == null) return "<default>";
            return schema.Kind switch
            {
                RilsSerializedFieldKind.Bool => v.BoolValue ? "1" : "0",
                RilsSerializedFieldKind.Int or RilsSerializedFieldKind.Long => v.LongValue.ToString(),
                RilsSerializedFieldKind.String => "s:" + (v.StringValue ?? string.Empty),
                RilsSerializedFieldKind.UserEnum => "e:" + v.EnumVariantIndex,
                _ => v.Name,
            };
        }

        private void DrawLeafField(
            RilsBehaviour behaviour,
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            GUIContent label,
            List<RilsPathSegment> segPrefix,
            bool isLive,
            List<string> missingRequiredPaths,
            bool isCollectionElement)
        {
            RilsSerializedFieldValue? stored = behaviour.FindSerializedField(fieldKey);
            RilsPathSegment[] path = segPrefix.ToArray();
            RilsSerializedFieldValue working;

            if (isLive)
            {
                working = CreateDefaultDisplayValue(schema, fieldKey);
                if (!behaviour.TryReadLivePath(path, schema, working))
                {
                    working = stored != null ? CloneValue(stored) : CreateDefaultDisplayValue(schema, fieldKey);
                }
            }
            else
            {
                working = stored != null ? CloneValue(stored) : CreateDefaultDisplayValue(schema, fieldKey);
            }

            bool isRequiredRef = !schema.IsOption && schema.Kind == RilsSerializedFieldKind.UnityObject;
            bool isMissingRequired = isRequiredRef && working.ObjectValue == null;
            if (isMissingRequired)
            {
                missingRequiredPaths.Add(fieldKey);
            }

            bool changed = false;
            bool resetRequested = false;

            using (new EditorGUI.DisabledScope(schema.IsReadOnly))
            {
                if (schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    Type objectType = schema.ResolveUnityObjectType() ?? typeof(UnityEngine.Object);
                    Color prevBg = GUI.backgroundColor;
                    if (isMissingRequired)
                    {
                        GUI.backgroundColor = new Color(1f, 0.45f, 0.45f, 1f);
                    }

                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    string suffix = schema.IsOption ? " (Optional)" : " *";
                    var objLabel = new GUIContent(label.text + suffix, label.tooltip);
                    UnityEngine.Object? picked = EditorGUILayout.ObjectField(
                        objLabel,
                        working.ObjectValue,
                        objectType,
                        allowSceneObjects: true);
                    if (EditorGUI.EndChangeCheck())
                    {
                        working.ObjectValue = picked;
                        working.IsOptionNone = picked == null;
                        working.HasOverride = true;
                        changed = true;
                    }
                    EditorGUILayout.EndHorizontal();
                    GUI.backgroundColor = prevBg;
                }
                else if (schema.IsOption)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    bool hasValue = EditorGUILayout.ToggleLeft(
                        new GUIContent(label.text, label.tooltip),
                        !working.IsOptionNone,
                        GUILayout.Width(EditorGUIUtility.labelWidth));
                    if (EditorGUI.EndChangeCheck())
                    {
                        working.IsOptionNone = !hasValue;
                        working.HasOverride = true;
                        changed = true;
                    }

                    using (new EditorGUI.DisabledScope(working.IsOptionNone))
                    {
                        EditorGUI.BeginChangeCheck();
                        DrawNonObjectValueControl(GUIContent.none, schema, entry, working);
                        if (EditorGUI.EndChangeCheck())
                        {
                            working.IsOptionNone = false;
                            working.HasOverride = true;
                            changed = true;
                        }
                    }

                    if (!isLive && !isCollectionElement && stored != null && stored.HasOverride)
                    {
                        if (GUILayout.Button(new GUIContent("R", "Reset to Rils Default"), GUILayout.Width(22f)))
                        {
                            resetRequested = true;
                        }
                    }
                    EditorGUILayout.EndHorizontal();
                }
                else
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    DrawNonObjectValueControl(label, schema, entry, working);
                    if (EditorGUI.EndChangeCheck())
                    {
                        working.HasOverride = true;
                        working.IsOptionNone = false;
                        changed = true;
                    }

                    if (!isLive && !isCollectionElement && stored != null && stored.HasOverride)
                    {
                        if (GUILayout.Button(new GUIContent("R", "Reset to Rils Default"), GUILayout.Width(22f)))
                        {
                            resetRequested = true;
                        }
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }

            if (schema.IsReadOnly) return;

            if (resetRequested && !isLive)
            {
                Undo.RecordObject(behaviour, $"Reset Rils field '{fieldKey}'");
                behaviour.ClearSerializedFieldOverride(fieldKey);
                EditorUtility.SetDirty(behaviour);
                return;
            }

            if (!changed) return;

            if (isLive)
            {
                behaviour.TryWriteLivePath(path, schema, working);
            }
            else
            {
                Undo.RecordObject(behaviour, $"Edit Rils field '{fieldKey}'");
                working.Name = fieldKey;
                behaviour.SetSerializedFieldOverride(working);
                EditorUtility.SetDirty(behaviour);
            }
        }

        private static void DrawNonObjectValueControl(
            GUIContent label,
            RilsSerializedFieldSchema schema,
            RilsEntryAsset entry,
            RilsSerializedFieldValue value)
        {
            switch (schema.Kind)
            {
                case RilsSerializedFieldKind.Bool:
                    value.BoolValue = EditorGUILayout.Toggle(label, value.BoolValue);
                    break;
                case RilsSerializedFieldKind.Int:
                {
                    GetIntegerTypeBounds(schema.InnerTypeName, out double typeMin, out double typeMax);
                    if (schema.HasRange)
                    {
                        int min = (int)Math.Ceiling(Math.Max(typeMin, Math.Min(schema.RangeMin, schema.RangeMax)));
                        int max = (int)Math.Floor(Math.Min(typeMax, Math.Max(schema.RangeMin, schema.RangeMax)));
                        if (max < min) max = min;
                        int clamped = (int)Math.Clamp(value.LongValue, min, max);
                        value.LongValue = EditorGUILayout.IntSlider(label, clamped, min, max);
                    }
                    else
                    {
                        int raw = EditorGUILayout.IntField(label, (int)Math.Clamp(value.LongValue, int.MinValue, int.MaxValue));
                        value.LongValue = (long)Math.Clamp((double)raw, typeMin, typeMax);
                    }
                    break;
                }
                case RilsSerializedFieldKind.Long:
                {
                    GetIntegerTypeBounds(schema.InnerTypeName, out double typeMin, out double typeMax);
                    if (schema.HasRange)
                    {
                        double lo = Math.Max(typeMin, Math.Min(schema.RangeMin, schema.RangeMax));
                        double hi = Math.Min(typeMax, Math.Max(schema.RangeMin, schema.RangeMax));
                        if (hi < lo) hi = lo;

                        if (lo >= int.MinValue && hi <= int.MaxValue)
                        {
                            int min = (int)Math.Ceiling(lo);
                            int max = (int)Math.Floor(hi);
                            if (max < min) max = min;
                            int clamped = (int)Math.Clamp(value.LongValue, min, max);
                            value.LongValue = EditorGUILayout.IntSlider(label, clamped, min, max);
                        }
                        else
                        {
                            long minL = (long)Math.Max(long.MinValue, lo);
                            long maxL = (long)Math.Min(long.MaxValue, hi);
                            long clamped = Math.Clamp(value.LongValue, minL, maxL);
                            EditorGUILayout.BeginHorizontal();
                            if (label != GUIContent.none && !string.IsNullOrEmpty(label.text))
                            {
                                EditorGUILayout.PrefixLabel(label);
                            }
                            float sliderF = GUILayout.HorizontalSlider((float)clamped, (float)minL, (float)maxL);
                            long sliderL = Math.Clamp((long)Math.Round(sliderF), minL, maxL);
                            long typed = EditorGUILayout.LongField(sliderL, GUILayout.Width(72f));
                            value.LongValue = Math.Clamp(typed, minL, maxL);
                            EditorGUILayout.EndHorizontal();
                        }
                    }
                    else
                    {
                        long typed = EditorGUILayout.LongField(label, value.LongValue);
                        value.LongValue = schema.IsUnsignedInteger && typed < 0 ? 0L : typed;
                    }
                    break;
                }
                case RilsSerializedFieldKind.Float:
                    if (schema.HasRange)
                    {
                        float min = (float)Math.Min(schema.RangeMin, schema.RangeMax);
                        float max = (float)Math.Max(schema.RangeMin, schema.RangeMax);
                        value.DoubleValue = EditorGUILayout.Slider(
                            label,
                            Mathf.Clamp((float)value.DoubleValue, min, max),
                            min,
                            max);
                    }
                    else
                    {
                        value.DoubleValue = EditorGUILayout.FloatField(label, (float)value.DoubleValue);
                    }
                    break;
                case RilsSerializedFieldKind.Double:
                    if (schema.HasRange)
                    {
                        float min = (float)Math.Min(schema.RangeMin, schema.RangeMax);
                        float max = (float)Math.Max(schema.RangeMin, schema.RangeMax);
                        value.DoubleValue = EditorGUILayout.Slider(
                            label,
                            Mathf.Clamp((float)value.DoubleValue, min, max),
                            min,
                            max);
                    }
                    else
                    {
                        value.DoubleValue = EditorGUILayout.DoubleField(label, value.DoubleValue);
                    }
                    break;
                case RilsSerializedFieldKind.String:
                    if (schema.Multiline || schema.TextArea)
                    {
                        EditorGUILayout.BeginVertical();
                        if (label != GUIContent.none && !string.IsNullOrEmpty(label.text))
                        {
                            EditorGUILayout.LabelField(label);
                        }
                        var areaStyle = new GUIStyle(EditorStyles.textArea) { wordWrap = schema.TextArea };
                        float minHeight = schema.TextArea ? 54f : 42f;
                        value.StringValue = EditorGUILayout.TextArea(
                            value.StringValue ?? string.Empty,
                            areaStyle,
                            GUILayout.MinHeight(minHeight));
                        EditorGUILayout.EndVertical();
                    }
                    else
                    {
                        value.StringValue = EditorGUILayout.TextField(label, value.StringValue ?? string.Empty);
                    }
                    break;
                case RilsSerializedFieldKind.Vector2:
                {
                    Vector2 v = EditorGUILayout.Vector2Field(label, new Vector2(value.VectorValue.x, value.VectorValue.y));
                    value.VectorValue = new Vector4(v.x, v.y, 0f, 0f);
                    break;
                }
                case RilsSerializedFieldKind.Vector3:
                {
                    Vector3 v = EditorGUILayout.Vector3Field(label, new Vector3(value.VectorValue.x, value.VectorValue.y, value.VectorValue.z));
                    value.VectorValue = new Vector4(v.x, v.y, v.z, 0f);
                    break;
                }
                case RilsSerializedFieldKind.Vector4:
                    value.VectorValue = EditorGUILayout.Vector4Field(label, value.VectorValue);
                    break;
                case RilsSerializedFieldKind.Color:
                    value.ColorValue = EditorGUILayout.ColorField(label, value.ColorValue);
                    break;
                case RilsSerializedFieldKind.Quaternion:
                {
                    Vector3 euler = EditorGUILayout.Vector3Field(label, value.QuaternionValue.eulerAngles);
                    value.QuaternionValue = Quaternion.Euler(euler);
                    break;
                }
                case RilsSerializedFieldKind.UserEnum:
                {
                    RilsSerializedEnumSchema? enumSchema = entry.FindNestedEnum(schema.InnerTypeName);
                    if (enumSchema != null && enumSchema.VariantNames.Length > 0)
                    {
                        int idx = Math.Clamp(value.EnumVariantIndex, 0, enumSchema.VariantNames.Length - 1);
                        value.EnumVariantIndex = EditorGUILayout.Popup(label, idx, enumSchema.VariantNames);
                    }
                    else
                    {
                        value.EnumVariantIndex = Math.Max(0, EditorGUILayout.IntField(label, value.EnumVariantIndex));
                    }
                    break;
                }
            }
        }

        private static GUIStyle? _pillStyle;

        private void DrawBehaviourHeaderToolbar(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            EditorGUILayout.Space(2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Open Source", "Open the .rils source file at this behaviour's definition."), EditorStyles.miniButtonLeft, GUILayout.Height(20f)))
                {
                    if (RilsSourceDiagnostics.TryFindEntryDefinition(entry, out string fullPath, out int line))
                    {
                        RilsExternalEditorLauncher.OpenFileAtLine(fullPath, line, 1);
                    }
                    else if (!string.IsNullOrEmpty(entry.SourceName))
                    {
                        RilsExternalEditorLauncher.OpenFileAtLine(entry.SourceName, 1, 1);
                    }
                }

                if (Application.isPlaying)
                {
                    if (GUILayout.Button(new GUIContent("Hot Reload", "Recompile changed .rils crates and hot-reload in Play Mode without Domain Reload (Ctrl+Shift+R)."), EditorStyles.miniButtonMid, GUILayout.Height(20f)))
                    {
                        RilsPlayModeHotReloader.TriggerHotReload(force: true);
                    }
                }
                else
                {
                    if (GUILayout.Button(new GUIContent("Build Crate", "Incrementally compile this behaviour's crate."), EditorStyles.miniButtonMid, GUILayout.Height(20f)))
                    {
                        RilsBytecodePruneSetting prune = RilsProjectSettings.instance.EditorPruneMode;
                        if (entry.IsProjectBacked && entry.Project != null)
                        {
                            RilsCrateBuildPipeline.BuildProjectCrate(entry.Project, prune);
                        }
                        else if (!entry.IsProjectBacked)
                        {
                            RilsCrateBuildPipeline.BuildStandaloneScript(entry.Script, prune);
                        }
                    }
                }

                using (new EditorGUI.DisabledScope(Application.isPlaying || behaviour.SerializedFields.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("Reset Fields", "Clear all Inspector field overrides and revert to Rils defaults."), EditorStyles.miniButtonRight, GUILayout.Height(20f)))
                    {
                        Undo.RecordObject(behaviour, "Reset RilsBehaviour Field Overrides");
                        behaviour.ClearAllSerializedFieldOverrides();
                        EditorUtility.SetDirty(behaviour);
                    }
                }
            }
        }

        private static void DrawLifecyclePills(RilsLifecycleFlags flags)
        {
            if (flags == RilsLifecycleFlags.None) return;

            if (_pillStyle == null)
            {
                _pillStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    fontSize = 10,
                    normal = { textColor = new Color(0.62f, 0.82f, 0.96f, 0.95f) },
                };
            }

            var hooks = new List<string>(8);
            if ((flags & RilsLifecycleFlags.Awake) != 0) hooks.Add("awake");
            if ((flags & RilsLifecycleFlags.OnEnable) != 0) hooks.Add("on_enable");
            if ((flags & RilsLifecycleFlags.Start) != 0) hooks.Add("start");
            if ((flags & RilsLifecycleFlags.Update) != 0) hooks.Add("update");
            if ((flags & RilsLifecycleFlags.FixedUpdate) != 0) hooks.Add("fixed_update");
            if ((flags & RilsLifecycleFlags.LateUpdate) != 0) hooks.Add("late_update");
            if ((flags & RilsLifecycleFlags.OnDisable) != 0) hooks.Add("on_disable");
            if ((flags & RilsLifecycleFlags.OnDestroy) != 0) hooks.Add("on_destroy");
            if ((flags & RilsLifecycleFlags.PhysicsEvents) != 0) hooks.Add("physics");

            if (hooks.Count > 0)
            {
                EditorGUILayout.LabelField("Hooks: " + string.Join(" · ", hooks), _pillStyle);
            }
        }

        private static void DrawErrorBanner(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            if (!string.IsNullOrEmpty(behaviour.LastErrorMessage))
            {
                EditorGUILayout.Space(2f);
                string hookLabel = string.IsNullOrEmpty(behaviour.LastErrorHook) ? "runtime" : behaviour.LastErrorHook!;
                EditorGUILayout.HelpBox($"Runtime error in '{hookLabel}': {behaviour.LastErrorMessage}", MessageType.Error);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (!string.IsNullOrEmpty(behaviour.LastErrorSourcePath) && behaviour.LastErrorLine > 0)
                    {
                        if (GUILayout.Button($"Jump to {behaviour.LastErrorSourcePath}:{behaviour.LastErrorLine}", EditorStyles.miniButton))
                        {
                            RilsExternalEditorLauncher.OpenFileAtLine(behaviour.LastErrorSourcePath!, behaviour.LastErrorLine, 1);
                        }
                    }
                    if (Application.isPlaying && GUILayout.Button("Clear & Re-enable", EditorStyles.miniButton, GUILayout.Width(120f)))
                    {
                        behaviour.RetryAfterError();
                    }
                }
                IReadOnlyList<RilsResolvedStackFrame> frames = behaviour.LastErrorFrames;
                if (frames != null && frames.Count > 0)
                {
                    string traceKey = $"err_trace:{behaviour.GetInstanceID()}";
                    bool showTrace = GetFoldout(traceKey, defaultValue: true);
                    showTrace = EditorGUILayout.Foldout(showTrace, $"Rils Stack Trace ({frames.Count} frame(s))", true);
                    Foldouts[traceKey] = showTrace;
                    if (showTrace)
                    {
                        EditorGUI.indentLevel++;
                        for (int i = 0; i < frames.Count; i++)
                        {
                            RilsResolvedStackFrame f = frames[i];
                            string frameLabel = f.HasLocation
                                ? $"at {f.Function} ({f.SourcePath}:{f.Line})"
                                : $"at {f.Function}";
                            using (new EditorGUI.DisabledScope(!f.HasLocation))
                            {
                                if (GUILayout.Button(frameLabel, EditorStyles.linkLabel))
                                {
                                    RilsExternalEditorLauncher.OpenFileAtLine(f.SourcePath, f.Line, Math.Max(1, f.Column));
                                }
                            }
                        }
                        EditorGUI.indentLevel--;
                    }
                }
                return;
            }

            if (!Application.isPlaying &&
                !string.IsNullOrEmpty(entry.ArtifactKey) &&
                RilsCrateBuildPipeline.TryGetBuildRecord(entry.ArtifactKey, out RilsCrateBuildRecord rec) &&
                !rec.Succeeded)
            {
                EditorGUILayout.Space(2f);
                EditorGUILayout.HelpBox($"Last build failed: {rec.ErrorMessage}", MessageType.Error);
                if (!string.IsNullOrEmpty(rec.ErrorSourcePath))
                {
                    int targetLine = rec.ErrorLine > 0 ? rec.ErrorLine : 1;
                    string label = rec.ErrorLine > 0
                        ? $"Jump to {rec.ErrorSourcePath}:{rec.ErrorLine}"
                        : $"Open {rec.ErrorSourcePath}";
                    if (GUILayout.Button(label, EditorStyles.miniButton))
                    {
                        RilsExternalEditorLauncher.OpenFileAtLine(rec.ErrorSourcePath, targetLine, Math.Max(1, rec.ErrorColumn));
                    }
                }
            }
        }

        private static void GetIntegerTypeBounds(string innerType, out double min, out double max)
        {
            switch (innerType)
            {
                case "i8": min = sbyte.MinValue; max = sbyte.MaxValue; break;
                case "i16": min = short.MinValue; max = short.MaxValue; break;
                case "i32": min = int.MinValue; max = int.MaxValue; break;
                case "u8": min = 0; max = byte.MaxValue; break;
                case "u16": min = 0; max = ushort.MaxValue; break;
                case "u32": min = 0; max = int.MaxValue; break;
                case "u64":
                case "usize": min = 0; max = long.MaxValue; break;
                default: min = long.MinValue; max = long.MaxValue; break;
            }
        }

        private static bool GetFoldout(string key, bool defaultValue)
        {
            if (Foldouts.TryGetValue(key, out bool current)) return current;
            Foldouts[key] = defaultValue;
            return defaultValue;
        }

        private static RilsSerializedFieldValue CreateDefaultDisplayValue(RilsSerializedFieldSchema schema, string key) =>
            new RilsSerializedFieldValue
            {
                Name = key,
                HasOverride = false,
                IsOptionNone = schema.IsOption,
                ColorValue = Color.white,
                QuaternionValue = Quaternion.identity,
            };

        private static RilsSerializedFieldValue CloneValue(RilsSerializedFieldValue src) =>
            new RilsSerializedFieldValue
            {
                Name = src.Name,
                HasOverride = src.HasOverride,
                IsOptionNone = src.IsOptionNone,
                BoolValue = src.BoolValue,
                LongValue = src.LongValue,
                DoubleValue = src.DoubleValue,
                StringValue = src.StringValue,
                VectorValue = src.VectorValue,
                ColorValue = src.ColorValue,
                QuaternionValue = src.QuaternionValue,
                ObjectValue = src.ObjectValue,
                EnumVariantIndex = src.EnumVariantIndex,
                VecLength = src.VecLength,
            };

        private static void DrawRuntimeDebugStateSection(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            EditorGUILayout.Space(8f);
            string foldKey = $"runtime_debug:{behaviour.GetInstanceID()}";
            bool expanded = GetFoldout(foldKey, defaultValue: false);
            expanded = EditorGUILayout.Foldout(expanded, "Runtime Debug State (All Fields)", true, EditorStyles.foldoutHeader);
            Foldouts[foldKey] = expanded;
            if (!expanded) return;

            RilsEventTypeSchema? schema = GetOrFetchDebugSchema(behaviour, entry);
            if (schema == null || schema.RootStruct == null)
            {
                EditorGUILayout.HelpBox("Runtime field metadata unavailable for this behaviour.", MessageType.Info);
                return;
            }

            RilsUnityRuntime? runtime = RilsUnityRuntime.Current;
            RilsInstance? instance = behaviour.Program?.Instance;
            ulong handle = behaviour.StateHandle;
            if (runtime == null || instance == null || instance.IsDisposed || handle == 0UL)
            {
                return;
            }

            EditorGUI.indentLevel++;
            var path = new List<RilsPathSegment>(6);
            DrawDebugStructFields(
                behaviour,
                runtime,
                instance,
                handle,
                schema,
                schema.RootStruct,
                $"dbg:{behaviour.GetInstanceID()}",
                path,
                depth: 0);
            EditorGUI.indentLevel--;
        }

        private static RilsEventTypeSchema? GetOrFetchDebugSchema(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            string typeKey = entry.IsProjectBacked ? entry.CanonicalTypeName : entry.EntryId;
            var cacheKey = (typeKey, RilsUnityRuntime.HotReloadGeneration);
            if (DebugSchemaCache.TryGetValue(cacheKey, out RilsEventTypeSchema? cached))
            {
                return cached;
            }
            RilsEventTypeSchema? parsed = null;
            if (behaviour.TryGetRuntimeTypeFieldsJson(out string json) && !string.IsNullOrEmpty(json))
            {
                try { parsed = RilsEventTypeSchema.Parse(json); }
                catch { parsed = null; }
            }
            DebugSchemaCache[cacheKey] = parsed;
            return parsed;
        }

        private static void DrawDebugStructFields(
            RilsBehaviour behaviour,
            RilsUnityRuntime runtime,
            RilsInstance instance,
            ulong stateHandle,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.StructDef structDef,
            string keyPrefix,
            List<RilsPathSegment> path,
            int depth)
        {
            if (depth > MaxDebugInspectDepth)
            {
                EditorGUILayout.LabelField("...", "(max depth)");
                return;
            }
            if (structDef.Fields.Length == 0)
            {
                EditorGUILayout.LabelField("(no fields)", EditorStyles.miniLabel);
                return;
            }
            for (int i = 0; i < structDef.Fields.Length; i++)
            {
                RilsEventTypeSchema.FieldInfo field = structDef.Fields[i];
                path.Add(RilsPathSegment.Field((uint)field.Index));
                try
                {
                    DrawDebugFieldValue(
                        behaviour,
                        runtime,
                        instance,
                        stateHandle,
                        schema,
                        field.Name,
                        field.RilsType,
                        field.IsOption,
                        field.InnerType,
                        $"{keyPrefix}.{field.Name}",
                        path,
                        depth);
                }
                finally
                {
                    path.RemoveAt(path.Count - 1);
                }
            }
        }

        private static void DrawDebugFieldValue(
            RilsBehaviour behaviour,
            RilsUnityRuntime runtime,
            RilsInstance instance,
            ulong stateHandle,
            RilsEventTypeSchema schema,
            string label,
            string rilsType,
            bool isOption,
            string innerType,
            string foldKey,
            List<RilsPathSegment> path,
            int depth)
        {
            RilsFieldPathValueKind vkind;
            uint variantTag;
            int vecLen;
            RilsValue val;
            try
            {
                val = instance.GetPathByHandle(stateHandle, path.ToArray(), out vkind, out variantTag, out vecLen);
            }
            catch
            {
                // Nested struct or unsupported field type — try direct struct expansion if known in schema.
                if (!isOption && schema.Structs.TryGetValue(innerType, out RilsEventTypeSchema.StructDef? directStruct))
                {
                    DrawDebugStructNode(behaviour, runtime, instance, stateHandle, schema, directStruct, $"{label} : {ShortTypeName(rilsType)}", foldKey, path, depth);
                    return;
                }
                EditorGUILayout.LabelField(label, $"<{ShortTypeName(rilsType)}>");
                return;
            }

            if (vkind == RilsFieldPathValueKind.OptionNone)
            {
                EditorGUILayout.LabelField($"{label} ({ShortTypeName(rilsType)})", "None");
                return;
            }

            if (vkind == RilsFieldPathValueKind.VecLen)
            {
                bool open = GetFoldout(foldKey, defaultValue: false);
                open = EditorGUILayout.Foldout(open, $"{label} : {ShortTypeName(rilsType)} [{vecLen}]", true);
                Foldouts[foldKey] = open;
                if (!open) return;

                EditorGUI.indentLevel++;
                int previewCount = Math.Min(vecLen, MaxDebugCollectionPreview);
                string elemType = ExtractCollectionElementType(innerType);
                bool isMap = innerType.StartsWith("HashMap<", StringComparison.Ordinal)
                    || innerType.StartsWith("BTreeMap<", StringComparison.Ordinal);
                for (int idx = 0; idx < previewCount; idx++)
                {
                    path.Add(RilsPathSegment.Element((uint)idx));
                    try
                    {
                        if (isMap)
                        {
                            string keyStr = ReadDebugLeafPreview(runtime, instance, stateHandle, path, RilsPathSegment.Field(0));
                            string valStr = ReadDebugLeafPreview(runtime, instance, stateHandle, path, RilsPathSegment.Field(1));
                            EditorGUILayout.LabelField($"[{idx}] {keyStr}", valStr);
                        }
                        else
                        {
                            bool elemIsOpt = elemType.StartsWith("Option<", StringComparison.Ordinal) && elemType.EndsWith(">", StringComparison.Ordinal);
                            string elemInner = elemIsOpt ? elemType.Substring(7, elemType.Length - 8).Trim() : elemType;
                            DrawDebugFieldValue(
                                behaviour,
                                runtime,
                                instance,
                                stateHandle,
                                schema,
                                $"[{idx}]",
                                elemType,
                                elemIsOpt,
                                elemInner,
                                $"{foldKey}[{idx}]",
                                path,
                                depth + 1);
                        }
                    }
                    finally
                    {
                        path.RemoveAt(path.Count - 1);
                    }
                }
                if (vecLen > previewCount)
                {
                    EditorGUILayout.LabelField($"... (+{vecLen - previewCount} more)", EditorStyles.miniLabel);
                }
                EditorGUI.indentLevel--;
                return;
            }

            if (vkind == RilsFieldPathValueKind.EnumVariant || vkind == RilsFieldPathValueKind.OptionSomeEnum)
            {
                if (schema.Enums.TryGetValue(innerType, out RilsEventTypeSchema.EnumDef? enumDef)
                    && variantTag < (uint)enumDef.Variants.Length)
                {
                    RilsEventTypeSchema.VariantInfo variant = enumDef.Variants[variantTag];
                    string prefix = vkind == RilsFieldPathValueKind.OptionSomeEnum ? "Some(" : string.Empty;
                    string suffix = vkind == RilsFieldPathValueKind.OptionSomeEnum ? ")" : string.Empty;
                    if (variant.IsUnit || variant.Fields.Length == 0)
                    {
                        EditorGUILayout.LabelField(label, $"{prefix}{ShortTypeName(innerType)}::{variant.Name}{suffix}");
                    }
                    else
                    {
                        bool open = GetFoldout(foldKey, defaultValue: false);
                        open = EditorGUILayout.Foldout(open, $"{label} = {prefix}{variant.Name}{suffix}", true);
                        Foldouts[foldKey] = open;
                        if (open && depth < MaxDebugInspectDepth)
                        {
                            EditorGUI.indentLevel++;
                            for (int fi = 0; fi < variant.Fields.Length; fi++)
                            {
                                RilsEventTypeSchema.FieldInfo vf = variant.Fields[fi];
                                path.Add(RilsPathSegment.Field((uint)vf.Index));
                                try
                                {
                                    DrawDebugFieldValue(
                                        behaviour,
                                        runtime,
                                        instance,
                                        stateHandle,
                                        schema,
                                        vf.Name,
                                        vf.RilsType,
                                        vf.IsOption,
                                        vf.InnerType,
                                        $"{foldKey}.{vf.Name}",
                                        path,
                                        depth + 1);
                                }
                                finally
                                {
                                    path.RemoveAt(path.Count - 1);
                                }
                            }
                            EditorGUI.indentLevel--;
                        }
                    }
                }
                else
                {
                    EditorGUILayout.LabelField(label, $"variant #{variantTag} ({ShortTypeName(rilsType)})");
                }
                return;
            }

            // Special handling for BehaviourRef<T> (struct containing a single `handle: u64` field)
            if (innerType.StartsWith("BehaviourRef<", StringComparison.Ordinal)
                || innerType.Contains("::BehaviourRef<", StringComparison.Ordinal))
            {
                if (TryReadBehaviourRefHandle(instance, stateHandle, path, out ulong refHandle))
                {
                    DrawBehaviourRefDebugRow(runtime, label, innerType, refHandle);
                    return;
                }
            }

            // Nested user struct
            if (schema.Structs.TryGetValue(innerType, out RilsEventTypeSchema.StructDef? nestedStruct))
            {
                DrawDebugStructNode(
                    behaviour,
                    runtime,
                    instance,
                    stateHandle,
                    schema,
                    nestedStruct,
                    $"{label} : {ShortTypeName(rilsType)}",
                    foldKey,
                    path,
                    depth);
                return;
            }

            // Unity host handle — show live ObjectField (for Ping) or red Destroyed status
            if (val.Tag == RilsValueTag.HostHandle)
            {
                RilsObjectHandle objHandle = val.AsHostHandle(runtime.Handles.SessionId);
                if (runtime.Handles.TryResolve(objHandle, out UnityEngine.Object? unityObj) && unityObj != null)
                {
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUILayout.ObjectField(label, unityObj, typeof(UnityEngine.Object), allowSceneObjects: true);
                    }
                }
                else
                {
                    Color prev = GUI.contentColor;
                    GUI.contentColor = new Color(1f, 0.45f, 0.45f);
                    EditorGUILayout.LabelField(label, $"<Destroyed {ShortTypeName(innerType)}>");
                    GUI.contentColor = prev;
                }
                return;
            }

            EditorGUILayout.LabelField(label, FormatDebugScalar(val, innerType));
        }

        private static void DrawDebugStructNode(
            RilsBehaviour behaviour,
            RilsUnityRuntime runtime,
            RilsInstance instance,
            ulong stateHandle,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.StructDef structDef,
            string title,
            string foldKey,
            List<RilsPathSegment> path,
            int depth)
        {
            bool open = GetFoldout(foldKey, defaultValue: false);
            open = EditorGUILayout.Foldout(open, title, true);
            Foldouts[foldKey] = open;
            if (!open) return;

            EditorGUI.indentLevel++;
            DrawDebugStructFields(behaviour, runtime, instance, stateHandle, schema, structDef, foldKey, path, depth + 1);
            EditorGUI.indentLevel--;
        }

        private static bool TryReadBehaviourRefHandle(
            RilsInstance instance,
            ulong stateHandle,
            List<RilsPathSegment> path,
            out ulong refHandle)
        {
            refHandle = 0UL;
            path.Add(RilsPathSegment.Field(0));
            try
            {
                RilsValue v = instance.GetPathByHandle(stateHandle, path.ToArray(), out RilsFieldPathValueKind kind, out _, out _);
                if ((kind == RilsFieldPathValueKind.Value || kind == RilsFieldPathValueKind.OptionSome)
                    && v.Tag == RilsValueTag.U64)
                {
                    refHandle = v.AsU64();
                    return true;
                }
            }
            catch
            {
                // Fall back to generic struct display.
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }

        private static void DrawBehaviourRefDebugRow(
            RilsUnityRuntime runtime,
            string label,
            string innerType,
            ulong refHandle)
        {
            if (runtime.TryGetBehaviourByHandle(refHandle, out RilsBehaviour? target) && target != null && target.HasLiveState)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.ObjectField(label, target, typeof(RilsBehaviour), allowSceneObjects: true);
                }
            }
            else
            {
                Color prev = GUI.contentColor;
                GUI.contentColor = new Color(1f, 0.45f, 0.45f);
                EditorGUILayout.LabelField(label, $"<Invalid {ShortTypeName(innerType)}>");
                GUI.contentColor = prev;
            }
        }

        private static string ReadDebugLeafPreview(
            RilsUnityRuntime runtime,
            RilsInstance instance,
            ulong stateHandle,
            List<RilsPathSegment> path,
            RilsPathSegment leafSeg)
        {
            path.Add(leafSeg);
            try
            {
                RilsValue v = instance.GetPathByHandle(stateHandle, path.ToArray(), out RilsFieldPathValueKind kind, out uint tag, out int len);
                if (kind == RilsFieldPathValueKind.OptionNone) return "None";
                if (kind == RilsFieldPathValueKind.VecLen) return $"[{len}]";
                if (kind == RilsFieldPathValueKind.EnumVariant || kind == RilsFieldPathValueKind.OptionSomeEnum) return $"#{tag}";
                if (v.Tag == RilsValueTag.HostHandle)
                {
                    return runtime.Handles.TryResolve(v.AsHostHandle(runtime.Handles.SessionId), out UnityEngine.Object? o) && o != null
                        ? o.name
                        : "<Destroyed>";
                }
                return FormatDebugScalar(v, string.Empty);
            }
            catch
            {
                return "...";
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
            }
        }

        private static string FormatDebugScalar(RilsValue val, string innerType)
        {
            switch (val.Tag)
            {
                case RilsValueTag.Unit: return "()";
                case RilsValueTag.Bool: return val.AsBool() ? "true" : "false";
                case RilsValueTag.I8: return val.AsI8().ToString();
                case RilsValueTag.I16: return val.AsI16().ToString();
                case RilsValueTag.I32: return val.AsI32().ToString();
                case RilsValueTag.I64: return val.AsI64().ToString();
                case RilsValueTag.U8: return val.AsU8().ToString();
                case RilsValueTag.U16: return val.AsU16().ToString();
                case RilsValueTag.U32: return val.AsU32().ToString();
                case RilsValueTag.U64: return val.AsU64().ToString();
                case RilsValueTag.F32: return val.AsF32().ToString("G6");
                case RilsValueTag.F64: return val.AsF64().ToString("G8");
                case RilsValueTag.Char: return $"'{char.ConvertFromUtf32((int)val.AsChar().Value)}'";
                case RilsValueTag.String: return $"\"{val.AsString()}\"";
                case RilsValueTag.InlineValue:
                {
                    RilsInlineValue iv = val.AsInlineValue();
                    if (innerType.EndsWith("Vector2", StringComparison.Ordinal))
                        return $"({iv.GetF32(0):F3}, {iv.GetF32(1):F3})";
                    if (innerType.EndsWith("Vector3", StringComparison.Ordinal))
                        return $"({iv.GetF32(0):F3}, {iv.GetF32(1):F3}, {iv.GetF32(2):F3})";
                    if (innerType.EndsWith("Vector4", StringComparison.Ordinal)
                        || innerType.EndsWith("Quaternion", StringComparison.Ordinal)
                        || innerType.EndsWith("Color", StringComparison.Ordinal))
                        return $"({iv.GetF32(0):F3}, {iv.GetF32(1):F3}, {iv.GetF32(2):F3}, {iv.GetF32(3):F3})";
                    return $"{ShortTypeName(innerType)} ({iv.GetF32(0):F2}, {iv.GetF32(1):F2}, {iv.GetF32(2):F2}, {iv.GetF32(3):F2})";
                }
                default:
                    return val.Tag.ToString();
            }
        }

        private static string ExtractCollectionElementType(string collectionType)
        {
            int lt = collectionType.IndexOf('<');
            int gt = collectionType.LastIndexOf('>');
            return lt >= 0 && gt > lt ? collectionType.Substring(lt + 1, gt - lt - 1).Trim() : string.Empty;
        }

        private static string ShortTypeName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return string.Empty;
            int lt = typeName.IndexOf('<');
            if (lt < 0)
            {
                int sep = typeName.LastIndexOf("::", StringComparison.Ordinal);
                return sep >= 0 ? typeName.Substring(sep + 2) : typeName;
            }
            string head = typeName.Substring(0, lt);
            int headSep = head.LastIndexOf("::", StringComparison.Ordinal);
            return (headSep >= 0 ? head.Substring(headSep + 2) : head) + typeName.Substring(lt);
        }
    }
}
