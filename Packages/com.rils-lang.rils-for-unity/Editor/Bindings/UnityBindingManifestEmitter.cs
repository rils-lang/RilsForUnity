#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Rils.CSharp;

namespace Rils.Unity.Editor
{
    internal static class UnityBindingManifestEmitter
    {
        internal static IReadOnlyDictionary<string, byte[]> Emit(UnityBindingScan scan)
        {
            var output = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            RilsHostTypeDescriptor[] types = scan.Types
                .Where(pair => pair.Value.transport != "StaticModule")
                .OrderBy(pair => InheritanceDepth(pair.Key))
                .ThenBy(pair => pair.Value.rilsType, StringComparer.Ordinal)
                .Select(pair => TypeDescriptor(pair.Value))
                .ToArray();

            foreach (IGrouping<string, UnityBindingMember> assembly in scan.Members
                         .GroupBy(member => member.Report.assembly, StringComparer.Ordinal)
                         .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                List<UnityBindingMember> assemblyMembers = assembly.ToList();
                RilsHostFunctionDescriptor[] functions = assemblyMembers
                    .Select(member => FunctionDescriptor(member, scan.Types))
                    .ToArray();
                RilsHostConstArgRewrite[] rewrites = DiscoverConstArgRewrites(assemblyMembers);
                RilsHostCallFusionRule[] fusions = DiscoverCallFusions(assemblyMembers);
                output[SafeFileName(assembly.Key) + ".rilshm"] =
                    RilsHostManifestBuilder.Build(types, functions, rewrites, fusions);
            }
            return output;
        }

        private static readonly HashSet<string> s_shaderPropertyOwnerTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "UnityEngine.Material",
            "UnityEngine.MaterialPropertyBlock",
            "UnityEngine.Shader",
            "UnityEngine.ComputeShader",
        };

