using System.Collections.Generic;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// 一个 H 桥组的布局结果：同 grpName 内 pinIndex 通道号构成相邻奇偶对
    /// （1,2）(3,4)(5,6)(7,8) 的两个成员成组，组内两个成员共享同一字节的相邻两位，
    /// 生成 <c>if / else if / else</c> 三态控制代码。
    /// </summary>
    public sealed class HBridgeGroupPlan
    {
        /// <summary>组名（来自 DoutConfigModel.GrpName）</summary>
        public string GrpName { get; init; } = string.Empty;

        /// <summary>组内成员名（按 pinIndex 通道号升序，恒为 2 个：奇数通道在前）</summary>
        public IReadOnlyList<string> MemberNames { get; init; } = new List<string>();

        /// <summary>组占用的绝对字节序号（组内两成员相同）</summary>
        public int ByteIdx { get; init; }

        /// <summary>组首成员在该字节内的位偏移（次成员为 BitIdx + 1）</summary>
        public int BitIdx { get; init; }
    }
}