#nullable enable
using System;

namespace Rils.CSharp
{
    /// Describes how a host boundary value crosses between Rils and C#.
    public enum RilsHostTransferMode
    {
        /// The value is copied without invoking a user-defined clone operation.
        Copy = 0,
        /// The value is copied through its explicit Clone contract.
        Clone = 1,
        /// The value is an opaque host handle and never owns the host object.
        Handle = 2,
    }

    /// Declares where a host function may execute.
    public enum RilsHostThreadPolicy
    {
        MainThreadOnly = 0,
        AnyThread = 1,
        ScheduleToMainThread = 2,
    }

    public enum RilsHostReceiver
    {
        None = 0,
        Self = 1,
        RefSelf = 2,
        RefMutSelf = 3,
    }

    /// Stable categories for errors produced by a host function.
    public enum RilsHostErrorCode
    {
        InvalidArgument = 1,
        InvalidHandle = 2,
        ObjectDestroyed = 3,
        WrongThread = 4,
        MissingCapability = 5,
        Unsupported = 6,
        UnityException = 7,
        Execution = 8,
    }

    /// Structured managed-side host error. The native ABI currently maps this to
    /// ExecutionError; the model is kept stable for the future error-buffer ABI.
    public sealed class RilsHostError
    {
        public RilsHostError(RilsHostErrorCode code, string message)
        {
            Code = code;
            Message = message ?? throw new ArgumentNullException(nameof(message));
        }

        public RilsHostErrorCode Code { get; }
        public string Message { get; }
        public string? FunctionName { get; internal set; }
    }

    /// Exception that a host handler can throw to preserve a structured error.
    public sealed class RilsHostException : Exception
    {
        public RilsHostException(RilsHostError error)
            : base(error?.Message ?? throw new ArgumentNullException(nameof(error)))
        {
            Error = error;
        }

        public RilsHostError Error { get; }
    }

    /// Opaque Unity object identity. It is session-bound and never a native pointer.
    public readonly struct RilsObjectHandle : IEquatable<RilsObjectHandle>
    {
        public RilsObjectHandle(ulong sessionId, long objectId, uint generation, uint typeId)
        {
            if (sessionId == 0) throw new ArgumentOutOfRangeException(nameof(sessionId));
            if (objectId == 0) throw new ArgumentOutOfRangeException(nameof(objectId));
            if (generation == 0) throw new ArgumentOutOfRangeException(nameof(generation));
            if (typeId == 0) throw new ArgumentOutOfRangeException(nameof(typeId));
            SessionId = sessionId;
            ObjectId = objectId;
            Generation = generation;
            TypeId = typeId;
        }

        public ulong SessionId { get; }
        public long ObjectId { get; }
        public uint Generation { get; }
        public uint TypeId { get; }

        public bool Equals(RilsObjectHandle other) =>
            SessionId == other.SessionId && ObjectId == other.ObjectId &&
            Generation == other.Generation && TypeId == other.TypeId;

        public override bool Equals(object? obj) => obj is RilsObjectHandle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(SessionId, ObjectId, Generation, TypeId);
        public static bool operator ==(RilsObjectHandle left, RilsObjectHandle right) => left.Equals(right);
        public static bool operator !=(RilsObjectHandle left, RilsObjectHandle right) => !left.Equals(right);
    }

    /// Constraint category for a generic host type parameter in manifest v7+.
    public enum RilsHostTypeConstraint : uint
    {
        HostHandle = 0,
        InlineValue = 1,
        Portable = 2,
    }

    /// Dispatch mode for a generic host function declaration in manifest v7+.
    public enum RilsHostGenericDispatchMode : uint
    {
        TypeErased = 0,
        Monomorphized = 1,
    }

    /// Semantic purity/effect classification for a host function declaration in manifest v7+.
    /// Used by the Rils MIR `HostReadOptPass` to safely deduplicate (CSE) and loop-hoist (LICM) host reads.
    public enum RilsHostFunctionPurity : uint
    {
        Impure = 0,
        ReadOnly = 1,
        FrameInvariant = 2,
        Pure = 3,
    }

