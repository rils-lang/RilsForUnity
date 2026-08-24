using RilsForUnity;

namespace RilsForUnity.Tests
{
    [RilsModule("project_validation")]
    public static class RoslynStaticApi
    {
        [RilsExport]
        public static int Add(int left, int right) => left + right;

        [RilsExport("is_positive")]
        public static bool IsPositive(float value) => value > 0.0F;
    }
}
