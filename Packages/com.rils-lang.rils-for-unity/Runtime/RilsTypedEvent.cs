#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Marker interface implemented by C# structs generated from `#[unity(event)]` Rils structs and enums.
    public interface IRilsEvent
    {
        /// Fully qualified Rils type name (e.g. `"mini_game::PhaseChangedEvent"`).
        string RilsTypeName { get; }
    }

    /// Zero-reflection bidirectional codec registered by generated `#[unity(event)]` C# structs.
    public interface IRilsEventCodec<T> where T : struct, IRilsEvent
    {
        string RilsTypeName { get; }
        T ReadFrom(RilsInstance instance, ulong payloadHandle, UnityObjectHandleTable handles);
        ulong WriteTo(RilsInstance instance, in T value, UnityObjectHandleTable handles);
    }

    /// Static codec registry for generated `#[unity(event)]` strongly-typed C# events.
    public static class RilsEventCodecRegistry
    {
        private static class Slot<T> where T : struct, IRilsEvent
        {
            internal static IRilsEventCodec<T>? Codec;
        }

        public static void Register<T>(IRilsEventCodec<T> codec) where T : struct, IRilsEvent
        {
            if (codec == null) throw new ArgumentNullException(nameof(codec));
            Slot<T>.Codec = codec;
        }

        public static bool TryGet<T>(out IRilsEventCodec<T>? codec) where T : struct, IRilsEvent
        {
            codec = Slot<T>.Codec;
            return codec != null;
        }

        public static IRilsEventCodec<T> GetRequired<T>() where T : struct, IRilsEvent
        {
            IRilsEventCodec<T>? codec = Slot<T>.Codec;
            if (codec == null)
            {
                throw new InvalidOperationException(
                    $"No IRilsEventCodec registered for '{typeof(T).FullName}'. " +
                    "Ensure 'Rils/Generate Unity Bindings' (or Event codegen) has been run.");
            }
            return codec;
        }
    }

    /// Delegate for Tier 1 zero-recompile dynamic event subscribers (`RilsEventBus.SubscribeRaw`).
    public delegate void RilsRawEventHandler(in RilsEventView e);

    /// Runtime conversion helpers shared by Tier 1 (`RilsEventView` / `RilsEventBuilder`) and
    /// Tier 2 generated `IRilsEventCodec<T>` implementations.
    public static class RilsEventCodecHelpers
    {
        public static RilsValue PackVector2(Vector2 v) =>
            RilsValue.From(RilsInlineValue.FromF32(v.x, v.y));

        public static RilsValue PackVector3(Vector3 v) =>
            RilsValue.From(RilsInlineValue.FromF32(v.x, v.y, v.z));

        public static RilsValue PackVector4(Vector4 v) =>
            RilsValue.From(RilsInlineValue.FromF32(v.x, v.y, v.z, v.w));

        public static RilsValue PackQuaternion(Quaternion q) =>
            RilsValue.From(RilsInlineValue.FromF32(q.x, q.y, q.z, q.w));

        public static RilsValue PackColor(Color c) =>
            RilsValue.From(RilsInlineValue.FromF32(c.r, c.g, c.b, c.a));

        public static Vector2 UnpackVector2(RilsValue val)
        {
            RilsInlineValue iv = val.AsInlineValue();
            return new Vector2(iv.GetF32(0), iv.GetF32(1));
        }

        public static Vector3 UnpackVector3(RilsValue val)
        {
            RilsInlineValue iv = val.AsInlineValue();
            return new Vector3(iv.GetF32(0), iv.GetF32(1), iv.GetF32(2));
        }

        public static Vector4 UnpackVector4(RilsValue val)
        {
            RilsInlineValue iv = val.AsInlineValue();
            return new Vector4(iv.GetF32(0), iv.GetF32(1), iv.GetF32(2), iv.GetF32(3));
        }

        public static Quaternion UnpackQuaternion(RilsValue val)
        {
            RilsInlineValue iv = val.AsInlineValue();
            return new Quaternion(iv.GetF32(0), iv.GetF32(1), iv.GetF32(2), iv.GetF32(3));
        }

        public static Color UnpackColor(RilsValue val)
        {
            RilsInlineValue iv = val.AsInlineValue();
            return new Color(iv.GetF32(0), iv.GetF32(1), iv.GetF32(2), iv.GetF32(3));
        }

        public static RilsValue PackObject(UnityEngine.Object obj, UnityObjectHandleTable handles)
        {
            if (obj == null)
            {
                throw new ArgumentNullException(nameof(obj), "Cannot pack a null UnityEngine.Object into a non-Option Rils field.");
            }
            return RilsValue.From(handles.Acquire(obj));
        }

        public static T? UnpackObject<T>(RilsValue val, UnityObjectHandleTable handles) where T : UnityEngine.Object
        {
            RilsObjectHandle handle = val.AsHostHandle(handles.SessionId);
            if (handle.ObjectId == 0) return null;
            return handles.TryResolve(handle, out T? resolved) ? resolved : null;
        }

        public static RilsValue ReadLeaf(
            RilsInstance instance,
            ulong payloadHandle,
            ReadOnlySpan<RilsPathSegment> path)
        {
            return instance.GetPathByHandle(payloadHandle, path, out _, out _, out _);
        }

        public static bool TryReadOptionLeaf(
            RilsInstance instance,
            ulong payloadHandle,
            ReadOnlySpan<RilsPathSegment> path,
            out RilsValue value)
        {
            value = instance.GetPathByHandle(payloadHandle, path, out RilsFieldPathValueKind kind, out _, out _);
            return kind == RilsFieldPathValueKind.OptionSome;
        }

        public static uint ReadEnumTag(
            RilsInstance instance,
            ulong payloadHandle,
            ReadOnlySpan<RilsPathSegment> path)
        {
            instance.GetPathByHandle(payloadHandle, path, out _, out uint variant, out _);
            return variant;
        }

        public static bool TryReadOptionEnumTag(
            RilsInstance instance,
            ulong payloadHandle,
            ReadOnlySpan<RilsPathSegment> path,
            out uint variant)
        {
            instance.GetPathByHandle(payloadHandle, path, out RilsFieldPathValueKind kind, out variant, out _);
            return kind == RilsFieldPathValueKind.OptionSomeEnum;
        }

        public static int ReadCollectionLength(
            RilsInstance instance,
            ulong payloadHandle,
            ReadOnlySpan<RilsPathSegment> path)
        {
            instance.GetPathByHandle(payloadHandle, path, out _, out _, out int len);
            return len;
        }

        public static RilsPathSegment[] CombinePath(RilsPathSegment[] prefix, RilsPathSegment next)
        {
            var result = new RilsPathSegment[prefix.Length + 1];
            Array.Copy(prefix, result, prefix.Length);
            result[prefix.Length] = next;
            return result;
        }

        public static RilsPathSegment[] CombinePath(RilsPathSegment[] prefix, RilsPathSegment a, RilsPathSegment b)
        {
            var result = new RilsPathSegment[prefix.Length + 2];
            Array.Copy(prefix, result, prefix.Length);
            result[prefix.Length] = a;
            result[prefix.Length + 1] = b;
            return result;
        }
    }

    /// Lightweight parsed schema for a Rils struct or enum (parsed from `rils_instance_write_type_fields_json`),
    /// cached per `(RilsInstance, typeName)` for Tier 1 dynamic `RilsEventView` and `RilsEventBuilder`.
    public sealed class RilsEventTypeSchema
    {
        public sealed class FieldInfo
        {
            public readonly int Index;
            public readonly string Name;
            public readonly string RilsType;
            public readonly bool IsOption;
            public readonly string InnerType;
            public readonly string CollectionKind;
            public readonly string KeyType;
            public readonly int TransportTag;
            public readonly bool IsHostEnum;
            public readonly bool IsUserStruct;
            public readonly bool IsUserEnum;
            public readonly bool IsPublic;

            internal FieldInfo(
                int index,
                string name,
                string rilsType,
                bool? isOption = null,
                string? innerType = null,
                string? collectionKind = null,
                string? keyType = null,
                int transportTag = -1,
                bool isHostEnum = false,
                bool isUserStruct = false,
                bool isUserEnum = false,
                bool isPublic = true)
            {
                Index = index;
                Name = name;
                RilsType = rilsType;
                TransportTag = transportTag;
                IsHostEnum = isHostEnum;
                IsUserStruct = isUserStruct;
                IsUserEnum = isUserEnum;
                IsPublic = isPublic;

                if (collectionKind != null && innerType != null && isOption.HasValue)
                {
                    CollectionKind = collectionKind;
                    KeyType = keyType ?? string.Empty;
                    IsOption = isOption.Value;
                    InnerType = innerType;
                }
                else
                {
                    InferTypeShape(
                        rilsType,
                        out CollectionKind,
                        out KeyType,
                        out IsOption,
                        out InnerType);
                }
            }

            internal static void InferTypeShape(
                string rawType,
                out string collectionKind,
                out string keyType,
                out bool isOption,
                out string innerType)
            {
                string t = (rawType ?? string.Empty).Trim();
                bool outerOpt = UnwrapGeneric(t, "Option", out string afterOpt);
                string cur = outerOpt ? afterOpt : t;
                keyType = string.Empty;

                if (UnwrapGeneric(cur, "Vec", out string vecElem))
                {
                    collectionKind = "vec";
                    isOption = UnwrapGeneric(vecElem, "Option", out string optElem);
                    innerType = isOption ? optElem : vecElem;
                    return;
                }
                if (UnwrapGeneric(cur, "HashSet", out string setElem))
                {
                    collectionKind = "set";
                    isOption = UnwrapGeneric(setElem, "Option", out string optElem);
                    innerType = isOption ? optElem : setElem;
                    return;
                }
                if (UnwrapGeneric(cur, "HashMap", out string mapArgs)
                    && SplitTopLevelTwoArgs(mapArgs, out string kArg, out string vArg))
                {
                    collectionKind = "map";
                    keyType = kArg;
                    isOption = UnwrapGeneric(vArg, "Option", out string optVal);
                    innerType = isOption ? optVal : vArg;
                    return;
                }

                collectionKind = "none";
                isOption = outerOpt;
                innerType = cur;
            }

            private static bool UnwrapGeneric(string text, string wrapper, out string inner)
            {
                int prefixLen = wrapper.Length + 1;
                if (text.Length > prefixLen
                    && text.StartsWith(wrapper, StringComparison.Ordinal)
                    && text[wrapper.Length] == '<'
                    && text[text.Length - 1] == '>')
                {
                    inner = text.Substring(prefixLen, text.Length - prefixLen - 1).Trim();
                    return true;
                }
                inner = string.Empty;
                return false;
            }

            private static bool SplitTopLevelTwoArgs(string args, out string first, out string second)
            {
                int depth = 0;
                for (int i = 0; i < args.Length; i++)
                {
                    char c = args[i];
                    if (c == '<' || c == '(' || c == '[') depth++;
                    else if (c == '>' || c == ')' || c == ']') depth--;
                    else if (c == ',' && depth == 0)
                    {
                        first = args.Substring(0, i).Trim();
                        second = args.Substring(i + 1).Trim();
                        return true;
                    }
                }
                first = string.Empty;
                second = string.Empty;
                return false;
            }
        }

        public sealed class VariantInfo
        {
            public readonly int Index;
            public readonly string Name;
            public readonly bool IsUnit;
            public readonly string Kind;
            public readonly FieldInfo[] Fields;
            private readonly Dictionary<string, FieldInfo> _fieldsByName;

            internal VariantInfo(int index, string name, bool isUnit, string kind, FieldInfo[] fields)
            {
                Index = index;
                Name = name;
                IsUnit = isUnit;
                Kind = kind;
                Fields = fields;
                _fieldsByName = new Dictionary<string, FieldInfo>(fields.Length, StringComparer.Ordinal);
                for (int i = 0; i < fields.Length; i++)
                {
                    _fieldsByName[fields[i].Name] = fields[i];
                }
            }

            public bool TryGetField(string name, out FieldInfo? field) =>
                _fieldsByName.TryGetValue(name, out field);
        }

        public sealed class StructDef
        {
            public readonly string Name;
            public readonly FieldInfo[] Fields;
            private readonly Dictionary<string, FieldInfo> _fieldsByName;

            internal StructDef(string name, FieldInfo[] fields)
            {
                Name = name;
                Fields = fields;
                _fieldsByName = new Dictionary<string, FieldInfo>(fields.Length, StringComparer.Ordinal);
                for (int i = 0; i < fields.Length; i++)
                {
                    _fieldsByName[fields[i].Name] = fields[i];
                }
            }

            public bool TryGetField(string name, out FieldInfo? field) =>
                _fieldsByName.TryGetValue(name, out field);
        }

        public sealed class EnumDef
        {
            public readonly string Name;
            public readonly VariantInfo[] Variants;
            private readonly Dictionary<string, VariantInfo> _variantsByName;

            internal EnumDef(string name, VariantInfo[] variants)
            {
                Name = name;
                Variants = variants;
                _variantsByName = new Dictionary<string, VariantInfo>(variants.Length, StringComparer.Ordinal);
                for (int i = 0; i < variants.Length; i++)
                {
                    _variantsByName[variants[i].Name] = variants[i];
                }
            }

            public bool TryGetVariant(string name, out VariantInfo? variant) =>
                _variantsByName.TryGetValue(name, out variant);
        }

        public string Name { get; }
        public bool IsEnum { get; }
        public StructDef? RootStruct { get; }
        public EnumDef? RootEnum { get; }
        public Dictionary<string, StructDef> Structs { get; }
        public Dictionary<string, EnumDef> Enums { get; }

        private RilsEventTypeSchema(
            string name,
            bool isEnum,
            StructDef? rootStruct,
            EnumDef? rootEnum,
            Dictionary<string, StructDef> structs,
            Dictionary<string, EnumDef> enums)
        {
            Name = name;
            IsEnum = isEnum;
            RootStruct = rootStruct;
            RootEnum = rootEnum;
            Structs = structs;
            Enums = enums;
        }

        internal static RilsEventTypeSchema Parse(string json)
        {
            var parser = new JsonCursor(json);
            var rootObj = parser.ReadObject();
            string name = GetString(rootObj, "name");
            string kind = GetString(rootObj, "kind");
            bool isEnum = string.Equals(kind, "enum", StringComparison.Ordinal);

            var structs = new Dictionary<string, StructDef>(StringComparer.Ordinal);
            var enums = new Dictionary<string, EnumDef>(StringComparer.Ordinal);

            StructDef? rootStruct = null;
            EnumDef? rootEnum = null;
            if (isEnum)
            {
                VariantInfo[] variants = ParseVariants(rootObj, "variants");
                rootEnum = new EnumDef(name, variants);
                enums[name] = rootEnum;
            }
            else
            {
                FieldInfo[] fields = ParseFields(rootObj, "fields");
                rootStruct = new StructDef(name, fields);
                structs[name] = rootStruct;
            }

            if (rootObj.TryGetValue("structs", out object? structsObj) && structsObj is List<object?> structList)
            {
                for (int i = 0; i < structList.Count; i++)
                {
                    if (structList[i] is Dictionary<string, object?> sd)
                    {
                        string sName = GetString(sd, "name");
                        structs[sName] = new StructDef(sName, ParseFields(sd, "fields"));
                    }
                }
            }
            if (rootObj.TryGetValue("enums", out object? enumsObj) && enumsObj is List<object?> enumList)
            {
                for (int i = 0; i < enumList.Count; i++)
                {
                    if (enumList[i] is Dictionary<string, object?> ed)
                    {
                        string eName = GetString(ed, "name");
                        enums[eName] = new EnumDef(eName, ParseVariants(ed, "variants"));
                    }
                }
            }

            return new RilsEventTypeSchema(name, isEnum, rootStruct, rootEnum, structs, enums);
        }

        private static FieldInfo[] ParseFields(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || raw is not List<object?> list)
            {
                return Array.Empty<FieldInfo>();
            }
            var result = new FieldInfo[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var fd = (Dictionary<string, object?>)list[i]!;
                int idx = GetInt(fd, "index", i);
                string fName = GetString(fd, "name");
                string fType = GetString(fd, "type");
                bool? isOpt = fd.TryGetValue("isOption", out object? optObj) && optObj is bool bOpt ? bOpt : (bool?)null;
                string? innerType = fd.TryGetValue("innerType", out object? inObj) && inObj is string sIn ? sIn : null;
                string? colKind = fd.TryGetValue("collectionKind", out object? colObj) && colObj is string sCol ? sCol : null;
                string? keyType = fd.TryGetValue("keyType", out object? keyObj) && keyObj is string sKey ? sKey : null;
                int transportTag = GetInt(fd, "transportTag", -1);
                bool isHostEnum = GetBool(fd, "isHostEnum", false);
                bool isUserStruct = GetBool(fd, "isUserStruct", false);
                bool isUserEnum = GetBool(fd, "isUserEnum", false);
                bool isPublic = GetBool(fd, "isPublic", true);
                result[i] = new FieldInfo(
                    idx,
                    fName,
                    fType,
                    isOpt,
                    innerType,
                    colKind,
                    keyType,
                    transportTag,
                    isHostEnum,
                    isUserStruct,
                    isUserEnum,
                    isPublic);
            }
            return result;
        }

        private static VariantInfo[] ParseVariants(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || raw is not List<object?> list)
            {
                return Array.Empty<VariantInfo>();
            }
            var result = new VariantInfo[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var vd = (Dictionary<string, object?>)list[i]!;
                int idx = GetInt(vd, "index", i);
                string vName = GetString(vd, "name");
                bool isUnit = GetBool(vd, "isUnit", true);
                string vKind = GetString(vd, "kind");
                FieldInfo[] fields = ParseFields(vd, "fields");
                result[i] = new VariantInfo(idx, vName, isUnit, vKind, fields);
            }
            return result;
        }

        private static string GetString(Dictionary<string, object?> obj, string key) =>
            obj.TryGetValue(key, out object? v) && v is string s ? s : string.Empty;

        private static int GetInt(Dictionary<string, object?> obj, string key, int fallback) =>
            obj.TryGetValue(key, out object? v) && v is double d ? (int)d : fallback;

        private static bool GetBool(Dictionary<string, object?> obj, string key, bool fallback) =>
            obj.TryGetValue(key, out object? v) && v is bool b ? b : fallback;

        private ref struct JsonCursor
        {
            private readonly string _text;
            private int _pos;

            internal JsonCursor(string text)
            {
                _text = text;
                _pos = 0;
            }

            internal Dictionary<string, object?> ReadObject()
            {
                SkipWs();
                Expect('{');
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);
                SkipWs();
                if (Peek() == '}') { _pos++; return map; }
                while (true)
                {
                    SkipWs();
                    string key = ReadString();
                    SkipWs();
                    Expect(':');
                    object? val = ReadValue();
                    map[key] = val;
                    SkipWs();
                    char ch = Peek();
                    if (ch == ',') { _pos++; continue; }
                    if (ch == '}') { _pos++; break; }
                    throw new FormatException($"Unexpected char '{ch}' in type schema JSON at {_pos}.");
                }
                return map;
            }

            private List<object?> ReadArray()
            {
                SkipWs();
                Expect('[');
                var list = new List<object?>();
                SkipWs();
                if (Peek() == ']') { _pos++; return list; }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipWs();
                    char ch = Peek();
                    if (ch == ',') { _pos++; continue; }
                    if (ch == ']') { _pos++; break; }
                    throw new FormatException($"Unexpected char '{ch}' in type schema JSON array at {_pos}.");
                }
                return list;
            }

            private object? ReadValue()
            {
                SkipWs();
                char ch = Peek();
                if (ch == '{') return ReadObject();
                if (ch == '[') return ReadArray();
                if (ch == '"') return ReadString();
                if (ch == 't') { _pos += 4; return true; }
                if (ch == 'f') { _pos += 5; return false; }
                if (ch == 'n') { _pos += 4; return null; }
                return ReadNumber();
            }

            private string ReadString()
            {
                Expect('"');
                int start = _pos;
                bool hasEscape = false;
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '\\') { hasEscape = true; _pos++; continue; }
                    if (c == '"')
                    {
                        if (!hasEscape) return _text.Substring(start, _pos - start - 1);
                        return Unescape(_text.Substring(start, _pos - start - 1));
                    }
                }
                throw new FormatException("Unterminated JSON string in type schema.");
            }

            private static string Unescape(string raw)
            {
                var sb = new System.Text.StringBuilder(raw.Length);
                for (int i = 0; i < raw.Length; i++)
                {
                    char c = raw[i];
                    if (c == '\\' && i + 1 < raw.Length)
                    {
                        char next = raw[++i];
                        sb.Append(next switch
                        {
                            '"' => '"',
                            '\\' => '\\',
                            '/' => '/',
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            _ => next,
                        });
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }

            private double ReadNumber()
            {
                int start = _pos;
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        _pos++;
                    else break;
                }
                return double.Parse(_text.Substring(start, _pos - start), System.Globalization.CultureInfo.InvariantCulture);
            }

            private void SkipWs()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
            }

            private char Peek() => _pos < _text.Length ? _text[_pos] : '\0';

            private void Expect(char expected)
            {
                if (_pos >= _text.Length || _text[_pos] != expected)
                    throw new FormatException($"Expected '{expected}' in type schema JSON at {_pos}.");
                _pos++;
            }
        }
    }

    /// Zero-allocation Tier 1 dynamic view over a live Rils event struct or enum payload.
    /// Valid only for the synchronous duration of the `RilsRawEventHandler` callback.
    public readonly ref struct RilsEventView
    {
        private readonly RilsInstance _instance;
        private readonly ulong _payloadHandle;
        private readonly UnityObjectHandleTable _handles;
        private readonly RilsEventTypeSchema _schema;
        private readonly RilsEventTypeSchema.StructDef? _structDef;
        private readonly RilsEventTypeSchema.EnumDef? _enumDef;
        private readonly RilsPathSegment[] _prefix;

        internal RilsEventView(
            RilsInstance instance,
            ulong payloadHandle,
            UnityObjectHandleTable handles,
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.StructDef? structDef,
            RilsEventTypeSchema.EnumDef? enumDef,
            RilsPathSegment[] prefix)
        {
            _instance = instance;
            _payloadHandle = payloadHandle;
            _handles = handles;
            _schema = schema;
            _structDef = structDef;
            _enumDef = enumDef;
            _prefix = prefix;
        }

        public string TypeName => _structDef?.Name ?? _enumDef?.Name ?? _schema.Name;
        public bool IsEnum => _enumDef != null;

        public int EnumVariantIndex
        {
            get
            {
                if (_enumDef == null)
                    throw new InvalidOperationException($"Event type '{TypeName}' is not an enum.");
                return (int)RilsEventCodecHelpers.ReadEnumTag(_instance, _payloadHandle, _prefix);
            }
        }

        public string EnumVariantName
        {
            get
            {
                if (_enumDef == null)
                    throw new InvalidOperationException($"Event type '{TypeName}' is not an enum.");
                int idx = EnumVariantIndex;
                return (uint)idx < (uint)_enumDef.Variants.Length
                    ? _enumDef.Variants[idx].Name
                    : idx.ToString();
            }
        }

        public int GetI32(string fieldName) => ReadField(fieldName).AsI32();
        public long GetI64(string fieldName) => ReadField(fieldName).AsI64();
        public uint GetU32(string fieldName) => ReadField(fieldName).AsU32();
        public ulong GetU64(string fieldName) => ReadField(fieldName).AsU64();
        public float GetF32(string fieldName) => ReadField(fieldName).AsF32();
        public double GetF64(string fieldName) => ReadField(fieldName).AsF64();
        public bool GetBool(string fieldName) => ReadField(fieldName).AsBool();
        public string GetString(string fieldName) => ReadField(fieldName).AsString();
        public Vector2 GetVector2(string fieldName) => RilsEventCodecHelpers.UnpackVector2(ReadField(fieldName));
        public Vector3 GetVector3(string fieldName) => RilsEventCodecHelpers.UnpackVector3(ReadField(fieldName));
        public Vector4 GetVector4(string fieldName) => RilsEventCodecHelpers.UnpackVector4(ReadField(fieldName));
        public Quaternion GetQuaternion(string fieldName) => RilsEventCodecHelpers.UnpackQuaternion(ReadField(fieldName));
        public Color GetColor(string fieldName) => RilsEventCodecHelpers.UnpackColor(ReadField(fieldName));

        public T? GetObject<T>(string fieldName) where T : UnityEngine.Object =>
            RilsEventCodecHelpers.UnpackObject<T>(ReadField(fieldName), _handles);

        public GameObject? GetGameObject(string fieldName) => GetObject<GameObject>(fieldName);

        public T? GetOptionObject<T>(string fieldName) where T : UnityEngine.Object
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.TryReadOptionLeaf(_instance, _payloadHandle, path, out RilsValue val)
                ? RilsEventCodecHelpers.UnpackObject<T>(val, _handles)
                : null;
        }

        public int? GetOptionI32(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.TryReadOptionLeaf(_instance, _payloadHandle, path, out RilsValue val)
                ? val.AsI32()
                : (int?)null;
        }

        public float? GetOptionF32(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.TryReadOptionLeaf(_instance, _payloadHandle, path, out RilsValue val)
                ? val.AsF32()
                : (float?)null;
        }

        public string? GetOptionString(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.TryReadOptionLeaf(_instance, _payloadHandle, path, out RilsValue val)
                ? val.AsString()
                : null;
        }

        public int GetEnumVariantIndex(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return (int)RilsEventCodecHelpers.ReadEnumTag(_instance, _payloadHandle, path);
        }

        public string GetEnumVariantName(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            int idx = GetEnumVariantIndex(fieldName);
            if (_schema.Enums.TryGetValue(field.InnerType, out RilsEventTypeSchema.EnumDef? ed)
                && (uint)idx < (uint)ed.Variants.Length)
            {
                return ed.Variants[idx].Name;
            }
            return idx.ToString();
        }

        public int GetListCount(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.ReadCollectionLength(_instance, _payloadHandle, path);
        }

        public RilsEventView GetStruct(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            if (!_schema.Structs.TryGetValue(field.InnerType, out RilsEventTypeSchema.StructDef? nested))
            {
                throw new InvalidOperationException($"Field '{fieldName}' of type '{field.RilsType}' is not a Rils struct.");
            }
            return new RilsEventView(
                _instance,
                _payloadHandle,
                _handles,
                _schema,
                nested,
                null,
                RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index)));
        }

        public RilsEventView GetEnum(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            if (!_schema.Enums.TryGetValue(field.InnerType, out RilsEventTypeSchema.EnumDef? nested))
            {
                throw new InvalidOperationException($"Field '{fieldName}' of type '{field.RilsType}' is not a Rils enum.");
            }
            return new RilsEventView(
                _instance,
                _payloadHandle,
                _handles,
                _schema,
                null,
                nested,
                RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index)));
        }

        private RilsValue ReadField(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            Span<RilsPathSegment> path = BuildPath(field.Index);
            return RilsEventCodecHelpers.ReadLeaf(_instance, _payloadHandle, path);
        }

        private RilsPathSegment[] BuildPath(int fieldIndex) =>
            RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)fieldIndex));

        private RilsEventTypeSchema.FieldInfo ResolveField(string fieldName)
        {
            if (_structDef != null)
            {
                if (_structDef.TryGetField(fieldName, out RilsEventTypeSchema.FieldInfo? f) && f != null)
                    return f;
                throw new KeyNotFoundException($"Field '{fieldName}' not found on Rils struct '{_structDef.Name}'.");
            }
            if (_enumDef != null)
            {
                int variantIdx = EnumVariantIndex;
                if ((uint)variantIdx < (uint)_enumDef.Variants.Length)
                {
                    RilsEventTypeSchema.VariantInfo variant = _enumDef.Variants[variantIdx];
                    if (variant.TryGetField(fieldName, out RilsEventTypeSchema.FieldInfo? f) && f != null)
                        return f;
                    throw new KeyNotFoundException(
                        $"Field '{fieldName}' not found on active variant '{_enumDef.Name}::{variant.Name}'.");
                }
            }
            throw new InvalidOperationException($"Cannot resolve field '{fieldName}' on '{TypeName}'.");
        }
    }

    /// Tier 1 zero-recompile dynamic builder for constructing Rils struct or enum events from C#
    /// (`RilsEventBus.BroadcastRaw("crate::DamageEvent", b => b.Set("amount", 10).Set("label", "crit"))`).
    public sealed class RilsEventBuilder
    {
        private readonly RilsEventTypeSchema _schema;
        private readonly RilsEventTypeSchema.StructDef? _structDef;
        private readonly RilsEventTypeSchema.EnumDef? _enumDef;
        private readonly UnityObjectHandleTable _handles;
        private readonly RilsPathSegment[] _prefix;
        private readonly List<RilsFieldPathOverride> _overrides;
        private RilsEventTypeSchema.VariantInfo? _selectedVariant;

        internal RilsEventBuilder(
            RilsEventTypeSchema schema,
            RilsEventTypeSchema.StructDef? structDef,
            RilsEventTypeSchema.EnumDef? enumDef,
            UnityObjectHandleTable handles,
            RilsPathSegment[] prefix,
            List<RilsFieldPathOverride> overrides)
        {
            _schema = schema;
            _structDef = structDef;
            _enumDef = enumDef;
            _handles = handles;
            _prefix = prefix;
            _overrides = overrides;
        }

        internal List<RilsFieldPathOverride> Overrides => _overrides;

        /// Selects the active variant on a root or nested enum builder.
        public RilsEventBuilder SetVariant(string variantName)
        {
            if (_enumDef == null)
                throw new InvalidOperationException($"Cannot select enum variant '{variantName}' on struct '{_structDef?.Name}'.");
            if (!_enumDef.TryGetVariant(variantName, out RilsEventTypeSchema.VariantInfo? variant) || variant == null)
                throw new KeyNotFoundException($"Enum variant '{variantName}' not found on '{_enumDef.Name}'.");
            _selectedVariant = variant;
            _overrides.Add(RilsFieldPathOverride.Enum(_prefix, (uint)variant.Index));
            return this;
        }

        public RilsEventBuilder Set(string fieldName, bool value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, int value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, long value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, uint value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, ulong value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, float value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, double value) => SetLeaf(fieldName, RilsValue.From(value));
        public RilsEventBuilder Set(string fieldName, string value) => SetLeaf(fieldName, RilsValue.From(value ?? string.Empty));
        public RilsEventBuilder Set(string fieldName, Vector2 value) => SetLeaf(fieldName, RilsEventCodecHelpers.PackVector2(value));
        public RilsEventBuilder Set(string fieldName, Vector3 value) => SetLeaf(fieldName, RilsEventCodecHelpers.PackVector3(value));
        public RilsEventBuilder Set(string fieldName, Vector4 value) => SetLeaf(fieldName, RilsEventCodecHelpers.PackVector4(value));
        public RilsEventBuilder Set(string fieldName, Quaternion value) => SetLeaf(fieldName, RilsEventCodecHelpers.PackQuaternion(value));
        public RilsEventBuilder Set(string fieldName, Color value) => SetLeaf(fieldName, RilsEventCodecHelpers.PackColor(value));

        public RilsEventBuilder Set(string fieldName, UnityEngine.Object? value)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            RilsPathSegment[] path = RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index));
            if (value == null)
            {
                if (!field.IsOption)
                    throw new ArgumentNullException(nameof(value), $"Field '{fieldName}' is not Option<T> and cannot be null.");
                _overrides.Add(RilsFieldPathOverride.OptionNone(path));
            }
            else
            {
                RilsValue rv = RilsEventCodecHelpers.PackObject(value, _handles);
                _overrides.Add(field.IsOption
                    ? RilsFieldPathOverride.OptionSome(path, rv)
                    : RilsFieldPathOverride.Leaf(path, rv));
            }
            return this;
        }

        public RilsEventBuilder SetNone(string fieldName)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            RilsPathSegment[] path = RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index));
            _overrides.Add(RilsFieldPathOverride.OptionNone(path));
            return this;
        }

        public RilsEventBuilder SetStruct(string fieldName, Action<RilsEventBuilder> configure)
        {
            if (configure == null) throw new ArgumentNullException(nameof(configure));
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            if (!_schema.Structs.TryGetValue(field.InnerType, out RilsEventTypeSchema.StructDef? nested))
                throw new InvalidOperationException($"Field '{fieldName}' of type '{field.RilsType}' is not a Rils struct.");
            RilsPathSegment[] path = RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index));
            configure(new RilsEventBuilder(_schema, nested, null, _handles, path, _overrides));
            return this;
        }

        public RilsEventBuilder SetEnum(string fieldName, string variantName, Action<RilsEventBuilder>? configure = null)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            if (!_schema.Enums.TryGetValue(field.InnerType, out RilsEventTypeSchema.EnumDef? nested))
                throw new InvalidOperationException($"Field '{fieldName}' of type '{field.RilsType}' is not a Rils enum.");
            if (!nested.TryGetVariant(variantName, out RilsEventTypeSchema.VariantInfo? variant) || variant == null)
                throw new KeyNotFoundException($"Enum variant '{variantName}' not found on '{nested.Name}'.");
            RilsPathSegment[] path = RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index));
            _overrides.Add(field.IsOption
                ? RilsFieldPathOverride.OptionSomeEnum(path, (uint)variant.Index)
                : RilsFieldPathOverride.Enum(path, (uint)variant.Index));
            if (configure != null)
            {
                var nestedBuilder = new RilsEventBuilder(_schema, null, nested, _handles, path, _overrides)
                {
                    _selectedVariant = variant,
                };
                configure(nestedBuilder);
            }
            return this;
        }

        private RilsEventBuilder SetLeaf(string fieldName, RilsValue value)
        {
            RilsEventTypeSchema.FieldInfo field = ResolveField(fieldName);
            RilsPathSegment[] path = RilsEventCodecHelpers.CombinePath(_prefix, RilsPathSegment.Field((uint)field.Index));
            _overrides.Add(field.IsOption
                ? RilsFieldPathOverride.OptionSome(path, value)
                : RilsFieldPathOverride.Leaf(path, value));
            return this;
        }

        private RilsEventTypeSchema.FieldInfo ResolveField(string fieldName)
        {
            if (_structDef != null)
            {
                if (_structDef.TryGetField(fieldName, out RilsEventTypeSchema.FieldInfo? f) && f != null)
                    return f;
                throw new KeyNotFoundException($"Field '{fieldName}' not found on Rils struct '{_structDef.Name}'.");
            }
            if (_enumDef != null)
            {
                RilsEventTypeSchema.VariantInfo variant = _selectedVariant
                    ?? (_enumDef.Variants.Length > 0 ? _enumDef.Variants[0] : throw new InvalidOperationException($"Enum '{_enumDef.Name}' has no variants."));
                if (variant.TryGetField(fieldName, out RilsEventTypeSchema.FieldInfo? f) && f != null)
                    return f;
                throw new KeyNotFoundException($"Field '{fieldName}' not found on variant '{_enumDef.Name}::{variant.Name}'.");
            }
            throw new InvalidOperationException($"Cannot set field '{fieldName}' on '{_schema.Name}'.");
        }
    }
}
