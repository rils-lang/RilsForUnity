using UnityEngine;

namespace RilsForUnity.Tests.DroneSwarm
{
    /// Project-local C# math helpers exposed to Rils scripts via Roslyn source generation.
    [RilsModule("swarm::math")]
    public static class SwarmMathApi
    {
        [RilsExport]
        public static float Sin(float radians) => Mathf.Sin(radians);

        [RilsExport]
        public static float Cos(float radians) => Mathf.Cos(radians);

        [RilsExport]
        public static float Smoothstep(float from, float to, float t) =>
            Mathf.SmoothStep(from, to, Mathf.Clamp01(t));

        [RilsExport]
        public static float PingPong(float t, float length) =>
            length <= 0.0f ? 0.0f : Mathf.PingPong(t, length);
    }
}
