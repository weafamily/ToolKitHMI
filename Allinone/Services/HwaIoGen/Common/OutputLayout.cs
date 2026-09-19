using System.Collections.Generic;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// Output 消息缓冲的完整布局结果：逐成员位置 + H 桥分组 + 真实占用字节数 / 帧数。
    /// 生成器、全局缓冲声明、接收回调帧数与预览帧数共用同一份结果，避免口径分叉。
    /// </summary>
    public sealed class OutputLayout
    {
        /// <summary>逐成员布局条目（按 GlobalIndex 升序，含未勾选成员）</summary>
        public IReadOnlyList<OutputLayoutEntry> Entries { get; init; } = new List<OutputLayoutEntry>();

        /// <summary>H 桥分组（按组首成员 GlobalIndex 升序）</summary>
        public IReadOnlyList<HBridgeGroupPlan> HBridgeGroups { get; init; } = new List<HBridgeGroupPlan>();

        /// <summary>实际占用字节数（光标推进结果，至少 1）</summary>
        public int TotalBytes { get; init; }

        /// <summary>按帧长切分后的消息数组个数（<see cref="TotalBytes"/> 向上取整，至少 1）</summary>
        public int FrameCount { get; init; }

        /// <summary>按成员名查找布局条目；不存在返回 null</summary>
        /// <param name="memberName">枚举成员名</param>
        public OutputLayoutEntry? Find(string memberName)
        {
            foreach (var entry in Entries)
            {
                if (entry.MemberName == memberName) return entry;
            }

            return null;
        }
    }
}