    /// Compilation pass policy for generic host calls.
    public enum RilsGenericPolicy : byte
    {
        PreferTypeErased = 0,
        ForceMonomorphized = 1,
    }

    /// Configuration for the Rils MIR compilation pass pipeline.
    public readonly struct RilsPassOptions
    {
        public RilsPassOptions(
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
            bool enableInline = true,
            bool deferHostLinkValidation = false,
            bool enableHostReadOpt = true,
            bool enableHostConstArgOpt = true,
            bool enableHostCallFusion = true)
        {
            GenericPolicy = genericPolicy;
            EnableInline = enableInline;
            DeferHostLinkValidation = deferHostLinkValidation;
            EnableHostReadOpt = enableHostReadOpt;
            EnableHostConstArgOpt = enableHostConstArgOpt;
            EnableHostCallFusion = enableHostCallFusion;
        }

        public RilsGenericPolicy GenericPolicy { get; }
        public bool EnableInline { get; }
        public bool DeferHostLinkValidation { get; }
        public bool EnableHostReadOpt { get; }
        public bool EnableHostConstArgOpt { get; }
        public bool EnableHostCallFusion { get; }
    }

    /// Declarative constant-string argument rewrite rule for `HostConstArgPass`.
    /// When `SourceFunctionId` is called with a compile-time constant string at `ArgIndex`,
    /// `ResolverFunctionId` converts it to an `i32` ID once per VM session and routes the call
    /// to `TargetFunctionId`.
    public readonly struct RilsHostConstArgRewrite : IEquatable<RilsHostConstArgRewrite>
    {
        public RilsHostConstArgRewrite(
            ulong sourceFunctionId,
            ulong targetFunctionId,
            ulong resolverFunctionId,
            byte argIndex)
        {
            if (sourceFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(sourceFunctionId));
            if (targetFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(targetFunctionId));
            if (resolverFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(resolverFunctionId));
            SourceFunctionId = sourceFunctionId;
            TargetFunctionId = targetFunctionId;
            ResolverFunctionId = resolverFunctionId;
            ArgIndex = argIndex;
        }

        public ulong SourceFunctionId { get; }
        public ulong TargetFunctionId { get; }
        public ulong ResolverFunctionId { get; }
        public byte ArgIndex { get; }

        public bool Equals(RilsHostConstArgRewrite other) =>
            SourceFunctionId == other.SourceFunctionId &&
            TargetFunctionId == other.TargetFunctionId &&
            ResolverFunctionId == other.ResolverFunctionId &&
            ArgIndex == other.ArgIndex;

        public override bool Equals(object? obj) => obj is RilsHostConstArgRewrite other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(SourceFunctionId, TargetFunctionId, ResolverFunctionId, ArgIndex);
    }

    /// Pattern kind for a declarative host call fusion rule in manifest v9+.
    public enum RilsHostCallFusionKind : byte
    {
        PairSameReceiver = 0,
        ReadModifyWrite = 1,
    }

