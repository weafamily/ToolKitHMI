using System.Text;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// 总线协议策略接口 — 封装 CAN / CANFD（及未来 LIN / FlexRay）的所有协议差异。
    /// 每个 Build*Function 只需调用 <c>_bus.BytesPerFrame</c>、<c>_bus.CanIdFlagSuffix</c>
    /// 等属性即可，不再散落 <c>if (_isCanFd) ... else ...</c> 分支。
    /// </summary>
    public interface IBusStrategy
    {
        /// <summary>每帧最大数据字节数：CAN=8，CANFD=64</summary>
        int BytesPerFrame { get; }

        /// <summary>CAN ID 表达式中追加的标志后缀：CAN=""，CANFD=" | CANIF_FD_FLAG"</summary>
        string CanIdFlagSuffix { get; }

        /// <summary>总线类型名称：CAN / CANFD</summary>
        string TypeName { get; }

        /// <summary>帧长度标签（用于注释）：CAN 8B / CANFD 64B</summary>
        string FrameLengthLabel { get; }

        /// <summary>
        /// 生成接收回调中 CanRxPduId 比较表达式。
        /// CAN 模式：0x{id:X3}；CANFD 模式：(0x{id:X3} | CANIF_FD_FLAG)。
        /// </summary>
        string RxPduIdExpr(int id);

        /// <summary>
        /// 生成局部数组到全局数组的拷贝循环代码（直接写入 <paramref name="sb"/>）。
        /// CAN 模式：所有数组共用一个 <c>for(i=0; i&lt;8; i++)</c> 循环体；
        /// CANFD 模式：每个数组独立的 <c>for(i=0; i&lt;64; i++)</c> 循环。
        /// </summary>
        /// <param name="sb">目标 StringBuilder</param>
        /// <param name="globalPrefix">全局数组名前缀（如 g_u8_intputData）</param>
        /// <param name="localPrefix">局部数组名前缀（如 s_au8_inputData）</param>
        /// <param name="arrayCount">数组数量</param>
        void AppendCopyToGlobalArrays(StringBuilder sb, string globalPrefix, string localPrefix, int arrayCount);
    }

    

    
}
