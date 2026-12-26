#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    [CustomEditor(typeof(RilsBehaviour))]
    internal sealed class RilsBehaviourEditor : UnityEditor.Editor
    {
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

            if (_entryProp != null) EditorGUILayout.PropertyField(_entryProp);
            if (_disableOnErrorProp != null) EditorGUILayout.PropertyField(_disableOnErrorProp);

            serializedObject.ApplyModifiedProperties();

            var behaviour = (RilsBehaviour)target;
            RilsEntryAsset? entry = behaviour.Entry;
            if (entry == null)
            {
                return;
            }

            IReadOnlyList<RilsSerializedFieldSchema> fields = entry.SerializedFields;
            if (fields == null || fields.Count == 0)
            {
                return;
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Rils Serialized Fields", EditorStyles.boldLabel);

            bool isLive = Application.isPlaying && behaviour.HasLiveState;
            var liveSnapshot = new RilsSerializedFieldValue();
            int missingRequiredCount = 0;

            for (int i = 0; i < fields.Count; i++)
            {
                RilsSerializedFieldSchema schema = fields[i];
                if (!string.IsNullOrEmpty(schema.Header))
                {
                    EditorGUILayout.Space(4);
                    EditorGUILayout.LabelField(schema.Header, EditorStyles.boldLabel);
                }

                if (schema.Kind == RilsSerializedFieldKind.Unsupported)
                {
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUILayout.TextField(
                            new GUIContent(ObjectNames.NicifyVariableName(schema.Name), schema.Tooltip),
                            $"Unsupported ({schema.RilsType})");
                    }
                    continue;
                }

                RilsSerializedFieldValue? stored = behaviour.FindSerializedField(schema.Name);
                RilsSerializedFieldValue current;
                if (isLive && behaviour.TryReadLiveField(schema, liveSnapshot))
                {
                    current = liveSnapshot;
                }
                else if (stored != null && stored.HasOverride)
                {
                    current = stored;
                }
                else
                {
                    current = CreateDefaultDisplayValue(schema);
                }

                bool isOverridden = stored != null && stored.HasOverride;
                bool isMissingRequired = schema.IsRequiredReference && current.ObjectValue == null;
                if (isMissingRequired)
                {
                    missingRequiredCount++;
                }

                string labelText = ObjectNames.NicifyVariableName(schema.Name);
                if (schema.IsOption && schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    labelText += " (Optional)";
                }
                else if (!isLive && !isOverridden && !schema.IsRequiredReference)
                {
                    labelText += " (default)";
                }
                var label = new GUIContent(labelText, schema.Tooltip);

                Color prevBg = GUI.backgroundColor;
                if (isMissingRequired)
                {
                    GUI.backgroundColor = new Color(1f, 0.55f, 0.55f, 1f);
                }

                EditorGUI.BeginChangeCheck();
                RilsSerializedFieldValue edited = CloneValue(current);
                edited.Name = schema.Name;

                EditorGUILayout.BeginHorizontal();
                DrawFieldControl(schema, label, edited);
                if (!isLive && isOverridden && !schema.IsRequiredReference)
                {
                    if (GUILayout.Button(new GUIContent("↺", "Reset to Rils Default"), GUILayout.Width(24)))
                    {
                        Undo.RecordObject(behaviour, "Reset Rils Field");
                        behaviour.ClearSerializedFieldOverride(schema.Name);
                        EditorUtility.SetDirty(behaviour);
                        EditorGUILayout.EndHorizontal();
                        GUI.backgroundColor = prevBg;
                        continue;
                    }
                }
                EditorGUILayout.EndHorizontal();

                GUI.backgroundColor = prevBg;

                if (EditorGUI.EndChangeCheck())
                {
                    edited.HasOverride = true;
                    if (isLive)
                    {
                        behaviour.TryWriteLiveField(schema, edited);
                    }
                    else
                    {
                        Undo.RecordObject(behaviour, $"Edit Rils Field {schema.Name}");
                        behaviour.SetSerializedFieldOverride(edited);
                        EditorUtility.SetDirty(behaviour);
                    }
                }

                if (isMissingRequired)
                {
                    string shortType = ShortTypeName(schema.InnerTypeName);
                    EditorGUILayout.HelpBox(
                        $"Required field '{schema.Name}' ({shortType}) cannot be empty. " +
                        $"Assign a {shortType} or change the Rils type to Option<{shortType}>.",
                        MessageType.Error);
                }
            }

            if (isLive)
            {
                Repaint();
            }
            else if (missingRequiredCount > 0)
            {
                EditorGUILayout.Space(2);
                EditorGUILayout.HelpBox(
                    $"{missingRequiredCount} required Rils reference field(s) must be assigned before Play Mode.",
                    MessageType.Warning);
            }
        }

        private static void DrawFieldControl(
            RilsSerializedFieldSchema schema,
            GUIContent label,
            RilsSerializedFieldValue value)
        {
            if (schema.Kind == RilsSerializedFieldKind.UnityObject)
            {
                Type objType = RilsUnityTypeResolver.ResolveUnityObjectType(schema.InnerTypeName)
                    ?? typeof(UnityEngine.Object);
                UnityEngine.Object? picked = EditorGUILayout.ObjectField(
                    label,
                    value.ObjectValue,
                    objType,
                    allowSceneObjects: true);
                value.ObjectValue = picked;
                value.IsOptionNone = picked == null;
                return;
            }

            if (schema.IsOption)
            {
                bool hasValue = !value.IsOptionNone;
                bool nextHasValue = EditorGUILayout.ToggleLeft(
                    label,
                    hasValue,
                    GUILayout.Width(EditorGUIUtility.labelWidth));
                value.IsOptionNone = !nextHasValue;
                using (new EditorGUI.DisabledScope(!nextHasValue))
                {
                    DrawScalarOrInlineControl(schema, GUIContent.none, value);
                }
                return;
            }

            value.IsOptionNone = false;
            DrawScalarOrInlineControl(schema, label, value);
        }

        private static void DrawScalarOrInlineControl(
            RilsSerializedFieldSchema schema,
            GUIContent label,
            RilsSerializedFieldValue value)
        {
            switch (schema.Kind)
            {
                case RilsSerializedFieldKind.Bool:
                    value.BoolValue = EditorGUILayout.Toggle(label, value.BoolValue);
                    break;
                case RilsSerializedFieldKind.Int:
                    if (schema.HasRange)
                    {
                        value.LongValue = EditorGUILayout.IntSlider(
                            label,
                            (int)value.LongValue,
                            Mathf.RoundToInt(schema.RangeMin),
                            Mathf.RoundToInt(schema.RangeMax));
                    }
                    else
                    {
                        value.LongValue = EditorGUILayout.IntField(label, (int)value.LongValue);
                    }
                    break;
                case RilsSerializedFieldKind.Long:
                    value.LongValue = EditorGUILayout.LongField(label, value.LongValue);
                    break;
                case RilsSerializedFieldKind.Float:
                    if (schema.HasRange)
                    {
                        value.DoubleValue = EditorGUILayout.Slider(
                            label,
                            (float)value.DoubleValue,
                            schema.RangeMin,
                            schema.RangeMax);
                    }
                    else
                    {
                        value.DoubleValue = EditorGUILayout.FloatField(label, (float)value.DoubleValue);
                    }
                    break;
                case RilsSerializedFieldKind.Double:
                    value.DoubleValue = EditorGUILayout.DoubleField(label, value.DoubleValue);
                    break;
                case RilsSerializedFieldKind.String:
                    value.StringValue = EditorGUILayout.TextField(label, value.StringValue ?? string.Empty);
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
            }
        }

        private static RilsSerializedFieldValue CreateDefaultDisplayValue(RilsSerializedFieldSchema schema) =>
            new RilsSerializedFieldValue
            {
                Name = schema.Name,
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
            };

        private static string ShortTypeName(string typeName)
        {
            int idx = typeName.LastIndexOf("::", StringComparison.Ordinal);
            return idx >= 0 && idx + 2 < typeName.Length ? typeName.Substring(idx + 2) : typeName;
        }
    }
}
