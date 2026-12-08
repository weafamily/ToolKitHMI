using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 需要原生 CAN 硬件/厂商运行时的用例。
    /// 未设置 <c>ALLINONE_TEST_NATIVE_CAN=1</c> 时在发现阶段标记为跳过，
    /// 而不是执行到一半提前 <c>return</c>（那样会被报告为“通过”，形成虚假覆盖率）。
    /// </summary>
    public sealed class NativeHardwareFactAttribute : FactAttribute
    {
        public NativeHardwareFactAttribute()
        {
            if (!NativeCanTestGate.Enabled)
                Skip = NativeCanTestGate.SkipReason;
        }
    }
}