    /// Declarative host call fusion rule for `HostCallFusionPass`.
    public readonly struct RilsHostCallFusionRule : IEquatable<RilsHostCallFusionRule>
    {
        public const byte FlagOrderInsensitive = 0x01;

        public RilsHostCallFusionRule(
            RilsHostCallFusionKind kind,
            ulong firstFunctionId,
            ulong secondFunctionId,
            ulong combineFunctionId,
            ulong targetFunctionId,
            bool orderInsensitive = false)
        {
            if (firstFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(firstFunctionId));
            if (secondFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(secondFunctionId));
            if (targetFunctionId == 0) throw new ArgumentOutOfRangeException(nameof(targetFunctionId));
            if (kind == RilsHostCallFusionKind.PairSameReceiver && combineFunctionId != 0)
                throw new ArgumentOutOfRangeException(nameof(combineFunctionId), "PairSameReceiver fusion must pass combineFunctionId = 0.");
            if (kind == RilsHostCallFusionKind.ReadModifyWrite && combineFunctionId == 0)
                throw new ArgumentOutOfRangeException(nameof(combineFunctionId), "ReadModifyWrite fusion requires a non-zero combineFunctionId.");
            Kind = kind;
            Flags = orderInsensitive ? FlagOrderInsensitive : (byte)0;
            FirstFunctionId = firstFunctionId;
            SecondFunctionId = secondFunctionId;
            CombineFunctionId = combineFunctionId;
            TargetFunctionId = targetFunctionId;
        }

        public static RilsHostCallFusionRule Pair(
            ulong firstFunctionId,
            ulong secondFunctionId,
            ulong targetFunctionId,
            bool orderInsensitive = true) =>
            new RilsHostCallFusionRule(
                RilsHostCallFusionKind.PairSameReceiver,
                firstFunctionId,
                secondFunctionId,
                0UL,
                targetFunctionId,
                orderInsensitive);

        public static RilsHostCallFusionRule ReadModifyWrite(
            ulong getterFunctionId,
            ulong setterFunctionId,
            ulong combineFunctionId,
            ulong targetFunctionId,
            bool orderInsensitive = false) =>
            new RilsHostCallFusionRule(
                RilsHostCallFusionKind.ReadModifyWrite,
                getterFunctionId,
                setterFunctionId,
                combineFunctionId,
                targetFunctionId,
                orderInsensitive);

        public RilsHostCallFusionKind Kind { get; }
        public byte Flags { get; }
        public bool OrderInsensitive => (Flags & FlagOrderInsensitive) != 0;
        public ulong FirstFunctionId { get; }
        public ulong SecondFunctionId { get; }
        public ulong CombineFunctionId { get; }
        public ulong TargetFunctionId { get; }

        public bool Equals(RilsHostCallFusionRule other) =>
            Kind == other.Kind &&
            Flags == other.Flags &&
            FirstFunctionId == other.FirstFunctionId &&
            SecondFunctionId == other.SecondFunctionId &&
            CombineFunctionId == other.CombineFunctionId &&
            TargetFunctionId == other.TargetFunctionId;

        public override bool Equals(object? obj) => obj is RilsHostCallFusionRule other && Equals(other);
        public override int GetHashCode() =>
            HashCode.Combine(Kind, Flags, FirstFunctionId, SecondFunctionId, CombineFunctionId, TargetFunctionId);
    }

    /// One bounded generic type parameter on a host function declaration (e.g. `T: unity_engine::Component`).
    public readonly struct RilsHostTypeParameter : IEquatable<RilsHostTypeParameter>
    {
        public RilsHostTypeParameter(
            string name,
            string? baseTypeName = null,
            RilsHostTypeConstraint constraint = RilsHostTypeConstraint.HostHandle)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Host type parameter name cannot be empty.", nameof(name));
            if (baseTypeName != null && string.IsNullOrWhiteSpace(baseTypeName))
                throw new ArgumentException("Host type parameter base type cannot be empty.", nameof(baseTypeName));
            if (baseTypeName != null && constraint != RilsHostTypeConstraint.HostHandle)
                throw new ArgumentException("Base type constraint requires HostHandle constraint kind.", nameof(constraint));
            Name = name;
            BaseTypeName = baseTypeName;
            Constraint = constraint;
        }

        public string Name { get; }
        public string? BaseTypeName { get; }
        public RilsHostTypeConstraint Constraint { get; }

        public bool Equals(RilsHostTypeParameter other) =>
            string.Equals(Name, other.Name, StringComparison.Ordinal) &&
            string.Equals(BaseTypeName, other.BaseTypeName, StringComparison.Ordinal) &&
            Constraint == other.Constraint;

