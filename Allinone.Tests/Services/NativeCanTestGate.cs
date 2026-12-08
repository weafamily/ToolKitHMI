using System;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 原生 CAN 驱动（TOSUN / Kvaser）实例化闸门。
    /// <para>
    /// 这些驱动的构造函数会初始化厂商运行时（全局状态、后台线程、原生回调）。
    /// 安装了 TSMaster/Kvaser 驱动的机器上，并行测试同时初始化同一份全局运行时会
    /// 导致测试宿主进程崩溃（表现为无关用例被 blame 命中）。
    /// </para>
    /// <para>
    /// 默认跳过原生驱动实例化；设置环境变量 <c>ALLINONE_TEST_NATIVE_CAN=1</c> 后才纳入契约验证
    /// （需已安装对应厂商运行时，建议单线程运行）。
    /// </para>
    /// </summary>
    internal static class NativeCanTestGate
    {
        /// <summary>原生用例被跳过时展示给测试报告的原因。</summary>
        public const string SkipReason =
            "需要原生 CAN 硬件与厂商运行时；设置 ALLINONE_TEST_NATIVE_CAN=1 后运行";

        public static bool Enabled { get; } =
            string.Equals(
                Environment.GetEnvironmentVariable("ALLINONE_TEST_NATIVE_CAN"),
                "1",
                StringComparison.Ordinal);

        public static bool SkipNativeServices => !Enabled;

        /// <summary>是否为依赖厂商运行时的驱动实现（按类型名判定，避免加载原生库探测）。</summary>
        public static bool IsNative(Type driverType)
        {
            return driverType.Name.Contains("Tosun", StringComparison.OrdinalIgnoreCase)
                || driverType.Name.Contains("Kvaser", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldSkip(Type driverType) => !Enabled && IsNative(driverType);
    }
}