        /// Automatically discovers `(string/&str -> i32)` overload pairs on Unity Shader/Material/Animator
        /// types and pairs them with `Shader.PropertyToID` or `Animator.StringToHash` for zero-GC
        /// compile-time constant-argument pre-hashing (`HostConstArgPass`).
        internal static RilsHostConstArgRewrite[] DiscoverConstArgRewrites(
            IReadOnlyList<UnityBindingMember> members)
        {
            var memberIdByKey = new Dictionary<string, ulong>(StringComparer.Ordinal);
            ulong shaderPropertyToId = 0;
            ulong animatorStringToHash = 0;

            for (int i = 0; i < members.Count; i++)
            {
                UnityBindingMember m = members[i];
                if (m.IsGeneric) continue;
                ulong id = RilsHostStableId.FromCanonicalName(m.Report.assembly + ":" + m.Report.managedMember);
                string sigKey = m.Report.rilsMember + "\0" + m.Report.mappedParameters + "\0" + m.Report.mappedReturn;
                if (!memberIdByKey.ContainsKey(sigKey))
                {
                    memberIdByKey[sigKey] = id;
                }

                if (string.Equals(m.Owner.managedType, "UnityEngine.Shader", StringComparison.Ordinal) &&
                    string.Equals(m.Member.Name, "PropertyToID", StringComparison.Ordinal) &&
                    string.Equals(m.Report.mappedReturn, "i32", StringComparison.Ordinal) &&
                    (string.Equals(m.Report.mappedParameters, "&str", StringComparison.Ordinal) ||
                     string.Equals(m.Report.mappedParameters, "string", StringComparison.Ordinal)))
                {
                    shaderPropertyToId = id;
                }
                else if (string.Equals(m.Owner.managedType, "UnityEngine.Animator", StringComparison.Ordinal) &&
                    string.Equals(m.Member.Name, "StringToHash", StringComparison.Ordinal) &&
                    string.Equals(m.Report.mappedReturn, "i32", StringComparison.Ordinal) &&
                    (string.Equals(m.Report.mappedParameters, "&str", StringComparison.Ordinal) ||
                     string.Equals(m.Report.mappedParameters, "string", StringComparison.Ordinal)))
                {
                    animatorStringToHash = id;
                }
            }

            var rewrites = new List<RilsHostConstArgRewrite>();
            var seenKeys = new HashSet<(ulong, byte)>();

            if (shaderPropertyToId != 0 && seenKeys.Add((shaderPropertyToId, 0)))
            {
                rewrites.Add(new RilsHostConstArgRewrite(shaderPropertyToId, shaderPropertyToId, shaderPropertyToId, 0));
            }
            if (animatorStringToHash != 0 && seenKeys.Add((animatorStringToHash, 0)))
            {
                rewrites.Add(new RilsHostConstArgRewrite(animatorStringToHash, animatorStringToHash, animatorStringToHash, 0));
            }

            for (int i = 0; i < members.Count; i++)
            {
                UnityBindingMember m = members[i];
                if (m.IsGeneric || m.Accessor != UnityBindingAccessor.Method) continue;

                ulong resolverId = 0;
                if (shaderPropertyToId != 0 && s_shaderPropertyOwnerTypes.Contains(m.Owner.managedType))
                {
                    resolverId = shaderPropertyToId;
                }
                else if (animatorStringToHash != 0 &&
                         string.Equals(m.Owner.managedType, "UnityEngine.Animator", StringComparison.Ordinal))
                {
                    resolverId = animatorStringToHash;
                }
                if (resolverId == 0) continue;

                string[] paramList = SplitParameters(m.Report.mappedParameters);
                if (paramList.Length == 0) continue;

                ulong sourceId = RilsHostStableId.FromCanonicalName(m.Report.assembly + ":" + m.Report.managedMember);
                if (sourceId == resolverId) continue;

                for (int pIdx = 0; pIdx < paramList.Length && pIdx <= byte.MaxValue; pIdx++)
                {
                    if (!string.Equals(paramList[pIdx], "&str", StringComparison.Ordinal) &&
                        !string.Equals(paramList[pIdx], "string", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string[] candidateParams = (string[])paramList.Clone();
                    candidateParams[pIdx] = "i32";
                    string targetKey = m.Report.rilsMember + "\0" + string.Join(",", candidateParams) + "\0" + m.Report.mappedReturn;
                    if (memberIdByKey.TryGetValue(targetKey, out ulong targetId) && targetId != sourceId)
                    {
                        if (seenKeys.Add((sourceId, (byte)pIdx)))
                        {
                            rewrites.Add(new RilsHostConstArgRewrite(sourceId, targetId, resolverId, (byte)pIdx));
                        }
                        break;
                    }
                }
            }

            rewrites.Sort((a, b) =>
            {
                int cmp = a.SourceFunctionId.CompareTo(b.SourceFunctionId);
                return cmp != 0 ? cmp : a.ArgIndex.CompareTo(b.ArgIndex);
            });
            return rewrites.ToArray();
        }

        /// Automatically discovers declarative Unity host call fusion rules:
        /// 1. `Transform::set_position` + `set_rotation` -> `set_position_and_rotation`
        /// 2. `Transform::set_local_position` + `set_local_rotation` -> `set_local_position_and_rotation`
        /// 3. `Transform::{local_position,position,local_scale}` + `Vector3::{add,sub}` + setter
        ///    -> single-call fused `Transform::__rils_{add,sub}_*` helpers.
        internal static RilsHostCallFusionRule[] DiscoverCallFusions(
            IReadOnlyList<UnityBindingMember> members)
        {
            var idBySigKey = new Dictionary<string, ulong>(StringComparer.Ordinal);
            for (int i = 0; i < members.Count; i++)
            {
                UnityBindingMember m = members[i];
                if (m.IsGeneric) continue;
                ulong id = RilsHostStableId.FromCanonicalName(m.Report.assembly + ":" + m.Report.managedMember);
                string sigKey = m.Report.rilsMember + "\0" + m.Report.mappedParameters + "\0" + m.Report.mappedReturn;
                if (!idBySigKey.ContainsKey(sigKey))
                {
                    idBySigKey[sigKey] = id;
                }
            }

            var rules = new List<RilsHostCallFusionRule>();
            const string tr = "unity_engine::Transform";
            const string v3 = "unity_engine::Vector3";
            const string quat = "unity_engine::Quaternion";

            void TryAddPair(string firstName, string secondName, string targetName)
            {
                string kFirst = tr + "::" + firstName + "\0" + tr + "," + v3 + "\0()";
                string kSecond = tr + "::" + secondName + "\0" + tr + "," + quat + "\0()";
                string kTarget = tr + "::" + targetName + "\0" + tr + "," + v3 + "," + quat + "\0()";
                if (idBySigKey.TryGetValue(kFirst, out ulong firstId) &&
                    idBySigKey.TryGetValue(kSecond, out ulong secondId) &&
                    idBySigKey.TryGetValue(kTarget, out ulong targetId))
                {
                    rules.Add(RilsHostCallFusionRule.Pair(firstId, secondId, targetId, orderInsensitive: true));
                }
            }

            TryAddPair("set_position", "set_rotation", "set_position_and_rotation");
            TryAddPair("set_local_position", "set_local_rotation", "set_local_position_and_rotation");

            string kVec3Add = v3 + "::add\0" + v3 + "," + v3 + "\0" + v3;
            string kVec3Sub = v3 + "::sub\0" + v3 + "," + v3 + "\0" + v3;
            idBySigKey.TryGetValue(kVec3Add, out ulong vec3AddId);
            idBySigKey.TryGetValue(kVec3Sub, out ulong vec3SubId);

            if (vec3AddId != 0 || vec3SubId != 0)
            {
                string[] rmwProps = { "local_position", "position", "local_scale" };
                for (int i = 0; i < rmwProps.Length; i++)
                {
                    string prop = rmwProps[i];
                    string kGet = tr + "::" + prop + "\0" + tr + "\0" + v3;
                    string kSet = tr + "::set_" + prop + "\0" + tr + "," + v3 + "\0()";
                    if (!idBySigKey.TryGetValue(kGet, out ulong getId) ||
                        !idBySigKey.TryGetValue(kSet, out ulong setId))
                    {
                        continue;
                    }
                    if (vec3AddId != 0 &&
                        idBySigKey.TryGetValue(tr + "::__rils_add_" + prop + "\0" + tr + "," + v3 + "\0()", out ulong addTargetId))
                    {
                        rules.Add(RilsHostCallFusionRule.ReadModifyWrite(
                            getId, setId, vec3AddId, addTargetId, orderInsensitive: true));
                    }
                    if (vec3SubId != 0 &&
                        idBySigKey.TryGetValue(tr + "::__rils_sub_" + prop + "\0" + tr + "," + v3 + "\0()", out ulong subTargetId))
                    {
                        rules.Add(RilsHostCallFusionRule.ReadModifyWrite(
                            getId, setId, vec3SubId, subTargetId, orderInsensitive: false));
                    }
                }
            }

            rules.Sort((a, b) =>
            {
                int cmp = ((byte)a.Kind).CompareTo((byte)b.Kind);
                if (cmp != 0) return cmp;
                cmp = a.FirstFunctionId.CompareTo(b.FirstFunctionId);
                if (cmp != 0) return cmp;
                cmp = a.SecondFunctionId.CompareTo(b.SecondFunctionId);
                return cmp != 0 ? cmp : a.CombineFunctionId.CompareTo(b.CombineFunctionId);
            });
            return rules.ToArray();
        }

        internal static RilsHostTypeDescriptor TypeDescriptor(UnityBindingTypeReport type)
        {
            if (type.transport == "HostHandle")
            {
                return new RilsHostTypeDescriptor(
                    type.rilsType,
                    string.IsNullOrEmpty(type.baseRilsType) ? null : type.baseRilsType);
            }
            if (type.transport == "Enum")
            {
                return RilsHostTypeDescriptor.Enum(
                    type.rilsType,
                    ValueTag(type.enumUnderlying),
                    type.enumFlags,
                    type.enumVariants.Select(variant => new RilsHostEnumVariantDescriptor(
                        variant.rilsName,
                        variant.rawLow,
                        variant.rawHigh)).ToArray());
            }
            if (type.transport != "InlineValue")
                throw new InvalidOperationException($"'{type.managedType}' is not a manifest value type.");
            return RilsHostTypeDescriptor.InlineValue(
                type.rilsType,
                RilsHostValueLayout.FromFields(ParseLayout(type.layout)));
        }

        internal static RilsHostFunctionDescriptor FunctionDescriptor(
            UnityBindingMember member,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            string canonical = member.Report.assembly + ":" + member.Report.managedMember;
            IReadOnlyList<UnityBindingGenericParamReport> genericParams = GetGenericParams(member.Report);
            RilsHostTypeParameter[]? typeParameters = genericParams.Count == 0
                ? null
                : genericParams.Select(tp => new RilsHostTypeParameter(
                    tp.name,
                    string.IsNullOrEmpty(tp.baseType) ? null : tp.baseType,
                    ParseTypeConstraint(tp.constraint))).ToArray();
            return new RilsHostFunctionDescriptor(
                RilsHostStableId.FromCanonicalName(canonical),
                member.Report.rilsMember,
                "unity.generated." + SafeFileName(member.Report.assembly).ToLowerInvariant(),
                Parameter(member.Report.mappedReturn, types, genericParams),
                SplitParameters(member.Report.mappedParameters)
                    .Select(type => Parameter(type, types, genericParams))
                    .ToArray(),
                receiver: Receiver(member),
                managedMemberName: canonical,
                typeParameters: typeParameters,
                dispatchMode: member.GenericDispatchMode,
                purity: ClassifyPurity(member));
        }

        private static readonly HashSet<string> s_pureMathTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "UnityEngine.Mathf",
            "UnityEngine.Vector2",
            "UnityEngine.Vector3",
            "UnityEngine.Vector4",
            "UnityEngine.Vector2Int",
            "UnityEngine.Vector3Int",
            "UnityEngine.Quaternion",
            "UnityEngine.Color",
            "UnityEngine.Color32",
            "UnityEngine.Rect",
            "UnityEngine.RectInt",
            "UnityEngine.Bounds",
            "UnityEngine.BoundsInt",
            "UnityEngine.Ray",
            "UnityEngine.Ray2D",
            "UnityEngine.Plane",
            "UnityEngine.RangeInt",
            "UnityEngine.Matrix4x4",
        };

        private static readonly HashSet<string> s_frameInvariantTimeProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "deltaTime",
            "fixedDeltaTime",
            "unscaledDeltaTime",
            "fixedUnscaledDeltaTime",
            "smoothDeltaTime",
            "time",
            "timeAsDouble",
            "unscaledTime",
            "unscaledTimeAsDouble",
            "fixedTime",
            "fixedTimeAsDouble",
            "fixedUnscaledTime",
            "fixedUnscaledTimeAsDouble",
            "timeSinceLevelLoad",
            "timeSinceLevelLoadAsDouble",
            "realtimeSinceStartup",
            "realtimeSinceStartupAsDouble",
            "frameCount",
            "renderedFrameCount",
            "inFixedTimeStep",
            "captureFramerate",
            "captureDeltaTime",
            "maximumDeltaTime",
            "maximumParticleDeltaTime",
        };

