#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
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
    }

    /// Editor and runtime schema for one inspector-exposed field of a `RilsBehaviour` struct.
    [Serializable]
    public sealed class RilsSerializedFieldSchema
    {
        public int FieldIndex;
        public string Name = string.Empty;
        public string RilsType = string.Empty;
        public string InnerTypeName = string.Empty;
        public RilsSerializedFieldKind Kind = RilsSerializedFieldKind.Unsupported;
        public bool IsOption;
        public bool IsPublic;
        public bool HasRange;
        public float RangeMin;
        public float RangeMax;
        public string Header = string.Empty;
        public string Tooltip = string.Empty;

        /// Non-`Option` `UnityEngine.Object` references cannot be left empty in the Inspector.
        public bool IsRequiredReference =>
            Kind == RilsSerializedFieldKind.UnityObject && !IsOption;

        public static void ClassifyType(
            string rilsType,
            out bool isOption,
            out string innerTypeName,
            out RilsSerializedFieldKind kind)
        {
            string trimmed = (rilsType ?? string.Empty).Trim();
            isOption = false;
            innerTypeName = trimmed;

            if (trimmed.StartsWith("Option<", StringComparison.Ordinal) && trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                isOption = true;
                innerTypeName = trimmed.Substring(7, trimmed.Length - 8).Trim();
            }
            else if (trimmed.StartsWith("core::option::Option<", StringComparison.Ordinal) &&
                     trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                isOption = true;
                innerTypeName = trimmed.Substring(21, trimmed.Length - 22).Trim();
            }

            kind = ClassifyInnerType(innerTypeName);
        }

        public static RilsSerializedFieldKind ClassifyInnerType(string innerType)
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
                    return RilsSerializedFieldKind.Unsupported;
            }
        }
    }

    /// Serialized field override stored on a `RilsBehaviour` component (Scene/Prefab safe).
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

        public RilsValue ToRilsValue(
            RilsSerializedFieldSchema schema,
            RilsUnityRuntime runtime,
            out bool isOptionNone)
        {
            if (schema.IsOption)
            {
                if (schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    if (ObjectValue == null)
                    {
                        isOptionNone = true;
                        return RilsValue.Unit;
                    }
                    isOptionNone = false;
                    return RilsValue.From(runtime.AcquireObjectHandle(ObjectValue));
                }

                if (IsOptionNone)
                {
                    isOptionNone = true;
                    return RilsValue.Unit;
                }
            }

            isOptionNone = false;
            return ConvertNonNullValue(schema, runtime);
        }

        private RilsValue ConvertNonNullValue(RilsSerializedFieldSchema schema, RilsUnityRuntime runtime)
        {
            switch (schema.Kind)
            {
                case RilsSerializedFieldKind.Bool:
                    return RilsValue.From(BoolValue);
                case RilsSerializedFieldKind.Int:
                    return ConvertInteger(schema.InnerTypeName, LongValue);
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

        public static bool TryPopulateFromRilsValue(
            RilsSerializedFieldSchema schema,
            RilsValue value,
            bool isOptionNone,
            UnityObjectHandleTable handles,
            RilsSerializedFieldValue target)
        {
            target.IsOptionNone = isOptionNone;
            if (isOptionNone)
            {
                if (schema.Kind == RilsSerializedFieldKind.UnityObject)
                {
                    target.ObjectValue = null;
                }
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
            // Fast path for the most common Unity object types.
            switch (rilsTypeName)
            {
                case "GameObject":
                case "unity_engine::GameObject":
                    return typeof(GameObject);
                case "Transform":
                case "unity_engine::Transform":
                    return typeof(Transform);
                case "RectTransform":
                case "unity_engine::RectTransform":
                    return typeof(RectTransform);
                case "Component":
                case "unity_engine::Component":
                    return typeof(Component);
                case "Material":
                case "unity_engine::Material":
                    return typeof(Material);
                case "Mesh":
                case "unity_engine::Mesh":
                    return typeof(Mesh);
                case "Texture":
                case "unity_engine::Texture":
                    return typeof(Texture);
                case "Texture2D":
                case "unity_engine::Texture2D":
                    return typeof(Texture2D);
                case "Sprite":
                case "unity_engine::Sprite":
                    return typeof(Sprite);
                case "Shader":
                case "unity_engine::Shader":
                    return typeof(Shader);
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
                case "ScriptableObject":
                case "unity_engine::ScriptableObject":
                    return typeof(ScriptableObject);
                case "Object":
                case "unity_engine::Object":
                    return typeof(UnityEngine.Object);
            }

            // General fallback for any `unity_engine::...::TypeName` (e.g. Rigidbody, Collider, AudioClip, etc.).
            if (rilsTypeName.StartsWith("unity_engine::", StringComparison.Ordinal))
            {
                string[] parts = rilsTypeName.Split(new[] { "::" }, StringSplitOptions.None);
                string typeName = parts[parts.Length - 1];
                var ns = new StringBuilder("UnityEngine");
                for (int i = 1; i < parts.Length - 1; i++)
                {
                    ns.Append('.');
                    ns.Append(SnakeToPascal(parts[i]));
                }
                string fullName = ns + "." + typeName;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type? t = asm.GetType(fullName, throwOnError: false);
                    if (t != null && typeof(UnityEngine.Object).IsAssignableFrom(t))
                    {
                        return t;
                    }
                }
            }

            return null;
        }

        private static string SnakeToPascal(string value)
        {
            var sb = new StringBuilder(value.Length);
            bool upperNext = true;
            foreach (char ch in value)
            {
                if (ch == '_')
                {
                    upperNext = true;
                    continue;
                }
                sb.Append(upperNext ? char.ToUpperInvariant(ch) : ch);
                upperNext = false;
            }
            return sb.ToString();
        }
    }
}
