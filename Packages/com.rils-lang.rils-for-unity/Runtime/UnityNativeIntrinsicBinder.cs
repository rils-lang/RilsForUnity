#nullable enable
using System;
using Rils.CSharp;

namespace Rils.Unity
{
    /// Binds pure Unity value-type field accessors, constructors, and vector/scalar math
    /// functions registered in `RilsHostRegistry` to zero-FFI native intrinsics inside `rils_capi`,
    /// eliminating C# P/Invoke roundtrips on hot-loop math and `InlineValue` operations.
    internal static class UnityNativeIntrinsicBinder
    {
        internal static int BindAll(RilsHostRegistry registry)
        {
            if (registry == null) return 0;
            int boundCount = 0;
            foreach (RilsHostFunction function in registry.RegisteredFunctions)
            {
                RilsHostIntrinsic intrinsic = MatchUnityIntrinsic(function);
                if (intrinsic != RilsHostIntrinsic.None &&
                    registry.TryBindIntrinsic(function.FunctionId, intrinsic))
                {
                    boundCount++;
                }
            }
            return boundCount;
        }

        private static RilsHostIntrinsic MatchUnityIntrinsic(RilsHostFunction function)
        {
            string name = function.Name;
            int arity = function.Parameters.Count;
            switch (name)
            {
                // unity_engine::Vector3 (f32x3)
                case "unity_engine::Vector3::x" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_0;
                case "unity_engine::Vector3::y" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_1;
                case "unity_engine::Vector3::z" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_2;
                case "unity_engine::Vector3::new" when arity == 3:
                    return RilsHostIntrinsic.InlineNewF32x3;
                case "unity_engine::Vector3::new" when arity == 2:
                    return RilsHostIntrinsic.InlineNewF32x2InF32x3;
                case "unity_engine::Vector3::dot" when arity == 2:
                    return RilsHostIntrinsic.Vec3Dot;
                case "unity_engine::Vector3::cross" when arity == 2:
                    return RilsHostIntrinsic.Vec3Cross;
                case "unity_engine::Vector3::sqr_magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec3SqrMagnitude;
                case "unity_engine::Vector3::magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec3Magnitude;
                case "unity_engine::Vector3::distance" when arity == 2:
                    return RilsHostIntrinsic.Vec3Distance;
                case "unity_engine::Vector3::normalized" when arity == 1:
                case "unity_engine::Vector3::normalize" when arity == 1:
                    return RilsHostIntrinsic.Vec3Normalized;
                case "unity_engine::Vector3::lerp" when arity == 3:
                    return RilsHostIntrinsic.Vec3Lerp;
                case "unity_engine::Vector3::lerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.Vec3LerpUnclamped;
                case "unity_engine::Vector3::min" when arity == 2:
                    return RilsHostIntrinsic.Vec3Min;
                case "unity_engine::Vector3::max" when arity == 2:
                    return RilsHostIntrinsic.Vec3Max;
                case "unity_engine::Vector3::scale" when arity == 2 && function.ReturnTag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec3Scale;
                case "unity_engine::Vector3::zero" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstZero;
                case "unity_engine::Vector3::one" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstOne;
                case "unity_engine::Vector3::up" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstUp;
                case "unity_engine::Vector3::down" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstDown;
                case "unity_engine::Vector3::left" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstLeft;
                case "unity_engine::Vector3::right" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstRight;
                case "unity_engine::Vector3::forward" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstForward;
                case "unity_engine::Vector3::back" when arity == 0:
                    return RilsHostIntrinsic.Vec3ConstBack;
                case "unity_engine::Vector3::add" when arity == 2:
                    return RilsHostIntrinsic.Vec3Add;
                case "unity_engine::Vector3::sub" when arity == 2:
                    return RilsHostIntrinsic.Vec3Sub;
                case "unity_engine::Vector3::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec3MulScalar;
                case "unity_engine::Vector3::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.F32 && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec3ScalarMul;
                case "unity_engine::Vector3::div" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec3DivScalar;
                case "unity_engine::Vector3::neg" when arity == 1:
                    return RilsHostIntrinsic.Vec3Neg;
                case "unity_engine::Vector3::eq" when arity == 2:
                    return RilsHostIntrinsic.Vec3Eq;
                case "unity_engine::Vector3::ne" when arity == 2:
                    return RilsHostIntrinsic.Vec3Ne;
                case "unity_engine::Vector3::move_towards" when arity == 3:
                    return RilsHostIntrinsic.Vec3MoveTowards;
                case "unity_engine::Vector3::clamp_magnitude" when arity == 2:
                    return RilsHostIntrinsic.Vec3ClampMagnitude;
                case "unity_engine::Vector3::project" when arity == 2:
                    return RilsHostIntrinsic.Vec3Project;
                case "unity_engine::Vector3::project_on_plane" when arity == 2:
                    return RilsHostIntrinsic.Vec3ProjectOnPlane;
                case "unity_engine::Vector3::reflect" when arity == 2:
                    return RilsHostIntrinsic.Vec3Reflect;
                case "unity_engine::Vector3::angle" when arity == 2:
                    return RilsHostIntrinsic.Vec3Angle;
                case "unity_engine::Vector3::signed_angle" when arity == 3:
                    return RilsHostIntrinsic.Vec3SignedAngle;

                // unity_engine::Vector2 (f32x2)
                case "unity_engine::Vector2::x" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_0;
                case "unity_engine::Vector2::y" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_1;
                case "unity_engine::Vector2::new" when arity == 2:
                    return RilsHostIntrinsic.InlineNewF32x2;
                case "unity_engine::Vector2::dot" when arity == 2:
                    return RilsHostIntrinsic.Vec2Dot;
                case "unity_engine::Vector2::sqr_magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec2SqrMagnitude;
                case "unity_engine::Vector2::magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec2Magnitude;
                case "unity_engine::Vector2::distance" when arity == 2:
                    return RilsHostIntrinsic.Vec2Distance;
                case "unity_engine::Vector2::normalized" when arity == 1:
                    return RilsHostIntrinsic.Vec2Normalized;
                case "unity_engine::Vector2::lerp" when arity == 3:
                    return RilsHostIntrinsic.Vec2Lerp;
                case "unity_engine::Vector2::lerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.Vec2LerpUnclamped;
                case "unity_engine::Vector2::zero" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstZero;
                case "unity_engine::Vector2::one" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstOne;
                case "unity_engine::Vector2::up" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstUp;
                case "unity_engine::Vector2::down" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstDown;
                case "unity_engine::Vector2::left" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstLeft;
                case "unity_engine::Vector2::right" when arity == 0:
                    return RilsHostIntrinsic.Vec2ConstRight;
                case "unity_engine::Vector2::add" when arity == 2:
                    return RilsHostIntrinsic.Vec2Add;
                case "unity_engine::Vector2::sub" when arity == 2:
                    return RilsHostIntrinsic.Vec2Sub;
                case "unity_engine::Vector2::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec2MulScalar;
                case "unity_engine::Vector2::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.F32 && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec2ScalarMul;
                case "unity_engine::Vector2::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec2MulVec;
                case "unity_engine::Vector2::div" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec2DivScalar;
                case "unity_engine::Vector2::div" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec2DivVec;
                case "unity_engine::Vector2::neg" when arity == 1:
                    return RilsHostIntrinsic.Vec2Neg;
                case "unity_engine::Vector2::eq" when arity == 2:
                    return RilsHostIntrinsic.Vec2Eq;
                case "unity_engine::Vector2::ne" when arity == 2:
                    return RilsHostIntrinsic.Vec2Ne;
                case "unity_engine::Vector2::move_towards" when arity == 3:
                    return RilsHostIntrinsic.Vec2MoveTowards;
                case "unity_engine::Vector2::clamp_magnitude" when arity == 2:
                    return RilsHostIntrinsic.Vec2ClampMagnitude;
                case "unity_engine::Vector2::min" when arity == 2:
                    return RilsHostIntrinsic.Vec2Min;
                case "unity_engine::Vector2::max" when arity == 2:
                    return RilsHostIntrinsic.Vec2Max;
                case "unity_engine::Vector2::scale" when arity == 2 && function.ReturnTag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec2MulVec;
                case "unity_engine::Vector2::reflect" when arity == 2:
                    return RilsHostIntrinsic.Vec2Reflect;
                case "unity_engine::Vector2::perpendicular" when arity == 1:
                    return RilsHostIntrinsic.Vec2Perpendicular;
                case "unity_engine::Vector2::angle" when arity == 2:
                    return RilsHostIntrinsic.Vec2Angle;
                case "unity_engine::Vector2::signed_angle" when arity == 2:
                    return RilsHostIntrinsic.Vec2SignedAngle;

                // unity_engine::Vector4 & Quaternion (f32x4)
                case "unity_engine::Vector4::x" when arity == 1:
                case "unity_engine::Quaternion::x" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_0;
                case "unity_engine::Vector4::y" when arity == 1:
                case "unity_engine::Quaternion::y" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_1;
                case "unity_engine::Vector4::z" when arity == 1:
                case "unity_engine::Quaternion::z" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_2;
                case "unity_engine::Vector4::w" when arity == 1:
                case "unity_engine::Quaternion::w" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_3;
                case "unity_engine::Vector4::new" when arity == 4:
                case "unity_engine::Quaternion::new" when arity == 4:
                    return RilsHostIntrinsic.InlineNewF32x4;
                case "unity_engine::Vector4::new" when arity == 2:
                    return RilsHostIntrinsic.InlineNewF32x2InF32x4;
                case "unity_engine::Vector4::new" when arity == 3:
                    return RilsHostIntrinsic.InlineNewF32x3InF32x4;
                case "unity_engine::Vector4::dot" when arity == 2:
                    return RilsHostIntrinsic.Vec4Dot;
                case "unity_engine::Vector4::sqr_magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec4SqrMagnitude;
                case "unity_engine::Vector4::magnitude" when arity == 1:
                    return RilsHostIntrinsic.Vec4Magnitude;
                case "unity_engine::Vector4::distance" when arity == 2:
                    return RilsHostIntrinsic.Vec4Distance;
                case "unity_engine::Vector4::normalized" when arity == 1:
                case "unity_engine::Vector4::normalize" when arity == 1:
                    return RilsHostIntrinsic.Vec4Normalized;
                case "unity_engine::Vector4::lerp" when arity == 3:
                case "unity_engine::Color::lerp" when arity == 3:
                    return RilsHostIntrinsic.Vec4Lerp;
                case "unity_engine::Vector4::lerp_unclamped" when arity == 3:
                case "unity_engine::Color::lerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.Vec4LerpUnclamped;
                case "unity_engine::Vector4::min" when arity == 2:
                    return RilsHostIntrinsic.Vec4Min;
                case "unity_engine::Vector4::max" when arity == 2:
                    return RilsHostIntrinsic.Vec4Max;
                case "unity_engine::Vector4::scale" when arity == 2 && function.ReturnTag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec4MulVec;
                case "unity_engine::Vector4::move_towards" when arity == 3:
                    return RilsHostIntrinsic.Vec4MoveTowards;
                case "unity_engine::Vector4::project" when arity == 2:
                    return RilsHostIntrinsic.Vec4Project;
                case "unity_engine::Vector4::zero" when arity == 0:
                case "unity_engine::Color::clear" when arity == 0:
                    return RilsHostIntrinsic.Vec4ConstZero;
                case "unity_engine::Vector4::one" when arity == 0:
                case "unity_engine::Color::white" when arity == 0:
                    return RilsHostIntrinsic.Vec4ConstOne;
                case "unity_engine::Vector4::add" when arity == 2:
                case "unity_engine::Color::add" when arity == 2:
                    return RilsHostIntrinsic.Vec4Add;
                case "unity_engine::Vector4::sub" when arity == 2:
                case "unity_engine::Color::sub" when arity == 2:
                    return RilsHostIntrinsic.Vec4Sub;
                case "unity_engine::Vector4::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                case "unity_engine::Color::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec4MulScalar;
                case "unity_engine::Vector4::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.F32 && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                case "unity_engine::Color::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.F32 && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec4ScalarMul;
                case "unity_engine::Color::mul" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.InlineValue:
                    return RilsHostIntrinsic.Vec4MulVec;
                case "unity_engine::Vector4::div" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                case "unity_engine::Color::div" when arity == 2 && function.Parameters[0].Tag == RilsValueTag.InlineValue && function.Parameters[1].Tag == RilsValueTag.F32:
                    return RilsHostIntrinsic.Vec4DivScalar;
                case "unity_engine::Vector4::neg" when arity == 1:
                    return RilsHostIntrinsic.Vec4Neg;
                case "unity_engine::Vector4::eq" when arity == 2:
                case "unity_engine::Color::eq" when arity == 2:
                    return RilsHostIntrinsic.Vec4Eq;
                case "unity_engine::Vector4::ne" when arity == 2:
                case "unity_engine::Color::ne" when arity == 2:
                    return RilsHostIntrinsic.Vec4Ne;
                case "unity_engine::Quaternion::mul" when arity == 2 && string.Equals(function.Parameters[1].LogicalTypeName, "unity_engine::Quaternion", StringComparison.Ordinal):
                    return RilsHostIntrinsic.QuatMulQuat;
                case "unity_engine::Quaternion::mul" when arity == 2 && string.Equals(function.Parameters[1].LogicalTypeName, "unity_engine::Vector3", StringComparison.Ordinal):
                    return RilsHostIntrinsic.QuatMulVec3;
                case "unity_engine::Quaternion::eq" when arity == 2:
                    return RilsHostIntrinsic.QuatEq;
                case "unity_engine::Quaternion::ne" when arity == 2:
                    return RilsHostIntrinsic.QuatNe;
                case "unity_engine::Quaternion::identity" when arity == 0:
                    return RilsHostIntrinsic.QuatIdentity;
                case "unity_engine::Quaternion::euler" when arity == 3:
                    return RilsHostIntrinsic.QuatEulerXyz;
                case "unity_engine::Quaternion::euler" when arity == 1:
                    return RilsHostIntrinsic.QuatEulerVec3;
                case "unity_engine::Quaternion::angle_axis" when arity == 2:
                    return RilsHostIntrinsic.QuatAngleAxis;
                case "unity_engine::Quaternion::dot" when arity == 2:
                    return RilsHostIntrinsic.QuatDot;
                case "unity_engine::Quaternion::angle" when arity == 2:
                    return RilsHostIntrinsic.QuatAngle;
                case "unity_engine::Quaternion::inverse" when arity == 1:
                    return RilsHostIntrinsic.QuatInverse;
                case "unity_engine::Quaternion::normalized" when arity == 1:
                case "unity_engine::Quaternion::normalize" when arity == 1:
                    return RilsHostIntrinsic.QuatNormalized;
                case "unity_engine::Quaternion::lerp" when arity == 3:
                    return RilsHostIntrinsic.QuatLerp;
                case "unity_engine::Quaternion::lerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.QuatLerpUnclamped;
                case "unity_engine::Quaternion::slerp" when arity == 3:
                    return RilsHostIntrinsic.QuatSlerp;
                case "unity_engine::Quaternion::slerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.QuatSlerpUnclamped;
                case "unity_engine::Quaternion::rotate_towards" when arity == 3:
                    return RilsHostIntrinsic.QuatRotateTowards;
                case "unity_engine::Quaternion::look_rotation" when arity == 1:
                    return RilsHostIntrinsic.QuatLookRotation1;
                case "unity_engine::Quaternion::look_rotation" when arity == 2:
                    return RilsHostIntrinsic.QuatLookRotation2;

                // unity_engine::Color (f32x4: r, g, b, a)
                case "unity_engine::Color::r" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_0;
                case "unity_engine::Color::g" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_1;
                case "unity_engine::Color::b" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_2;
                case "unity_engine::Color::a" when arity == 1:
                    return RilsHostIntrinsic.InlineGetF32_3;
                case "unity_engine::Color::new" when arity == 4:
                    return RilsHostIntrinsic.InlineNewF32x4;
                case "unity_engine::Color::new" when arity == 3:
                    return RilsHostIntrinsic.InlineNewF32x3WithW1;
                case "unity_engine::Color::grayscale" when arity == 1:
                    return RilsHostIntrinsic.ColorGrayscale;
                case "unity_engine::Color::max_color_component" when arity == 1:
                    return RilsHostIntrinsic.ColorMaxComponent;
                case "unity_engine::Color::black" when arity == 0:
                    return RilsHostIntrinsic.ColorConstBlack;
                case "unity_engine::Color::red" when arity == 0:
                    return RilsHostIntrinsic.ColorConstRed;
                case "unity_engine::Color::green" when arity == 0:
                    return RilsHostIntrinsic.ColorConstGreen;
                case "unity_engine::Color::blue" when arity == 0:
                    return RilsHostIntrinsic.ColorConstBlue;
                case "unity_engine::Color::yellow" when arity == 0:
                    return RilsHostIntrinsic.ColorConstYellow;
                case "unity_engine::Color::cyan" when arity == 0:
                    return RilsHostIntrinsic.ColorConstCyan;
                case "unity_engine::Color::magenta" when arity == 0:
                    return RilsHostIntrinsic.ColorConstMagenta;
                case "unity_engine::Color::gray" when arity == 0:
                case "unity_engine::Color::grey" when arity == 0:
                    return RilsHostIntrinsic.ColorConstGray;

                // unity_engine::Mathf (f32 overloads; non-f32 overloads safely rejected by Rust validation)
                case "unity_engine::Mathf::sin" when arity == 1:
                    return RilsHostIntrinsic.F32Sin;
                case "unity_engine::Mathf::cos" when arity == 1:
                    return RilsHostIntrinsic.F32Cos;
                case "unity_engine::Mathf::tan" when arity == 1:
                    return RilsHostIntrinsic.F32Tan;
                case "unity_engine::Mathf::asin" when arity == 1:
                    return RilsHostIntrinsic.F32Asin;
                case "unity_engine::Mathf::acos" when arity == 1:
                    return RilsHostIntrinsic.F32Acos;
                case "unity_engine::Mathf::atan" when arity == 1:
                    return RilsHostIntrinsic.F32Atan;
                case "unity_engine::Mathf::atan2" when arity == 2:
                    return RilsHostIntrinsic.F32Atan2;
                case "unity_engine::Mathf::sqrt" when arity == 1:
                    return RilsHostIntrinsic.F32Sqrt;
                case "unity_engine::Mathf::abs" when arity == 1:
                    return RilsHostIntrinsic.F32Abs;
                case "unity_engine::Mathf::min" when arity == 2:
                    return RilsHostIntrinsic.F32Min;
                case "unity_engine::Mathf::max" when arity == 2:
                    return RilsHostIntrinsic.F32Max;
                case "unity_engine::Mathf::clamp" when arity == 3:
                    return RilsHostIntrinsic.F32Clamp;
                case "unity_engine::Mathf::clamp01" when arity == 1:
                    return RilsHostIntrinsic.F32Clamp01;
                case "unity_engine::Mathf::lerp" when arity == 3:
                    return RilsHostIntrinsic.F32Lerp;
                case "unity_engine::Mathf::lerp_unclamped" when arity == 3:
                    return RilsHostIntrinsic.F32LerpUnclamped;
                case "unity_engine::Mathf::floor" when arity == 1:
                    return RilsHostIntrinsic.F32Floor;
                case "unity_engine::Mathf::ceil" when arity == 1:
                    return RilsHostIntrinsic.F32Ceil;
                case "unity_engine::Mathf::round" when arity == 1:
                    return RilsHostIntrinsic.F32Round;
                case "unity_engine::Mathf::pow" when arity == 2:
                    return RilsHostIntrinsic.F32Pow;
                case "unity_engine::Mathf::exp" when arity == 1:
                    return RilsHostIntrinsic.F32Exp;
                case "unity_engine::Mathf::log" when arity == 1:
                    return RilsHostIntrinsic.F32Ln;
                case "unity_engine::Mathf::sign" when arity == 1:
                    return RilsHostIntrinsic.F32Sign;
                case "unity_engine::Mathf::repeat" when arity == 2:
                    return RilsHostIntrinsic.F32Repeat;
                case "unity_engine::Mathf::ping_pong" when arity == 2:
                    return RilsHostIntrinsic.F32PingPong;

                default:
                    return RilsHostIntrinsic.None;
            }
        }
    }
}
