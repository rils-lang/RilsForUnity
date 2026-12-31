#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Schema-driven live state snapshot node captured from an old VM before hot-reload
    /// and migrated by field name / variant name onto a freshly compiled VM layout.
    internal sealed class RilsHotReloadNode
    {
        internal enum NodeKind
        {
            Leaf = 0,
            Struct = 1,
            Enum = 2,
            Collection = 3,
        }

        internal readonly NodeKind Kind;
        internal readonly string InnerType;
        internal readonly bool IsOptionNone;

        // Leaf payload
        internal readonly RilsValue RawValue;
        internal readonly string? StringValue;
        internal readonly UnityEngine.Object? UnityObject;

        // Struct payload (field name -> child node)
        internal readonly Dictionary<string, RilsHotReloadNode>? Fields;

        // Enum payload (matched by VariantName across reloads)
        internal readonly string? VariantName;

        // Collection payload (`vec` / `set` use Elements; `map` uses MapEntries)
        internal readonly string? CollectionKind;
        internal readonly List<RilsHotReloadNode>? Elements;
        internal readonly List<(RilsHotReloadNode Key, RilsHotReloadNode Value)>? MapEntries;

        private RilsHotReloadNode(
            NodeKind kind,
            string innerType,
            bool isOptionNone = false,
            RilsValue rawValue = default,
            string? stringValue = null,
            UnityEngine.Object? unityObject = null,
            Dictionary<string, RilsHotReloadNode>? fields = null,
            string? variantName = null,
            string? collectionKind = null,
            List<RilsHotReloadNode>? elements = null,
            List<(RilsHotReloadNode Key, RilsHotReloadNode Value)>? mapEntries = null)
        {
            Kind = kind;
            InnerType = innerType;
            IsOptionNone = isOptionNone;
            RawValue = rawValue;
            StringValue = stringValue;
            UnityObject = unityObject;
            Fields = fields;
            VariantName = variantName;
            CollectionKind = collectionKind;
            Elements = elements;
            MapEntries = mapEntries;
        }

        internal static RilsHotReloadNode OptionNone(string innerType) =>
            new RilsHotReloadNode(NodeKind.Leaf, innerType, isOptionNone: true);

        internal static RilsHotReloadNode Leaf(
            string innerType,
            RilsValue rawValue,
            string? stringValue = null,
            UnityEngine.Object? unityObject = null) =>
            new RilsHotReloadNode(
                NodeKind.Leaf,
                innerType,
                rawValue: rawValue,
                stringValue: stringValue,
                unityObject: unityObject);

        internal static RilsHotReloadNode Struct(
            string innerType,
            Dictionary<string, RilsHotReloadNode> fields) =>
            new RilsHotReloadNode(NodeKind.Struct, innerType, fields: fields);

        internal static RilsHotReloadNode Enum(
            string innerType,
            string variantName,
            Dictionary<string, RilsHotReloadNode>? payloadFields = null) =>
            new RilsHotReloadNode(
                NodeKind.Enum,
                innerType,
                fields: payloadFields,
                variantName: variantName);

        internal static RilsHotReloadNode Sequence(
            string collectionKind,
            string elemInnerType,
            List<RilsHotReloadNode> elements) =>
            new RilsHotReloadNode(
                NodeKind.Collection,
                elemInnerType,
                collectionKind: collectionKind,
                elements: elements);

        internal static RilsHotReloadNode Map(
            string valInnerType,
            List<(RilsHotReloadNode Key, RilsHotReloadNode Value)> entries) =>
            new RilsHotReloadNode(
                NodeKind.Collection,
                valInnerType,
                collectionKind: "map",
                mapEntries: entries);
    }

    /// Per-reload schema cache + field-name-based state migrator.
    ///
    /// Guarantees safe schema evolution across hot-reloads (including private fields,
    /// nested structs, enums, and collections):
    /// - Fields added anywhere (end or middle) initialize cleanly with `Default::default()`.
    /// - Fields reordered or shifted by insertions migrate accurately by field name to their new `FieldIndex`.
    /// - Deleted fields are ignored silently.
    /// - Type-changed fields whose new type is incompatible skip migration and fall back to `Default`.
    /// - Enum variants match by variant name even if variant order changes.
    internal static class RilsHotReloadMigrator
    {
        private const int MaxDepth = 8;

        internal static RilsEventTypeSchema? GetOrParseSchema(
            RilsInstance instance,
            string typeName,
            Dictionary<string, RilsEventTypeSchema?> cache)
        {
            if (string.IsNullOrWhiteSpace(typeName)) return null;
            if (cache.TryGetValue(typeName, out RilsEventTypeSchema? cached))
            {
                return cached;
            }
            RilsEventTypeSchema? parsed = null;
            if (instance.TryGetTypeFieldsJson(typeName, out string json) && !string.IsNullOrEmpty(json))
            {
                try
                {
                    parsed = RilsEventTypeSchema.Parse(json);
                }
                catch
                {
                    parsed = null;
                }
            }
            cache[typeName] = parsed;
            return parsed;
        }

        /// Captures the full live runtime state (public + private fields) of `state`
        /// using the old VM's live `schema`.
        internal static RilsHotReloadNode? Capture(
            RilsScriptValue state,
            UnityObjectHandleTable handles,
            RilsEventTypeSchema schema)
        {
            if (schema.RootStruct == null) return null;
            var path = new List<RilsPathSegment>(6);
            Dictionary<string, RilsHotReloadNode> fields =
                CaptureStructFields(state, handles, schema, schema.RootStruct.Fields, path, 0);
            return RilsHotReloadNode.Struct(schema.RootStruct.Name, fields);
        }

        /// Builds `RilsFieldPathOverride` list against the NEW VM's `newSchema` by matching
        /// captured field names and variant names with type-compatibility verification.
        internal static List<RilsFieldPathOverride> BuildMigrationOverrides(
            RilsHotReloadNode snapshot,
            RilsEventTypeSchema newSchema,
            UnityObjectHandleTable newHandles)
        {
            var overrides = new List<RilsFieldPathOverride>();
            if (newSchema.RootStruct == null || snapshot.Kind != RilsHotReloadNode.NodeKind.Struct || snapshot.Fields == null)
            {
                return overrides;
            }
            var path = new List<RilsPathSegment>(6);
            EmitStructOverrides(snapshot.Fields, newSchema, newSchema.RootStruct.Fields, newHandles, path, overrides, 0);
            return overrides;
        }

        private static Dictionary<string, RilsHotReloadNode> CaptureStructFields(
            RilsScriptValue state,
            UnityObjectHandleTable handles,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.FieldInfo[] fields,
            List<RilsPathSegment> path,
            int depth)
        {
            var dict = new Dictionary<string, RilsHotReloadNode>(fields.Length, StringComparer.Ordinal);
            if (depth > MaxDepth) return dict;

            for (int i = 0; i < fields.Length; i++)
            {
                RilsEventTypeSchema.FieldInfo field = fields[i];
                path.Add(RilsPathSegment.Field(checked((uint)field.Index)));
                try
                {
                    RilsHotReloadNode? captured = CaptureField(state, handles, schema, field, path, depth);
                    if (captured != null)
                    {
                        dict[field.Name] = captured;
                    }
                }
                catch
                {
                    // Skip non-migratable runtime fields (e.g., closures, BehaviourRef<T>, opaque internals).
                }
                finally
                {
                    path.RemoveAt(path.Count - 1);
                }
            }
            return dict;
        }

        private static RilsHotReloadNode? CaptureField(
            RilsScriptValue state,
            UnityObjectHandleTable handles,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.FieldInfo field,
            List<RilsPathSegment> path,
            int depth)
        {
            if (depth > MaxDepth) return null;

            string colKind = field.CollectionKind;
            if (colKind == "vec" || colKind == "set" || colKind == "map")
            {
                RilsPathSegment[] arr = path.ToArray();
                state.GetPath(arr, out RilsFieldPathValueKind kind, out _, out int len);
                if (kind != RilsFieldPathValueKind.VecLen || len < 0) return null;

                if (colKind == "map")
                {
                    var keyField = new RilsEventTypeSchema.FieldInfo(0, "$k", field.KeyType);
                    var valField = new RilsEventTypeSchema.FieldInfo(
                        1,
                        "$v",
                        field.IsOption ? $"Option<{field.InnerType}>" : field.InnerType,
                        isOption: field.IsOption,
                        innerType: field.InnerType,
                        collectionKind: "none",
                        keyType: string.Empty,
                        transportTag: field.TransportTag,
                        isHostEnum: field.IsHostEnum,
                        isUserStruct: field.IsUserStruct,
                        isUserEnum: field.IsUserEnum);

                    var entries = new List<(RilsHotReloadNode, RilsHotReloadNode)>(len);
                    for (int elem = 0; elem < len; elem++)
                    {
                        path.Add(RilsPathSegment.Element(checked((uint)elem)));
                        try
                        {
                            RilsHotReloadNode? kNode = null;
                            RilsHotReloadNode? vNode = null;

                            path.Add(RilsPathSegment.Field(0));
                            try
                            {
                                kNode = CaptureSingleValue(state, handles, schema, keyField, path, depth + 1);
                            }
                            finally
                            {
                                path.RemoveAt(path.Count - 1);
                            }

                            path.Add(RilsPathSegment.Field(1));
                            try
                            {
                                vNode = CaptureSingleValue(state, handles, schema, valField, path, depth + 1);
                            }
                            finally
                            {
                                path.RemoveAt(path.Count - 1);
                            }

                            if (kNode != null && vNode != null)
                            {
                                entries.Add((kNode, vNode));
                            }
                        }
                        finally
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                    }
                    return RilsHotReloadNode.Map(field.InnerType, entries);
                }
                else
                {
                    var elemField = new RilsEventTypeSchema.FieldInfo(
                        0,
                        "$e",
                        field.IsOption ? $"Option<{field.InnerType}>" : field.InnerType,
                        isOption: field.IsOption,
                        innerType: field.InnerType,
                        collectionKind: "none",
                        keyType: string.Empty,
                        transportTag: field.TransportTag,
                        isHostEnum: field.IsHostEnum,
                        isUserStruct: field.IsUserStruct,
                        isUserEnum: field.IsUserEnum);

                    var list = new List<RilsHotReloadNode>(len);
                    for (int elem = 0; elem < len; elem++)
                    {
                        path.Add(RilsPathSegment.Element(checked((uint)elem)));
                        try
                        {
                            RilsHotReloadNode? node = CaptureSingleValue(state, handles, schema, elemField, path, depth + 1);
                            if (node != null)
                            {
                                list.Add(node);
                            }
                        }
                        finally
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                    }
                    return RilsHotReloadNode.Sequence(colKind, field.InnerType, list);
                }
            }

            return CaptureSingleValue(state, handles, schema, field, path, depth);
        }

        private static RilsHotReloadNode? CaptureSingleValue(
            RilsScriptValue state,
            UnityObjectHandleTable handles,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.FieldInfo field,
            List<RilsPathSegment> path,
            int depth)
        {
            if (depth > MaxDepth) return null;

            bool isStruct = field.IsUserStruct || schema.Structs.ContainsKey(field.InnerType);
            bool isEnum = !field.IsHostEnum && (field.IsUserEnum || schema.Enums.ContainsKey(field.InnerType));

            if (isStruct)
            {
                // Non-Option user struct: capture nested fields recursively.
                if (field.IsOption)
                {
                    // Option<UserStruct>: only capture None safely (VM GetPath cannot materialize Some(Record) as scalar).
                    try
                    {
                        state.GetPath(path.ToArray(), out RilsFieldPathValueKind optKind, out _, out _);
                        if (optKind == RilsFieldPathValueKind.OptionNone)
                        {
                            return RilsHotReloadNode.OptionNone(field.InnerType);
                        }
                    }
                    catch
                    {
                        // Ignore Some(Record) or unsupported layout.
                    }
                    return null;
                }

                if (schema.Structs.TryGetValue(field.InnerType, out RilsEventTypeSchema.StructDef? nested))
                {
                    Dictionary<string, RilsHotReloadNode> childFields =
                        CaptureStructFields(state, handles, schema, nested.Fields, path, depth + 1);
                    return RilsHotReloadNode.Struct(nested.Name, childFields);
                }
                return null;
            }

            if (isEnum)
            {
                if (!schema.Enums.TryGetValue(field.InnerType, out RilsEventTypeSchema.EnumDef? enumDef))
                {
                    return null;
                }
                state.GetPath(path.ToArray(), out RilsFieldPathValueKind evKind, out uint variantIdx, out _);
                if (evKind == RilsFieldPathValueKind.OptionNone)
                {
                    return RilsHotReloadNode.OptionNone(enumDef.Name);
                }
                if (evKind != RilsFieldPathValueKind.EnumVariant && evKind != RilsFieldPathValueKind.OptionSomeEnum)
                {
                    return null;
                }
                if (variantIdx >= (uint)enumDef.Variants.Length)
                {
                    return null;
                }
                RilsEventTypeSchema.VariantInfo variant = enumDef.Variants[variantIdx];
                Dictionary<string, RilsHotReloadNode>? payload = null;
                if (!variant.IsUnit && variant.Fields.Length > 0)
                {
                    payload = CaptureStructFields(state, handles, schema, variant.Fields, path, depth + 1);
                }
                return RilsHotReloadNode.Enum(enumDef.Name, variant.Name, payload);
            }

            // Leaf scalar / string / inline value / host handle / host enum
            RilsValue raw = state.GetPath(path.ToArray(), out RilsFieldPathValueKind leafKind, out _, out _);
            if (leafKind == RilsFieldPathValueKind.OptionNone)
            {
                return RilsHotReloadNode.OptionNone(field.InnerType);
            }
            if (leafKind != RilsFieldPathValueKind.Value && leafKind != RilsFieldPathValueKind.OptionSome)
            {
                return null;
            }

            if (raw.Tag == RilsValueTag.String)
            {
                return RilsHotReloadNode.Leaf(field.InnerType, default, stringValue: raw.AsString());
            }
            if (raw.Tag == RilsValueTag.HostHandle)
            {
                RilsObjectHandle h = raw.AsHostHandle(handles.SessionId);
                if (h.ObjectId == 0)
                {
                    return RilsHotReloadNode.Leaf(field.InnerType, raw, unityObject: null);
                }
                if (handles.TryResolve<UnityEngine.Object>(h, out UnityEngine.Object? obj))
                {
                    return RilsHotReloadNode.Leaf(field.InnerType, raw, unityObject: obj);
                }
                return null;
            }

            return RilsHotReloadNode.Leaf(field.InnerType, raw);
        }

        private static void EmitStructOverrides(
            Dictionary<string, RilsHotReloadNode> capturedFields,
            RilsEventTypeSchema newSchema,
            RilsEventTypeSchema.FieldInfo[] newFields,
            UnityObjectHandleTable newHandles,
            List<RilsPathSegment> path,
            List<RilsFieldPathOverride> overrides,
            int depth)
        {
            if (depth > MaxDepth) return;

            for (int i = 0; i < newFields.Length; i++)
            {
                RilsEventTypeSchema.FieldInfo newField = newFields[i];
                if (!capturedFields.TryGetValue(newField.Name, out RilsHotReloadNode? oldNode))
                {
                    // Newly added field: leave to Default::default().
                    continue;
                }

                path.Add(RilsPathSegment.Field(checked((uint)newField.Index)));
                try
                {
                    EmitFieldOverride(oldNode, newSchema, newField, newHandles, path, overrides, depth);
                }
                finally
                {
                    path.RemoveAt(path.Count - 1);
                }
            }
        }

        private static void EmitFieldOverride(
            RilsHotReloadNode oldNode,
            RilsEventTypeSchema newSchema,
            RilsEventTypeSchema.FieldInfo newField,
            UnityObjectHandleTable newHandles,
            List<RilsPathSegment> path,
            List<RilsFieldPathOverride> overrides,
            int depth)
        {
            if (depth > MaxDepth) return;

            string colKind = newField.CollectionKind;
            if (colKind == "vec" || colKind == "set" || colKind == "map")
            {
                if (oldNode.Kind != RilsHotReloadNode.NodeKind.Collection
                    || !string.Equals(oldNode.CollectionKind, colKind, StringComparison.Ordinal))
                {
                    return;
                }

                if (colKind == "map")
                {
                    if (oldNode.MapEntries == null) return;
                    var keyField = new RilsEventTypeSchema.FieldInfo(0, "$k", newField.KeyType);
                    var valField = new RilsEventTypeSchema.FieldInfo(
                        1,
                        "$v",
                        newField.IsOption ? $"Option<{newField.InnerType}>" : newField.InnerType,
                        isOption: newField.IsOption,
                        innerType: newField.InnerType,
                        collectionKind: "none",
                        keyType: string.Empty,
                        transportTag: newField.TransportTag,
                        isHostEnum: newField.IsHostEnum,
                        isUserStruct: newField.IsUserStruct,
                        isUserEnum: newField.IsUserEnum);

                    int count = oldNode.MapEntries.Count;
                    overrides.Add(RilsFieldPathOverride.VecLength(path.ToArray(), count));
                    for (int elem = 0; elem < count; elem++)
                    {
                        (RilsHotReloadNode kNode, RilsHotReloadNode vNode) = oldNode.MapEntries[elem];
                        path.Add(RilsPathSegment.Element(checked((uint)elem)));
                        try
                        {
                            path.Add(RilsPathSegment.Field(0));
                            try
                            {
                                EmitSingleValueOverride(kNode, newSchema, keyField, newHandles, path, overrides, depth + 1);
                            }
                            finally
                            {
                                path.RemoveAt(path.Count - 1);
                            }

                            path.Add(RilsPathSegment.Field(1));
                            try
                            {
                                EmitSingleValueOverride(vNode, newSchema, valField, newHandles, path, overrides, depth + 1);
                            }
                            finally
                            {
                                path.RemoveAt(path.Count - 1);
                            }
                        }
                        finally
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                    }
                }
                else
                {
                    if (oldNode.Elements == null) return;
                    var elemField = new RilsEventTypeSchema.FieldInfo(
                        0,
                        "$e",
                        newField.IsOption ? $"Option<{newField.InnerType}>" : newField.InnerType,
                        isOption: newField.IsOption,
                        innerType: newField.InnerType,
                        collectionKind: "none",
                        keyType: string.Empty,
                        transportTag: newField.TransportTag,
                        isHostEnum: newField.IsHostEnum,
                        isUserStruct: newField.IsUserStruct,
                        isUserEnum: newField.IsUserEnum);

                    int count = oldNode.Elements.Count;
                    overrides.Add(RilsFieldPathOverride.VecLength(path.ToArray(), count));
                    for (int elem = 0; elem < count; elem++)
                    {
                        path.Add(RilsPathSegment.Element(checked((uint)elem)));
                        try
                        {
                            EmitSingleValueOverride(oldNode.Elements[elem], newSchema, elemField, newHandles, path, overrides, depth + 1);
                        }
                        finally
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                    }
                }
                return;
            }

            EmitSingleValueOverride(oldNode, newSchema, newField, newHandles, path, overrides, depth);
        }

        private static void EmitSingleValueOverride(
            RilsHotReloadNode oldNode,
            RilsEventTypeSchema newSchema,
            RilsEventTypeSchema.FieldInfo newField,
            UnityObjectHandleTable newHandles,
            List<RilsPathSegment> path,
            List<RilsFieldPathOverride> overrides,
            int depth)
        {
            if (depth > MaxDepth) return;

            bool isStruct = newField.IsUserStruct || newSchema.Structs.ContainsKey(newField.InnerType);
            bool isEnum = !newField.IsHostEnum && (newField.IsUserEnum || newSchema.Enums.ContainsKey(newField.InnerType));

            if (oldNode.IsOptionNone)
            {
                if (newField.IsOption)
                {
                    overrides.Add(RilsFieldPathOverride.OptionNone(path.ToArray()));
                }
                return;
            }

            if (isStruct)
            {
                if (newField.IsOption || oldNode.Kind != RilsHotReloadNode.NodeKind.Struct || oldNode.Fields == null)
                {
                    return;
                }
                if (!TypesMatchByName(oldNode.InnerType, newField.InnerType))
                {
                    return;
                }
                if (newSchema.Structs.TryGetValue(newField.InnerType, out RilsEventTypeSchema.StructDef? nested))
                {
                    EmitStructOverrides(oldNode.Fields, newSchema, nested.Fields, newHandles, path, overrides, depth + 1);
                }
                return;
            }

            if (isEnum)
            {
                if (oldNode.Kind != RilsHotReloadNode.NodeKind.Enum || string.IsNullOrEmpty(oldNode.VariantName))
                {
                    return;
                }
                if (!TypesMatchByName(oldNode.InnerType, newField.InnerType))
                {
                    return;
                }
                if (!newSchema.Enums.TryGetValue(newField.InnerType, out RilsEventTypeSchema.EnumDef? enumDef)
                    || !enumDef.TryGetVariant(oldNode.VariantName!, out RilsEventTypeSchema.VariantInfo? newVariant)
                    || newVariant == null)
                {
                    return;
                }
                overrides.Add(newField.IsOption
                    ? RilsFieldPathOverride.OptionSomeEnum(path.ToArray(), checked((uint)newVariant.Index))
                    : RilsFieldPathOverride.Enum(path.ToArray(), checked((uint)newVariant.Index)));

                if (!newVariant.IsUnit && newVariant.Fields.Length > 0 && oldNode.Fields != null)
                {
                    EmitStructOverrides(oldNode.Fields, newSchema, newVariant.Fields, newHandles, path, overrides, depth + 1);
                }
                return;
            }

            // Leaf value compatibility check
            if (oldNode.Kind != RilsHotReloadNode.NodeKind.Leaf) return;
            if (!TypesMatchByName(oldNode.InnerType, newField.InnerType)) return;

            RilsValue targetVal;
            if (oldNode.StringValue != null)
            {
                targetVal = RilsValue.From(oldNode.StringValue);
            }
            else if (oldNode.RawValue.Tag == RilsValueTag.HostHandle)
            {
                if (oldNode.UnityObject != null)
                {
                    targetVal = RilsValue.From(newHandles.Acquire(oldNode.UnityObject));
                }
                else
                {
                    targetVal = RilsValue.From(default(RilsObjectHandle));
                }
            }
            else
            {
                if (newField.TransportTag >= 0 && (int)oldNode.RawValue.Tag != newField.TransportTag)
                {
                    return;
                }
                targetVal = oldNode.RawValue;
            }

            overrides.Add(newField.IsOption
                ? RilsFieldPathOverride.OptionSome(path.ToArray(), targetVal)
                : RilsFieldPathOverride.Leaf(path.ToArray(), targetVal));
        }

        private static bool TypesMatchByName(string oldType, string newType)
        {
            if (string.Equals(oldType, newType, StringComparison.Ordinal)) return true;
            // Handle crate-qualified vs unqualified names gracefully if needed.
            int oldSep = oldType.LastIndexOf("::", StringComparison.Ordinal);
            int newSep = newType.LastIndexOf("::", StringComparison.Ordinal);
            string oldShort = oldSep >= 0 ? oldType.Substring(oldSep + 2) : oldType;
            string newShort = newSep >= 0 ? newType.Substring(newSep + 2) : newType;
            return string.Equals(oldShort, newShort, StringComparison.Ordinal);
        }
    }
}
