using System;
using System.Collections.Generic;
using System.Reflection;
using Rils.CSharp;

namespace Rils.Unity.Editor
{
    [Serializable]
    internal sealed class UnityBindingReport
    {
        public string unityVersion = string.Empty;
        public List<string> assemblies = new List<string>();
        public List<UnityBindingTypeReport> generatedTypes = new List<UnityBindingTypeReport>();
        public List<UnityBindingSkipReport> skippedTypes = new List<UnityBindingSkipReport>();
        public List<UnityBindingMemberReport> generatedMembers = new List<UnityBindingMemberReport>();
        public List<UnityBindingSkipReport> skippedMembers = new List<UnityBindingSkipReport>();
        public List<UnityBindingConflictReport> conflicts = new List<UnityBindingConflictReport>();
    }

    [Serializable]
    internal sealed class UnityBindingTypeReport
    {
        public string assembly = string.Empty;
        public string managedType = string.Empty;
        public string rilsType = string.Empty;
        public string baseRilsType = string.Empty;
        public string transport = string.Empty;
        public string layout = string.Empty;
        public int byteLength;
        public string enumUnderlying = string.Empty;
        public bool enumFlags;
        public List<UnityBindingEnumVariantReport> enumVariants = new List<UnityBindingEnumVariantReport>();
    }

    [Serializable]
    internal sealed class UnityBindingEnumVariantReport
    {
        public string managedName = string.Empty;
        public string rilsName = string.Empty;
        public ulong rawLow;
        public ulong rawHigh;
    }

    internal enum UnityBindingAccessor
    {
        Constructor,
        Method,
        Operator,
        FieldGet,
        FieldSet,
        PropertyGet,
        PropertySet,
        PropertyRmwAdd,
        PropertyRmwSub,
        ObjectTryCast,
        ObjectIsType,
        ObjectIsValid,
    }

    internal sealed class UnityBindingMember
    {
        internal UnityBindingMember(
            UnityBindingMemberReport report,
            MemberInfo member,
            UnityBindingAccessor accessor,
            UnityBindingTypeReport owner,
            MethodInfo? companionTypeMethod = null,
            int companionTypeArgIndex = -1,
            bool returnOptional = false,
            RilsHostGenericDispatchMode genericDispatchMode = RilsHostGenericDispatchMode.TypeErased,
            int outParamIndex = -1)
        {
            Report = report;
            Member = member;
            Accessor = accessor;
            Owner = owner;
            CompanionTypeMethod = companionTypeMethod;
            CompanionTypeArgIndex = companionTypeArgIndex;
            ReturnOptional = returnOptional;
            GenericDispatchMode = genericDispatchMode;
            OutParamIndex = outParamIndex;
        }

        internal UnityBindingMemberReport Report { get; }
        internal MemberInfo Member { get; }
        internal Type DeclaringType => Member is Type type ? type : Member.DeclaringType!;
        internal UnityBindingAccessor Accessor { get; }
        internal UnityBindingTypeReport Owner { get; }
        /// For type-erased generic Unity methods (e.g. `GetComponent<T>()`), the non-generic `System.Type`
        /// companion overload invoked at runtime (e.g. `GetComponent(Type)`).
        internal MethodInfo? CompanionTypeMethod { get; }
        /// Parameter index of `System.Type` in `CompanionTypeMethod`.
        internal int CompanionTypeArgIndex { get; }
        /// True when the Rils return type is `Option<T>`.
        internal bool ReturnOptional { get; }
        /// Dispatch strategy for generic host methods (`TypeErased` or `Monomorphized`).
        internal RilsHostGenericDispatchMode GenericDispatchMode { get; }
        /// When >= 0, this `bool`-returning method has a single `out` parameter at this CLR parameter
        /// index that is mapped to an `Option<OutType>` return in Rils.
        internal int OutParamIndex { get; }
        internal bool IsGeneric => Report.genericTypeParams.Count > 0 || !string.IsNullOrEmpty(Report.genericTypeParamName);
    }

    internal sealed class UnityBindingScan
    {
        internal UnityBindingScan(
            UnityBindingReport report,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<UnityBindingMember> members)
        {
            Report = report;
            Types = types;
            Members = members;
        }

        internal UnityBindingReport Report { get; }
        internal IReadOnlyDictionary<Type, UnityBindingTypeReport> Types { get; }
        internal IReadOnlyList<UnityBindingMember> Members { get; }
    }

    [Serializable]
    internal sealed class UnityBindingGenericParamReport
    {
        public string name = string.Empty;
        public string baseType = string.Empty;
        public string constraint = "HostHandle";
    }

    [Serializable]
    internal sealed class UnityBindingMemberReport
    {
        public string assembly = string.Empty;
        public string managedMember = string.Empty;
        public string rilsMember = string.Empty;
        public string genericTypeParamName = string.Empty;
        public string genericTypeParamBase = string.Empty;
        public List<UnityBindingGenericParamReport> genericTypeParams = new List<UnityBindingGenericParamReport>();
        public string genericDispatchMode = string.Empty;
        public string mappedParameters = string.Empty;
        public string mappedReturn = string.Empty;
    }

    [Serializable]
    internal sealed class UnityBindingSkipReport
    {
        public string assembly = string.Empty;
        public string managedName = string.Empty;
        public string reason = string.Empty;
    }

    [Serializable]
    internal sealed class UnityBindingConflictReport
    {
        public string rilsMember = string.Empty;
        public string mappedParameters = string.Empty;
        public List<string> managedMembers = new List<string>();
    }
}
