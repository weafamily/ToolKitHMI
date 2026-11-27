namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// <see cref="CanCapabilities"/> 位运算辅助，避免调用方散落 <c>(caps &amp; flag) == flag</c>。
    /// </summary>
    public static class CanCapabilityExtensions
    {
        /// <summary>是否同时包含 <paramref name="required"/> 中的所有能力位。</summary>
        public static bool Supports(this CanCapabilities capabilities, CanCapabilities required)
            => (capabilities & required) == required;

        /// <summary>是否包含任意一个指定能力位（用于"满足其一即可"的场景）。</summary>
        public static bool SupportsAny(this CanCapabilities capabilities, CanCapabilities anyOf)
            => (capabilities & anyOf) != 0;
    }
}