        private static readonly HashSet<string> s_frameInvariantAppProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "isPlaying",
            "isEditor",
            "platform",
            "version",
            "unityVersion",
            "productName",
            "companyName",
            "identifier",
            "isMobilePlatform",
            "isConsolePlatform",
            "isBatchMode",
            "systemLanguage",
        };

        private static readonly HashSet<string> s_frameInvariantInputMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "GetKey",
            "GetKeyDown",
            "GetKeyUp",
            "GetButton",
            "GetButtonDown",
            "GetButtonUp",
            "GetAxis",
            "GetAxisRaw",
            "GetMouseButton",
            "GetMouseButtonDown",
            "GetMouseButtonUp",
            "mousePosition",
            "mouseScrollDelta",
            "anyKey",
            "anyKeyDown",
            "touchCount",
            "mousePresent",
            "touchSupported",
        };

        private static readonly HashSet<string> s_readOnlyTransformMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "position",
            "localPosition",
            "rotation",
            "localRotation",
            "eulerAngles",
            "localEulerAngles",
            "localScale",
            "lossyScale",
            "forward",
            "right",
            "up",
            "parent",
            "root",
            "childCount",
            "hierarchyCapacity",
            "hierarchyCount",
            "hasChanged",
            "worldToLocalMatrix",
            "localToWorldMatrix",
            "TransformPoint",
            "InverseTransformPoint",
            "TransformDirection",
            "InverseTransformDirection",
            "TransformVector",
            "InverseTransformVector",
            "IsChildOf",
            "GetChild",
            "GetSiblingIndex",
            "Find",
        };

        private static readonly HashSet<string> s_readOnlyGameObjectMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "activeSelf",
            "activeInHierarchy",
            "isStatic",
            "layer",
            "tag",
            "name",
            "scene",
            "GetComponent",
            "GetComponentInChildren",
            "GetComponentInParent",
            "TryGetComponent",
            "CompareTag",
        };

        private static readonly HashSet<string> s_readOnlyComponentMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "tag",
            "name",
            "GetComponent",
            "GetComponentInChildren",
            "GetComponentInParent",
            "TryGetComponent",
            "CompareTag",
        };

        private static readonly HashSet<string> s_readOnlyCameraMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "main",
            "current",
            "depth",
            "fieldOfView",
            "nearClipPlane",
            "farClipPlane",
            "aspect",
            "orthographic",
            "orthographicSize",
            "pixelWidth",
            "pixelHeight",
            "cullingMask",
            "clearFlags",
            "backgroundColor",
            "WorldToScreenPoint",
            "ScreenToWorldPoint",
            "WorldToViewportPoint",
            "ViewportToWorldPoint",
        };

        private static readonly HashSet<string> s_readOnlyRigidbodyMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "position",
            "rotation",
            "velocity",
            "angularVelocity",
            "mass",
            "drag",
            "angularDrag",
            "useGravity",
            "isKinematic",
            "inertiaTensor",
            "centerOfMass",
            "worldCenterOfMass",
            "IsSleeping",
        };

        private static readonly HashSet<string> s_readOnlyScreenProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "width",
            "height",
            "dpi",
            "currentResolution",
            "safeArea",
            "orientation",
            "fullScreen",
        };

        /// Conservatively classifies the host purity of a scanned Unity API member.
        /// Defaults to `Impure` for any unrecognized or mutating API.
        internal static RilsHostFunctionPurity ClassifyPurity(UnityBindingMember member)
        {
            // Mutators (property/field setters, void-returning methods) are always Impure.
            if (member.Accessor == UnityBindingAccessor.FieldSet ||
                member.Accessor == UnityBindingAccessor.PropertySet ||
                string.Equals(member.Report.mappedReturn, "()", StringComparison.Ordinal))
            {
                return RilsHostFunctionPurity.Impure;
            }

            // Synthetic runtime type checks on an opaque Unity object never change for a living handle.
            if (member.Accessor == UnityBindingAccessor.ObjectTryCast ||
                member.Accessor == UnityBindingAccessor.ObjectIsType)
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            // Liveness checks can transition from true to false within a frame (e.g. DestroyImmediate),
            // so they are ReadOnly (invalidated across impure calls), not FrameInvariant.
            if (member.Accessor == UnityBindingAccessor.ObjectIsValid)
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            string ownerType = member.Owner.managedType;
            string memberName = member.Member.Name;

            // 1. Pure value-type / math operations (no world state reads, deterministic on arguments).
            if (member.Owner.transport == "InlineValue")
            {
                if (member.Accessor == UnityBindingAccessor.Constructor ||
                    member.Accessor == UnityBindingAccessor.Operator ||
                    member.Accessor == UnityBindingAccessor.FieldGet ||
                    member.Accessor == UnityBindingAccessor.PropertyGet)
                {
                    return RilsHostFunctionPurity.Pure;
                }
                if (member.Accessor == UnityBindingAccessor.Method &&
                    member.Member is System.Reflection.MethodBase method &&
                    method.IsStatic &&
                    s_pureMathTypes.Contains(ownerType))
                {
                    return RilsHostFunctionPurity.Pure;
                }
            }

            if (string.Equals(ownerType, "UnityEngine.Mathf", StringComparison.Ordinal) ||
                string.Equals(ownerType, "Unity.Mathematics.math", StringComparison.Ordinal))
            {
                return RilsHostFunctionPurity.Pure;
            }

            if ((string.Equals(ownerType, "UnityEngine.Shader", StringComparison.Ordinal) &&
                 string.Equals(memberName, "PropertyToID", StringComparison.Ordinal)) ||
                (string.Equals(ownerType, "UnityEngine.Animator", StringComparison.Ordinal) &&
                 string.Equals(memberName, "StringToHash", StringComparison.Ordinal)))
            {
                return RilsHostFunctionPurity.Pure;
            }

            // 2. Frame-invariant Unity getters (immutable across a frame / object lifetime).
            if (string.Equals(ownerType, "UnityEngine.Time", StringComparison.Ordinal))
            {
                if (member.Accessor == UnityBindingAccessor.PropertyGet &&
                    s_frameInvariantTimeProps.Contains(memberName))
                {
                    return RilsHostFunctionPurity.FrameInvariant;
                }
                if (member.Accessor == UnityBindingAccessor.PropertyGet &&
                    string.Equals(memberName, "timeScale", StringComparison.Ordinal))
                {
                    return RilsHostFunctionPurity.ReadOnly;
                }
                return RilsHostFunctionPurity.Impure;
            }

            if (string.Equals(ownerType, "UnityEngine.GameObject", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                string.Equals(memberName, "transform", StringComparison.Ordinal))
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            if (string.Equals(ownerType, "UnityEngine.Component", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                (string.Equals(memberName, "transform", StringComparison.Ordinal) ||
                 string.Equals(memberName, "gameObject", StringComparison.Ordinal)))
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            if (string.Equals(ownerType, "UnityEngine.Object", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.Method &&
                string.Equals(memberName, "GetInstanceID", StringComparison.Ordinal))
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            if (string.Equals(ownerType, "UnityEngine.Application", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                s_frameInvariantAppProps.Contains(memberName))
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            if (string.Equals(ownerType, "UnityEngine.Input", StringComparison.Ordinal) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_frameInvariantInputMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.FrameInvariant;
            }

            // 3. ReadOnly Unity state getters (safe to CSE / LICM across non-mutating code;
            //    automatically invalidated by any Impure host call).
            if (string.Equals(ownerType, "UnityEngine.Transform", StringComparison.Ordinal) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_readOnlyTransformMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.GameObject", StringComparison.Ordinal) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_readOnlyGameObjectMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.Component", StringComparison.Ordinal) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_readOnlyComponentMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.Object", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                (string.Equals(memberName, "name", StringComparison.Ordinal) ||
                 string.Equals(memberName, "hideFlags", StringComparison.Ordinal)))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if ((string.Equals(ownerType, "UnityEngine.Behaviour", StringComparison.Ordinal) ||
                 string.Equals(ownerType, "UnityEngine.MonoBehaviour", StringComparison.Ordinal)) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                (string.Equals(memberName, "enabled", StringComparison.Ordinal) ||
                 string.Equals(memberName, "isActiveAndEnabled", StringComparison.Ordinal)))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.Camera", StringComparison.Ordinal) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_readOnlyCameraMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if ((string.Equals(ownerType, "UnityEngine.Rigidbody", StringComparison.Ordinal) ||
                 string.Equals(ownerType, "UnityEngine.Rigidbody2D", StringComparison.Ordinal)) &&
                (member.Accessor == UnityBindingAccessor.PropertyGet ||
                 member.Accessor == UnityBindingAccessor.Method) &&
                s_readOnlyRigidbodyMembers.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.Screen", StringComparison.Ordinal) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                s_readOnlyScreenProps.Contains(memberName))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if ((string.Equals(ownerType, "UnityEngine.Collider", StringComparison.Ordinal) ||
                 string.Equals(ownerType, "UnityEngine.Collider2D", StringComparison.Ordinal) ||
                 string.Equals(ownerType, "UnityEngine.Renderer", StringComparison.Ordinal)) &&
                member.Accessor == UnityBindingAccessor.PropertyGet &&
                (string.Equals(memberName, "enabled", StringComparison.Ordinal) ||
                 string.Equals(memberName, "isTrigger", StringComparison.Ordinal) ||
                 string.Equals(memberName, "bounds", StringComparison.Ordinal) ||
                 string.Equals(memberName, "isVisible", StringComparison.Ordinal) ||
                 string.Equals(memberName, "sortingOrder", StringComparison.Ordinal) ||
                 string.Equals(memberName, "sortingLayerID", StringComparison.Ordinal) ||
                 string.Equals(memberName, "sharedMaterial", StringComparison.Ordinal)))
            {
                return RilsHostFunctionPurity.ReadOnly;
            }

            if (string.Equals(ownerType, "UnityEngine.Material", StringComparison.Ordinal) ||
                string.Equals(ownerType, "UnityEngine.MaterialPropertyBlock", StringComparison.Ordinal) ||
                string.Equals(ownerType, "UnityEngine.Shader", StringComparison.Ordinal))
            {
                if (member.Accessor == UnityBindingAccessor.Method &&
                    (memberName.StartsWith("Get", StringComparison.Ordinal) ||
                     memberName.StartsWith("Has", StringComparison.Ordinal)))
                {
                    return RilsHostFunctionPurity.ReadOnly;
                }
            }

            if (string.Equals(ownerType, "UnityEngine.Animator", StringComparison.Ordinal))
            {
                if (member.Accessor == UnityBindingAccessor.Method &&
                    (string.Equals(memberName, "GetFloat", StringComparison.Ordinal) ||
                     string.Equals(memberName, "GetBool", StringComparison.Ordinal) ||
                     string.Equals(memberName, "GetInteger", StringComparison.Ordinal)))
                {
                    return RilsHostFunctionPurity.ReadOnly;
                }
            }

            return RilsHostFunctionPurity.Impure;
        }

        internal static IReadOnlyList<UnityBindingGenericParamReport> GetGenericParams(
            UnityBindingMemberReport report)
        {
            if (report.genericTypeParams != null && report.genericTypeParams.Count > 0)
            {
                return report.genericTypeParams;
            }
            if (!string.IsNullOrEmpty(report.genericTypeParamName))
            {
                return new[]
                {
                    new UnityBindingGenericParamReport
                    {
                        name = report.genericTypeParamName,
                        baseType = report.genericTypeParamBase,
                        constraint = "HostHandle",
                    }
                };
            }
            return Array.Empty<UnityBindingGenericParamReport>();
        }

        internal static RilsHostTypeConstraint ParseTypeConstraint(string constraint) => constraint switch
        {
            "InlineValue" => RilsHostTypeConstraint.InlineValue,
            "Portable" => RilsHostTypeConstraint.Portable,
            _ => RilsHostTypeConstraint.HostHandle,
        };

        internal static RilsHostParameter Parameter(
            string name,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<UnityBindingGenericParamReport>? typeParams = null)
        {
            if (name.StartsWith("Option<", StringComparison.Ordinal) && name.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = name.Substring("Option<".Length, name.Length - "Option<".Length - 1).Trim();
                if (typeParams != null)
                {
                    for (int i = 0; i < typeParams.Count; i++)
                    {
                        if (string.Equals(typeParams[i].name, inner, StringComparison.Ordinal))
                        {
                            RilsHostTypeConstraint constraint = ParseTypeConstraint(typeParams[i].constraint);
                            return constraint == RilsHostTypeConstraint.InlineValue
                                ? new RilsHostParameter(RilsValueTag.InlineValue, RilsHostTransferMode.Copy, $"Option<{inner}>")
                                : RilsHostParameter.OptionalTypeParameter(inner);
                        }
                    }
                }
                if (TryPrimitiveTag(inner, out RilsValueTag primTag))
                    return RilsHostParameter.Optional(primTag);
                UnityBindingTypeReport? innerType = types.Values.FirstOrDefault(candidate =>
                    string.Equals(candidate.rilsType, inner, StringComparison.Ordinal));
                if (innerType != null)
                {
                    if (innerType.transport == "InlineValue")
                        return RilsHostParameter.OptionalNamedValue(inner);
                    if (innerType.transport == "Enum")
                        return RilsHostParameter.OptionalNamedEnum(inner, ValueTag(innerType.enumUnderlying));
                }
                return RilsHostParameter.OptionalNamedHandle(inner);
            }
            if (typeParams != null)
            {
                for (int i = 0; i < typeParams.Count; i++)
                {
                    if (string.Equals(name, typeParams[i].name, StringComparison.Ordinal))
                    {
                        return RilsHostParameter.TypeParameter(
                            typeParams[i].name,
                            ParseTypeConstraint(typeParams[i].constraint));
                    }
                }
            }
            switch (name)
            {
                case "()": return new RilsHostParameter(RilsValueTag.Unit);
                case "bool": return new RilsHostParameter(RilsValueTag.Bool);
                case "i8": return new RilsHostParameter(RilsValueTag.I8);
                case "i16": return new RilsHostParameter(RilsValueTag.I16);
                case "i32": return new RilsHostParameter(RilsValueTag.I32);
                case "i64": return new RilsHostParameter(RilsValueTag.I64);
                case "u8": return new RilsHostParameter(RilsValueTag.U8);
                case "u16": return new RilsHostParameter(RilsValueTag.U16);
                case "u32": return new RilsHostParameter(RilsValueTag.U32);
                case "u64": return new RilsHostParameter(RilsValueTag.U64);
                case "f32": return new RilsHostParameter(RilsValueTag.F32);
                case "f64": return new RilsHostParameter(RilsValueTag.F64);
                case "char": return new RilsHostParameter(RilsValueTag.Char);
                case "string": return new RilsHostParameter(RilsValueTag.String);
                case "&str": return new RilsHostParameter(RilsValueTag.StrRef);
            }
            UnityBindingTypeReport? type = types.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.rilsType, name, StringComparison.Ordinal));
            if (type == null)
                throw new InvalidOperationException($"Mapped type '{name}' has no generated declaration.");
            if (type.transport == "InlineValue") return RilsHostParameter.NamedValue(name);
            if (type.transport == "Enum")
                return RilsHostParameter.NamedEnum(name, ValueTag(type.enumUnderlying));
            return RilsHostParameter.NamedHandle(name);
        }

        internal static RilsValueTag ValueTag(string name) => name switch
        {
            "i8" => RilsValueTag.I8,
            "i16" => RilsValueTag.I16,
            "i32" => RilsValueTag.I32,
            "i64" => RilsValueTag.I64,
            "u8" => RilsValueTag.U8,
            "u16" => RilsValueTag.U16,
            "u32" => RilsValueTag.U32,
            "u64" => RilsValueTag.U64,
            _ => throw new InvalidOperationException($"Unsupported integer transport '{name}'."),
        };

        private static bool TryPrimitiveTag(string name, out RilsValueTag tag)
        {
            switch (name)
            {
                case "bool": tag = RilsValueTag.Bool; return true;
                case "i8": tag = RilsValueTag.I8; return true;
                case "i16": tag = RilsValueTag.I16; return true;
                case "i32": tag = RilsValueTag.I32; return true;
                case "i64": tag = RilsValueTag.I64; return true;
                case "u8": tag = RilsValueTag.U8; return true;
                case "u16": tag = RilsValueTag.U16; return true;
                case "u32": tag = RilsValueTag.U32; return true;
                case "u64": tag = RilsValueTag.U64; return true;
                case "f32": tag = RilsValueTag.F32; return true;
                case "f64": tag = RilsValueTag.F64; return true;
                case "char": tag = RilsValueTag.Char; return true;
                case "string": tag = RilsValueTag.String; return true;
                default: tag = default; return false;
            }
        }

        internal static string[] SplitParameters(string parameters) =>
            string.IsNullOrEmpty(parameters)
                ? Array.Empty<string>()
                : parameters.Split(',');

        internal static RilsHostReceiver Receiver(UnityBindingMember member)
        {
            if (member.Accessor == UnityBindingAccessor.ObjectTryCast ||
                member.Accessor == UnityBindingAccessor.ObjectIsType ||
                member.Accessor == UnityBindingAccessor.ObjectIsValid)
            {
                return RilsHostReceiver.RefSelf;
            }
            bool isStatic;
            switch (member.Member)
            {
                case System.Reflection.MethodBase method: isStatic = method.IsStatic; break;
                case System.Reflection.FieldInfo field: isStatic = field.IsStatic; break;
                case System.Reflection.PropertyInfo property:
                    isStatic = (property.GetMethod ?? property.SetMethod)!.IsStatic;
                    break;
                default: throw new InvalidOperationException("Unsupported generated member kind.");
            }
            if (isStatic || member.Accessor == UnityBindingAccessor.Constructor)
                return RilsHostReceiver.None;
            return member.Accessor == UnityBindingAccessor.FieldSet ||
                   member.Accessor == UnityBindingAccessor.PropertySet ||
                   member.Accessor == UnityBindingAccessor.PropertyRmwAdd ||
                   member.Accessor == UnityBindingAccessor.PropertyRmwSub
                ? RilsHostReceiver.RefMutSelf
                : RilsHostReceiver.RefSelf;
        }

        internal static string SafeFileName(string value)
        {
            var result = new System.Text.StringBuilder(value.Length);
            foreach (char character in value)
                result.Append(char.IsLetterOrDigit(character) || character == '_' || character == '-'
                    ? character
                    : '_');
            return result.ToString();
        }

        internal static int InheritanceDepth(Type type)
        {
            int depth = 0;
            for (Type? current = type.BaseType; current != null; current = current.BaseType)
                depth++;
            return depth;
        }

        private static RilsHostValueFieldType[] ParseLayout(string layout)
        {
            const string prefix = "fields(";
            if (!layout.StartsWith(prefix, StringComparison.Ordinal) ||
                !layout.EndsWith(")", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unsupported inline layout '{layout}'.");
            string body = layout.Substring(prefix.Length, layout.Length - prefix.Length - 1);
            return body.Split(',').Select(field =>
            {
                if (!Enum.TryParse(field, ignoreCase: true, out RilsHostValueFieldType parsed))
                    throw new InvalidOperationException($"Unsupported inline field '{field}'.");
                return parsed;
            }).ToArray();
        }
    }
}