        public override bool Equals(object? obj) => obj is RilsHostTypeParameter other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Name, BaseTypeName);
    }

    /// One parameter in a host function signature.
    public readonly struct RilsHostParameter
    {
        public RilsHostParameter(
            RilsValueTag tag,
            RilsHostTransferMode transferMode = RilsHostTransferMode.Copy,
            string? logicalTypeName = null)
        {
            if (logicalTypeName != null)
            {
                bool isOption = logicalTypeName.StartsWith("Option<", StringComparison.Ordinal) &&
                    logicalTypeName.EndsWith(">", StringComparison.Ordinal);
                bool valid =
                    tag == RilsValueTag.HostHandle && transferMode == RilsHostTransferMode.Handle ||
                    tag == RilsValueTag.InlineValue && transferMode == RilsHostTransferMode.Copy ||
                    tag == RilsValueTag.Unit && transferMode == RilsHostTransferMode.Copy ||
                    IsIntegerTag(tag) && transferMode == RilsHostTransferMode.Copy ||
                    isOption && IsPortableOptionalTag(tag) && transferMode == RilsHostTransferMode.Copy;
                if (!valid)
                {
                    throw new ArgumentException(
                        "Named host types must use handle, inline-value, enum, or portable Option transport.",
                        nameof(logicalTypeName));
                }
            }
            Tag = tag;
            TransferMode = transferMode;
            LogicalTypeName = logicalTypeName;
        }

        public RilsValueTag Tag { get; }
        public RilsHostTransferMode TransferMode { get; }
        /// The Manifest v5 logical type name. Named types use HostHandle,
        /// InlineValue, or a declared enum integer transport.
        public string? LogicalTypeName { get; }

        public static RilsHostParameter NamedHandle(string logicalTypeName)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host type name cannot be empty.", nameof(logicalTypeName));
            }
            return new RilsHostParameter(
                RilsValueTag.HostHandle,
                RilsHostTransferMode.Handle,
                logicalTypeName);
        }

        public static RilsHostParameter OptionalNamedHandle(string logicalTypeName)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host type name cannot be empty.", nameof(logicalTypeName));
            }
            return new RilsHostParameter(
                RilsValueTag.HostHandle,
                RilsHostTransferMode.Handle,
                $"Option<{logicalTypeName}>");
        }

        public static RilsHostParameter Optional(RilsValueTag innerTag)
        {
            string rilsTypeName = innerTag switch
            {
                RilsValueTag.Bool => "bool",
                RilsValueTag.I8 => "i8",
                RilsValueTag.I16 => "i16",
                RilsValueTag.I32 => "i32",
                RilsValueTag.I64 => "i64",
                RilsValueTag.I128 => "i128",
                RilsValueTag.Isize => "isize",
                RilsValueTag.U8 => "u8",
                RilsValueTag.U16 => "u16",
                RilsValueTag.U32 => "u32",
                RilsValueTag.U64 => "u64",
                RilsValueTag.U128 => "u128",
                RilsValueTag.Usize => "usize",
                RilsValueTag.F32 => "f32",
                RilsValueTag.F64 => "f64",
                RilsValueTag.Char => "char",
                RilsValueTag.String => "string",
                _ => throw new ArgumentException(
                    $"Tag {innerTag} is not a supported primitive Option payload.",
                    nameof(innerTag)),
            };
            return new RilsHostParameter(
                innerTag,
                RilsHostTransferMode.Copy,
                $"Option<{rilsTypeName}>");
        }

        public static RilsHostParameter OptionalNamedValue(string logicalTypeName)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host type name cannot be empty.", nameof(logicalTypeName));
            }
            return new RilsHostParameter(
                RilsValueTag.InlineValue,
                RilsHostTransferMode.Copy,
                $"Option<{logicalTypeName}>");
        }

        public static RilsHostParameter OptionalNamedEnum(
            string logicalTypeName,
            RilsValueTag underlyingTag)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host enum type name cannot be empty.", nameof(logicalTypeName));
            }
            if (!IsIntegerTag(underlyingTag))
            {
                throw new ArgumentException("Host enum transport must use an integer tag.", nameof(underlyingTag));
            }
            return new RilsHostParameter(
                underlyingTag,
                RilsHostTransferMode.Copy,
                $"Option<{logicalTypeName}>");
        }

        public static RilsHostParameter TypeParameter(
            string typeParameterName,
            RilsHostTypeConstraint constraint = RilsHostTypeConstraint.HostHandle)
        {
            if (string.IsNullOrWhiteSpace(typeParameterName))
            {
                throw new ArgumentException("Host type parameter name cannot be empty.", nameof(typeParameterName));
            }
            return constraint switch
            {
                RilsHostTypeConstraint.HostHandle => new RilsHostParameter(
                    RilsValueTag.HostHandle,
                    RilsHostTransferMode.Handle,
                    typeParameterName),
                RilsHostTypeConstraint.InlineValue => new RilsHostParameter(
                    RilsValueTag.InlineValue,
                    RilsHostTransferMode.Copy,
                    typeParameterName),
                RilsHostTypeConstraint.Portable => new RilsHostParameter(
                    RilsValueTag.Unit,
                    RilsHostTransferMode.Copy,
                    typeParameterName),
                _ => throw new ArgumentOutOfRangeException(nameof(constraint)),
            };
        }

        public static RilsHostParameter OptionalTypeParameter(string typeParameterName)
        {
            if (string.IsNullOrWhiteSpace(typeParameterName))
            {
                throw new ArgumentException("Host type parameter name cannot be empty.", nameof(typeParameterName));
            }
            return new RilsHostParameter(
                RilsValueTag.HostHandle,
                RilsHostTransferMode.Handle,
                $"Option<{typeParameterName}>");
        }

        public static RilsHostParameter NamedValue(string logicalTypeName)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host type name cannot be empty.", nameof(logicalTypeName));
            }
            return new RilsHostParameter(
                RilsValueTag.InlineValue,
                RilsHostTransferMode.Copy,
                logicalTypeName);
        }

        public static RilsHostParameter NamedEnum(
            string logicalTypeName,
            RilsValueTag underlyingTag)
        {
            if (string.IsNullOrWhiteSpace(logicalTypeName))
            {
                throw new ArgumentException("Logical host enum type name cannot be empty.", nameof(logicalTypeName));
            }
            if (!IsIntegerTag(underlyingTag))
            {
                throw new ArgumentException("Host enum transport must use an integer tag.", nameof(underlyingTag));
            }
            return new RilsHostParameter(
                underlyingTag,
                RilsHostTransferMode.Copy,
                logicalTypeName);
        }

        private static bool IsPortableOptionalTag(RilsValueTag tag) =>
            IsIntegerTag(tag) || tag is
                RilsValueTag.Bool or
                RilsValueTag.F32 or
                RilsValueTag.F64 or
                RilsValueTag.Char or
                RilsValueTag.String or
                RilsValueTag.InlineValue;

        private static bool IsIntegerTag(RilsValueTag tag) => tag switch
        {
            RilsValueTag.I8 or RilsValueTag.I16 or RilsValueTag.I32 or RilsValueTag.I64 or
            RilsValueTag.I128 or RilsValueTag.Isize or RilsValueTag.U8 or RilsValueTag.U16 or
            RilsValueTag.U32 or RilsValueTag.U64 or RilsValueTag.U128 or RilsValueTag.Usize => true,
            _ => false,
        };
    }

    /// A value crossing from managed code into a Rils call together with its
    /// logical host type. Primitive arguments can use From; named objects use
    /// NamedHandle so the runtime can restore their nominal type and lineage.
    public readonly struct RilsHostArgument
    {
        public RilsHostArgument(RilsValue value, RilsHostParameter parameter)
        {
            if (value.Tag != parameter.Tag)
            {
                throw new ArgumentException(
                    "The host argument value and transport metadata must use the same tag.",
                    nameof(parameter));
            }
            Value = value;
            Parameter = parameter;
        }

        public RilsValue Value { get; }
        public RilsHostParameter Parameter { get; }

        public static RilsHostArgument From(RilsValue value)
        {
            RilsHostTransferMode transfer = value.Tag == RilsValueTag.HostHandle
                ? RilsHostTransferMode.Handle
                : RilsHostTransferMode.Copy;
            return new RilsHostArgument(value, new RilsHostParameter(value.Tag, transfer));
        }

        public static RilsHostArgument NamedHandle(RilsObjectHandle value, string logicalTypeName) =>
            new RilsHostArgument(
                RilsValue.From(value),
                RilsHostParameter.NamedHandle(logicalTypeName));

        public static RilsHostArgument NamedValue(RilsInlineValue value, string logicalTypeName) =>
            new RilsHostArgument(
                RilsValue.From(value),
                RilsHostParameter.NamedValue(logicalTypeName));
    }
}
