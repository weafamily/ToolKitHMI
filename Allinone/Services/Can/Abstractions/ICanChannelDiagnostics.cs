namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 按通道声明诊断能力（可选接口）。
    /// <para>
    /// 驱动级 <see cref="CanCapabilities.BusState"/> / <see cref="CanCapabilities.ErrorCounters"/>
    /// 只能表达“整个驱动具备该通道能力”，无法表达“某一路是否真的探测到变量”。
    /// 实现本接口的驱动可在连接后按通道返回精确可用性；未实现时调用方回退到驱动级能力位。
    /// </para>
    /// </summary>
    public interface ICanChannelDiagnostics
    {
        /// <summary>指定逻辑通道当前是否可提供控制器状态（含由 TEC/REC 推算）。</summary>
        bool IsBusStateSupported(int channel);

        /// <summary>指定逻辑通道当前是否可提供 TEC/REC 错误计数器。</summary>
        bool IsErrorCountersSupported(int channel);
    }
}
