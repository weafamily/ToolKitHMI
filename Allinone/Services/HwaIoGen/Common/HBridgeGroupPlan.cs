using System.Collections.Generic;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// 一个 H 桥组的布局结果：同一驱动芯片（<c>portName</c>，如 DR780X_SEL_3）内 pinIndex
    /// 通道号构成相邻奇偶对（1,2）(3,4)(5,6)(7,8) 的两个成员成组，组内两个成员共享同一字节的
    /// 相邻两位，生成 <c>if / else if / else</c> 三态控制代码。
    /// 仅 <c>DRV780X_PWM_OUT</c> / <c>SILM9210x_PWM_OUT</c> 两种输出类型参与分组。
    /// </summary>
    public sealed class HBridgeGroupPlan
    {
        /// <summary>分组键（H 桥所属驱动芯片选择器，来自 DoutConfigModel.PortName）</summary>
        public string GroupKey { get; init; } = string.Empty;

        /// <summary>组内成员名（按 pinIndex 通道号升序，恒为 2 个：奇数通道在前）</summary>
        public IReadOnlyList<string> MemberNames { get; init; } = new List<string>();

        /// <summary>组占用的绝对字节序号（组内两成员相同）</summary>
        public int ByteIdx { get; init; }

        /// <summary>组首成员在该字节内的位偏移（次成员为 BitIdx + 1）</summary>
        public int BitIdx { get; init; }
    }
}