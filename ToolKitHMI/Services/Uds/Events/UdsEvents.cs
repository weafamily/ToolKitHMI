using Prism.Events;

namespace ToolKitHMI.Services.Uds.Events
{
    /// <summary>
    /// <b>观察者模式 (Observer Pattern)</b> — UDS 接收事件。
    /// 
    /// 协议栈解析到 ECU 的响应报文后，通过 Prism EventAggregator 发布此事件，
    /// ViewModel 订阅并更新 UI 日志列表。
    /// 
    /// 解耦关系:
    ///   UdsProtocolStack (Publisher) ──→ EventAggregator ──→ LinToolViewModel (Subscriber)
    /// </summary>
    public class UdsRxEvent : PubSubEvent<UdsRxEventPayload>
    {
    }

    /// <summary>
    /// UDS 接收事件负载 — 携带接收到的诊断报文信息。
    /// </summary>
    public class UdsRxEventPayload
    {
        /// <summary>CAN 通道索引</summary>
        public int ChannelIndex { get; set; }

        /// <summary>接收 CAN ID</summary>
        public uint CanId { get; set; }

        /// <summary>响应 SID</summary>
        public byte Sid { get; set; }

        /// <summary>完整响应数据</summary>
        public byte[] RawData { get; set; } = System.Array.Empty<byte>();

        /// <summary>接收时间戳</summary>
        public System.DateTime Timestamp { get; set; } = System.DateTime.Now;

        /// <summary>NRC 码（负响应时有效）</summary>
        public byte? Nrc { get; set; }

        /// <summary>是否为正响应</summary>
        public bool IsPositive => Nrc == null;

        public override string ToString()
        {
            string dataHex = BitConverter.ToString(RawData).Replace("-", " ");
            return $"[RX] 0x{CanId:X} SID=0x{Sid:X2} {(IsPositive ? "OK" : $"NRC=0x{Nrc:X2}")} DATA={dataHex}";
        }
    }

    /// <summary>
    /// <b>观察者模式</b> — UDS 发送事件。
    /// 
    /// 协议栈发送请求时发布此事件，用于日志记录和调试。
    /// </summary>
    public class UdsTxEvent : PubSubEvent<UdsTxEventPayload>
    {
    }

    /// <summary>UDS 发送事件负载</summary>
    public class UdsTxEventPayload
    {
        public int ChannelIndex { get; set; }
        public uint CanId { get; set; }
        public byte Sid { get; set; }
        public byte[] RawData { get; set; } = System.Array.Empty<byte>();
        public System.DateTime Timestamp { get; set; } = System.DateTime.Now;
        public bool IsFunctional { get; set; }

        public override string ToString()
        {
            string dataHex = BitConverter.ToString(RawData).Replace("-", " ");
            return $"[TX] 0x{CanId:X} SID=0x{Sid:X2}{(IsFunctional ? " (功能寻址)" : "")} DATA={dataHex}";
        }
    }

    /// <summary>
    /// <b>观察者模式</b> — 会话状态变更事件。
    /// 
    /// 状态机切换会话或安全状态变更时发布此事件，
    /// ViewModel 订阅以更新状态指示器。
    /// </summary>
    public class UdsSessionChangedEvent : PubSubEvent<UdsSessionChangedPayload>
    {
    }

    /// <summary>会话变更负载</summary>
    public class UdsSessionChangedPayload
    {
        public string CurrentSession { get; set; } = "Default";
        public string SecurityLevel { get; set; } = "Locked";
        public System.DateTime LastActivity { get; set; }

        public override string ToString()
            => $"Session={CurrentSession}, Security={SecurityLevel}";
    }
}
