#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    public enum RilsSerializedFieldKind
    {
        Unsupported = 0,
        Bool = 1,
        Int = 2,
        Long = 3,
        Float = 4,
        Double = 5,
        String = 6,
        Vector2 = 7,
        Vector3 = 8,
        Vector4 = 9,
        Color = 10,
        Quaternion = 11,
        UnityObject = 12,
        HostEnum = 13,
        UserEnum = 14,
        UserStruct = 15,
    }

    public enum RilsCollectionKind
    {
        None = 0,
        Vec = 1,
        HashSet = 2,
        HashMap = 3,
    }

    public enum RilsEnumVariantKind
    {
        Unit = 0,
        Tuple = 1,
        Record = 2,
    }

    /// Editor and runtime schema for one serialized field on a `RilsBehaviour`,
    /// `#[unity(serializable)]` struct, or complex `enum` variant payload.
    [Serializable]
    public sealed class RilsSerializedFieldSchema
    {
        public int FieldIndex;
        public string Name = string.Empty;
        public string DisplayName = string.Empty;
        public string RilsType = string.Empty;
        public string InnerTypeName = string.Empty;
        public RilsSerializedFieldKind Kind;
        public bool IsOption;
        public bool IsVec;
        public RilsCollectionKind CollectionKind;
        public string KeyRilsType = string.Empty;
        public string KeyInnerTypeName = string.Empty;
        public RilsSerializedFieldKind KeyKind;
        public bool KeyIsOption;
        public bool IsRequiredReference;
        public bool IsHidden;
        public bool IsReadOnly;
        public string Header = string.Empty;
        public string Tooltip = string.Empty;
        public bool HasRange;
        public double RangeMin;
        public double RangeMax;
        public float Space;
        public bool Multiline;
        public bool TextArea;

        public bool IsCollection => CollectionKind != RilsCollectionKind.None || IsVec;

        public RilsCollectionKind EffectiveCollectionKind =>
            CollectionKind != RilsCollectionKind.None
                ? CollectionKind
                : (IsVec ? RilsCollectionKind.Vec : RilsCollectionKind.None);

        public bool IsUnsignedInteger =>
            InnerTypeName is "u8" or "u16" or "u32" or "u64" or "usize";

        public bool IsNumeric =>
            Kind is RilsSerializedFieldKind.Int
                or RilsSerializedFieldKind.Long
                or RilsSerializedFieldKind.Float
                or RilsSerializedFieldKind.Double;

        public Type? ResolveUnityObjectType() =>
            Kind == RilsSerializedFieldKind.UnityObject
                ? RilsUnityTypeResolver.ResolveUnityObjectType(InnerTypeName)
                : null;

        public RilsSerializedFieldSchema CreateMapKeySchema() =>
            new RilsSerializedFieldSchema
            {
                FieldIndex = 0,
                Name = "Key",
                DisplayName = "Key",
                RilsType = KeyRilsType,
                InnerTypeName = KeyInnerTypeName,
                Kind = KeyKind,
                IsOption = KeyIsOption,
                IsRequiredReference = !KeyIsOption && KeyKind == RilsSerializedFieldKind.UnityObject,
                IsReadOnly = IsReadOnly,
            };

        public RilsSerializedFieldSchema CreateMapValueSchema() =>
            new RilsSerializedFieldSchema
            {
                FieldIndex = 1,
                Name = "Value",
                DisplayName = "Value",
                RilsType = IsOption ? $"Option<{InnerTypeName}>" : InnerTypeName,
                InnerTypeName = InnerTypeName,
                Kind = Kind,
                IsOption = IsOption,
                IsRequiredReference = !IsOption && Kind == RilsSerializedFieldKind.UnityObject,
                IsReadOnly = IsReadOnly,
                HasRange = HasRange,
                RangeMin = RangeMin,
                RangeMax = RangeMax,
                Multiline = Multiline,
                TextArea = TextArea,
            };

        public static RilsSerializedFieldKind ClassifyLeafType(
            string innerType,
            Func<string, bool>? isSerializableStruct = null,
            Func<string, bool>? isSerializableEnum = null)
        {
            switch (innerType)
            {
                case "bool":
                    return RilsSerializedFieldKind.Bool;
                case "i8":
                case "i16":
                case "i32":
                case "u8":
                case "u16":
                case "u32":
                    return RilsSerializedFieldKind.Int;
                case "i64":
                case "u64":
                case "isize":
                case "usize":
                    return RilsSerializedFieldKind.Long;
                case "f32":
                    return RilsSerializedFieldKind.Float;
                case "f64":
                    return RilsSerializedFieldKind.Double;
                case "string":
                case "String":
                case "std::string::String":
                    return RilsSerializedFieldKind.String;
                case "Vector2":
                case "unity_engine::Vector2":
                    return RilsSerializedFieldKind.Vector2;
                case "Vector3":
                case "unity_engine::Vector3":
                    return RilsSerializedFieldKind.Vector3;
                case "Vector4":
                case "unity_engine::Vector4":
                    return RilsSerializedFieldKind.Vector4;
                case "Color":
                case "unity_engine::Color":
                    return RilsSerializedFieldKind.Color;
                case "Quaternion":
                case "unity_engine::Quaternion":
                    return RilsSerializedFieldKind.Quaternion;
                default:
                    if (RilsUnityTypeResolver.ResolveUnityObjectType(innerType) != null)
                    {
                        return RilsSerializedFieldKind.UnityObject;
                    }
                    if (isSerializableStruct != null && isSerializableStruct(innerType))
                    {
                        return RilsSerializedFieldKind.UserStruct;
                    }
                    if (isSerializableEnum != null && isSerializableEnum(innerType))
                    {
                        return RilsSerializedFieldKind.UserEnum;
                    }
                    return RilsSerializedFieldKind.Unsupported;
            }
        }
    }

    /// Flat serializable schema for a nested `#[unity(serializable)]` struct referenced by an entry.
    [Serializable]
    public sealed class RilsSerializedStructSchema
    {
        public string TypeName = string.Empty;
        public string ShortName = string.Empty;
        public bool HasDefault;
        public bool SkipAll;
        public RilsSerializedFieldSchema[] Fields = Array.Empty<RilsSerializedFieldSchema>();
    }

    /// Schema for one variant of a user-defined `enum` (unit, tuple, or struct/record).
    [Serializable]
    public sealed class RilsSerializedEnumVariantSchema
    {
        public string Name = string.Empty;
        public RilsEnumVariantKind Kind;
        public RilsSerializedFieldSchema[] PayloadFields = Array.Empty<RilsSerializedFieldSchema>();
    }

    /// Flat serializable schema for a user-defined `enum` (unit-only or `#[unity(serializable)]` complex enum).
    [Serializable]
    public sealed class RilsSerializedEnumSchema
    {
        public string TypeName = string.Empty;
        public string ShortName = string.Empty;
        public bool IsSerializable;
        public string[] VariantNames = Array.Empty<string>();
        public bool[] VariantIsUnit = Array.Empty<bool>();
        public RilsSerializedEnumVariantSchema[] Variants = Array.Empty<RilsSerializedEnumVariantSchema>();

        public bool IsAllUnit
        {
            get
            {
                if (VariantNames == null || VariantNames.Length == 0) return false;
                if (VariantIsUnit == null || VariantIsUnit.Length != VariantNames.Length) return true;
                for (int i = 0; i < VariantIsUnit.Length; i++)
                {
                    if (!VariantIsUnit[i]) return false;
                }
                return true;
            }
        }

        public RilsSerializedEnumVariantSchema? GetVariant(int index)
        {
            if (Variants != null && index >= 0 && index < Variants.Length)
            {
                return Variants[index];
            }
            return null;
        }
    }

    /// Serialized field override stored on a `RilsBehaviour` component (Scene/Prefab safe).
    /// `Name` stores a flat dot/bracket path such as `"speed"`, `"weapon.max_ammo"`,
    /// `"enum_value"`, `"enum_value.$v3.x"`, `"map.$len"`, `"map[0].$k"`, `"map[0].$v"`.
    [Serializable]
    public sealed class RilsSerializedFieldValue
    {
        public string Name = string.Empty;
        public bool HasOverride;
        public bool IsOptionNone = true;
        public bool BoolValue;
        public long LongValue;
        public double DoubleValue;
        public string StringValue = string.Empty;
        public Vector4 VectorValue;
        public Color ColorValue = Color.white;
        public Quaternion QuaternionValue = Quaternion.identity;
        public UnityEngine.Object? ObjectValue;
        public int EnumVariantIndex;
        public int VecLength;

        public RilsValue ToRilsLeafValue(
            RilsSerializedFieldSchema schema,
            RilsUnityRuntime runtime,
            out RilsFieldPathValueKind valueKind,
            out uint enumVariant)
        {
            enumVariant = 0;

            if (schema.IsOption)
            {
                if (schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    if (ObjectValue == null)
                    {
                        valueKind = RilsFieldPathValueKind.OptionNone;
                        return RilsValue.Unit;
                    }
                    valueKind = RilsFieldPathValueKind.OptionSome;
                    return RilsValue.From(runtime.AcquireObjectHandle(ObjectValue));
                }

                if (IsOptionNone)
                {
                    valueKind = RilsFieldPathValueKind.OptionNone;
                    return RilsValue.Unit;
                }

                if (schema.Kind == RilsSerializedFieldKind.UserEnum)
                {
                    valueKind = RilsFieldPathValueKind.OptionSomeEnum;
                    enumVariant = EnumVariantIndex < 0 ? 0U : (uint)EnumVariantIndex;
                    return RilsValue.Unit;
                }

                valueKind = RilsFieldPathValueKind.OptionSome;
                return ConvertNonOptionValue(schema, runtime);
            }

            if (schema.Kind == RilsSerializedFieldKind.UserEnum)
            {
                valueKind = RilsFieldPathValueKind.EnumVariant;
                enumVariant = EnumVariantIndex < 0 ? 0U : (uint)EnumVariantIndex;
                return RilsValue.Unit;
            }

            valueKind = RilsFieldPathValueKind.Value;
            return ConvertNonOptionValue(schema, runtime);
        }

        private RilsValue ConvertNonOptionValue(RilsSerializedFieldSchema schema, RilsUnityRuntime runtime)
        {
            switch (schema.Kind)
            {
                case RilsSerializedFieldKind.Bool:
                    return RilsValue.From(BoolValue);
                case RilsSerializedFieldKind.Int:
                case RilsSerializedFieldKind.Long:
                    return ConvertInteger(schema.InnerTypeName, LongValue);
                case RilsSerializedFieldKind.Float:
                    return RilsValue.From((float)DoubleValue);
                case RilsSerializedFieldKind.Double:
                    return RilsValue.From(DoubleValue);
                case RilsSerializedFieldKind.String:
                    return RilsValue.From(StringValue ?? string.Empty);
                case RilsSerializedFieldKind.Vector2:
                {
                    var writer = new RilsInlineValueWriter();
                    writer.WriteF32(VectorValue.x);
                    writer.WriteF32(VectorValue.y);
                    return RilsValue.From(writer.Build());
                }
                case RilsSerializedFieldKind.Vector3:
                {
                    var writer = new RilsInlineValueWriter();
                    writer.WriteF32(VectorValue.x);
                    writer.WriteF32(VectorValue.y);
                    writer.WriteF32(VectorValue.z);
                    return RilsValue.From(writer.Build());
                }
                case RilsSerializedFieldKind.Vector4:
                {
                    var writer = new RilsInlineValueWriter();
                    writer.WriteF32(VectorValue.x);
                    writer.WriteF32(VectorValue.y);
                    writer.WriteF32(VectorValue.z);
                    writer.WriteF32(VectorValue.w);
                    return RilsValue.From(writer.Build());
                }
                case RilsSerializedFieldKind.Color:
                {
                    var writer = new RilsInlineValueWriter();
                    writer.WriteF32(ColorValue.r);
                    writer.WriteF32(ColorValue.g);
                    writer.WriteF32(ColorValue.b);
                    writer.WriteF32(ColorValue.a);
                    return RilsValue.From(writer.Build());
                }
                case RilsSerializedFieldKind.Quaternion:
                {
                    var writer = new RilsInlineValueWriter();
                    writer.WriteF32(QuaternionValue.x);
                    writer.WriteF32(QuaternionValue.y);
                    writer.WriteF32(QuaternionValue.z);
                    writer.WriteF32(QuaternionValue.w);
                    return RilsValue.From(writer.Build());
                }
                case RilsSerializedFieldKind.UnityObject:
                    if (ObjectValue == null)
                    {
                        throw new InvalidOperationException(
                            $"Required Rils field '{schema.Name}' ({schema.InnerTypeName}) cannot be empty.");
                    }
                    return RilsValue.From(runtime.AcquireObjectHandle(ObjectValue));
                default:
                    throw new NotSupportedException(
                        $"Rils serialized field '{schema.Name}' has unsupported type '{schema.RilsType}'.");
            }
        }

        private static RilsValue ConvertInteger(string innerType, long value) => innerType switch
        {
            "i8" => RilsValue.From((sbyte)Math.Clamp(value, sbyte.MinValue, sbyte.MaxValue)),
            "i16" => RilsValue.From((short)Math.Clamp(value, short.MinValue, short.MaxValue)),
            "i32" => RilsValue.From((int)Math.Clamp(value, int.MinValue, int.MaxValue)),
            "i64" => RilsValue.From(value),
            "isize" => RilsValue.FromIsize((IntPtr)value),
            "u8" => RilsValue.From((byte)Math.Clamp(value, byte.MinValue, byte.MaxValue)),
            "u16" => RilsValue.From((ushort)Math.Clamp(value, ushort.MinValue, ushort.MaxValue)),
            "u32" => RilsValue.From((uint)Math.Clamp(value, 0L, uint.MaxValue)),
            "u64" => RilsValue.From(value < 0 ? 0UL : (ulong)value),
            "usize" => RilsValue.FromUsize(new UIntPtr(value < 0 ? 0UL : (ulong)value)),
            _ => RilsValue.From((int)Math.Clamp(value, int.MinValue, int.MaxValue)),
        };

        public static bool TryPopulateFromPathResult(
            RilsSerializedFieldSchema schema,
            RilsFieldPathValueKind valueKind,
            uint enumVariant,
            int vecLen,
            RilsValue value,
            UnityObjectHandleTable handles,
            RilsSerializedFieldValue target)
        {
            if (valueKind == RilsFieldPathValueKind.VecLen)
            {
                target.VecLength = vecLen;
                target.IsOptionNone = false;
                return true;
            }

            if (valueKind == RilsFieldPathValueKind.OptionNone)
            {
                target.IsOptionNone = true;
                if (schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    target.ObjectValue = null;
                }
                return true;
            }

            target.IsOptionNone = false;
            if (valueKind is RilsFieldPathValueKind.EnumVariant or RilsFieldPathValueKind.OptionSomeEnum)
            {
                target.EnumVariantIndex = unchecked((int)enumVariant);
                return true;
            }

            switch (schema.Kind)
            {
                case RilsSerializedFieldKind.Bool:
                    target.BoolValue = value.AsBool();
                    return true;
                case RilsSerializedFieldKind.Int:
                case RilsSerializedFieldKind.Long:
                    target.LongValue = ReadInteger(value);
                    return true;
                case RilsSerializedFieldKind.Float:
                    target.DoubleValue = value.AsF32();
                    return true;
                case RilsSerializedFieldKind.Double:
                    target.DoubleValue = value.AsF64();
                    return true;
                case RilsSerializedFieldKind.String:
                    target.StringValue = value.AsString();
                    return true;
                case RilsSerializedFieldKind.Vector2:
                {
                    var reader = new RilsInlineValueReader(value.AsInlineValue());
                    target.VectorValue = new Vector4(reader.ReadF32(), reader.ReadF32(), 0f, 0f);
                    return true;
                }
                case RilsSerializedFieldKind.Vector3:
                {
                    var reader = new RilsInlineValueReader(value.AsInlineValue());
                    target.VectorValue = new Vector4(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), 0f);
                    return true;
                }
                case RilsSerializedFieldKind.Vector4:
                {
                    var reader = new RilsInlineValueReader(value.AsInlineValue());
                    target.VectorValue = new Vector4(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
                    return true;
                }
                case RilsSerializedFieldKind.Color:
                {
                    var reader = new RilsInlineValueReader(value.AsInlineValue());
                    target.ColorValue = new Color(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
                    return true;
                }
                case RilsSerializedFieldKind.Quaternion:
                {
                    var reader = new RilsInlineValueReader(value.AsInlineValue());
                    target.QuaternionValue = new Quaternion(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
                    return true;
                }
                case RilsSerializedFieldKind.UnityObject:
                    if (handles.TryResolve(value.AsHostHandle(handles.SessionId), out UnityEngine.Object? obj))
                    {
                        target.ObjectValue = obj;
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        private static long ReadInteger(RilsValue value) => value.Tag switch
        {
            RilsValueTag.I8 => value.AsI8(),
            RilsValueTag.I16 => value.AsI16(),
            RilsValueTag.I32 => value.AsI32(),
            RilsValueTag.I64 => value.AsI64(),
            RilsValueTag.Isize => value.AsIsize().ToInt64(),
            RilsValueTag.U8 => value.AsU8(),
            RilsValueTag.U16 => value.AsU16(),
            RilsValueTag.U32 => value.AsU32(),
            RilsValueTag.U64 => unchecked((long)value.AsU64()),
            RilsValueTag.Usize => unchecked((long)value.AsUsize().ToUInt64()),
            _ => 0,
        };
    }

    /// Maps Rils host type names (such as `unity_engine::GameObject` or `Transform`) to managed `UnityEngine.Object` subclasses.
    public static class RilsUnityTypeResolver
    {
        private static readonly Dictionary<string, Type?> Cache =
            new Dictionary<string, Type?>(StringComparer.Ordinal);

        public static Type? ResolveUnityObjectType(string rilsTypeName)
        {
            if (string.IsNullOrWhiteSpace(rilsTypeName)) return null;
            if (Cache.TryGetValue(rilsTypeName, out Type? cached)) return cached;

            Type? resolved = ResolveUncached(rilsTypeName);
            Cache[rilsTypeName] = resolved;
            return resolved;
        }

        private static Type? ResolveUncached(string rilsTypeName)
        {
            switch (rilsTypeName)
            {
                case "GameObject":
                case "unity_engine::GameObject":
                    return typeof(GameObject);
                case "Transform":
                case "unity_engine::Transform":
                    return typeof(Transform);
                case "Component":
                case "unity_engine::Component":
                    return typeof(Component);
                case "MonoBehaviour":
                case "unity_engine::MonoBehaviour":
                    return typeof(MonoBehaviour);
                case "Behaviour":
                case "unity_engine::Behaviour":
                    return typeof(Behaviour);
                case "Object":
                case "unity_engine::Object":
                    return typeof(UnityEngine.Object);
                case "Camera":
                case "unity_engine::Camera":
                    return typeof(Camera);
                case "Light":
                case "unity_engine::Light":
                    return typeof(Light);
                case "Renderer":
                case "unity_engine::Renderer":
                    return typeof(Renderer);
                case "MeshRenderer":
                case "unity_engine::MeshRenderer":
                    return typeof(MeshRenderer);
                case "Material":
                case "unity_engine::Material":
                    return typeof(Material);
                case "Texture":
                case "unity_engine::Texture":
                    return typeof(Texture);
                case "Texture2D":
                case "unity_engine::Texture2D":
                    return typeof(Texture2D);
                case "Sprite":
                case "unity_engine::Sprite":
                    return typeof(Sprite);
                case "AudioClip":
                case "unity_engine::AudioClip":
                    return typeof(AudioClip);
                case "AudioSource":
                case "unity_engine::AudioSource":
                    return typeof(AudioSource);
                case "Shader":
                case "unity_engine::Shader":
                    return typeof(Shader);
                case "Mesh":
                case "unity_engine::Mesh":
                    return typeof(Mesh);
                case "ScriptableObject":
                case "unity_engine::ScriptableObject":
                    return typeof(ScriptableObject);
                case "TextAsset":
                case "unity_engine::TextAsset":
                    return typeof(TextAsset);
                case "Animator":
                case "unity_engine::Animator":
                    return typeof(Animator);
            }

            string shortName = rilsTypeName;
            int sep = rilsTypeName.LastIndexOf("::", StringComparison.Ordinal);
            if (sep >= 0 && sep + 2 < rilsTypeName.Length)
            {
                shortName = rilsTypeName.Substring(sep + 2);
            }

            string unityQualified = rilsTypeName.Contains("::", StringComparison.Ordinal)
                ? ToPascalNamespace(rilsTypeName)
                : "UnityEngine." + shortName;

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? exact = assembly.GetType(unityQualified, throwOnError: false);
                if (exact != null && typeof(UnityEngine.Object).IsAssignableFrom(exact))
                {
                    return exact;
                }
            }

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string asmName = assembly.GetName().Name ?? string.Empty;
                if (!asmName.StartsWith("UnityEngine", StringComparison.Ordinal))
                {
                    continue;
                }
                Type[] types;
                try
                {
                    types = assembly.GetExportedTypes();
                }
                catch
                {
                    continue;
                }
                for (int i = 0; i < types.Length; i++)
                {
                    Type candidate = types[i];
                    if (string.Equals(candidate.Name, shortName, StringComparison.Ordinal)
                        && typeof(UnityEngine.Object).IsAssignableFrom(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }

        private static string ToPascalNamespace(string rilsPath)
        {
            string[] parts = rilsPath.Split(new[] { "::" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] == "unity_engine")
                {
                    parts[i] = "UnityEngine";
                    continue;
                }
                string[] words = parts[i].Split('_');
                for (int w = 0; w < words.Length; w++)
                {
                    if (words[w].Length > 0)
                    {
                        words[w] = char.ToUpperInvariant(words[w][0]) + words[w].Substring(1);
                    }
                }
                parts[i] = string.Concat(words);
            }
            return string.Join(".", parts);
        }
    }
}
