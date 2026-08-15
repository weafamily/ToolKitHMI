using System;
using System.Collections.Generic;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// ISO 15765-2 (ISO-TP) 传输层时序参数常量。
    /// 参考 ISO 15765-2:2016 规范定义。
    /// </summary>
    public static class UdsTiming
    {
        // ===== Session 层时序（ISO 14229-2）=====

        /// <summary>P2_CAN — 默认服务响应超时 (ms)</summary>
        public const int DefaultP2Ms = 50;

        /// <summary>P2*_CAN — 扩展响应超时 (ms)，给 ECU 额外处理时间（ECU 复位等耗时操作）</summary>
        public const int ExtendedP2Ms = 5000;

        /// <summary>P2_TP — TesterPresent (0x3E) 响应超时 (ms)。实际 ECU 常因负载无法在标准 P2 内响应</summary>
        public const int TesterPresentP2Ms = 2000;

        // ===== Transport 层时序（ISO 15765-2）=====

        /// <summary>N_As — 发送方单帧/首帧最小间延迟 (ms)</summary>
        public const int N_AsMs = 25;

        /// <summary>N_Ar — 接收方最小间延迟 (ms)</summary>
        public const int N_ArMs = 25;

        /// <summary>N_Bs — 发送方等待流控帧超时 (ms)</summary>
        public const int N_BsMs = 75;

        /// <summary>N_Br — 接收方等待连续帧超时 (ms)</summary>
        public const int N_BrMs = 75;

        /// <summary>N_Cs — 发送方等待流控帧超时 (ms)，与 N_Bs 相同</summary>
        public const int N_CsMs = 75;

        /// <summary>N_Cr — 接收方等待连续帧超时 (ms)，与 N_Br 相同</summary>
        public const int N_CrMs = 75;

        /// <summary>STmin — 连续帧最小间隔时间 (ms)</summary>
        public const int STminMs = 10;

        /// <summary>BS (Block Size) — 流控帧允许的连续帧数量</summary>
        public const int BlockSize = 0; // 0 = 不限制

        // ===== 重试策略 =====

        /// <summary>最大重试次数（传输失败后）</summary>
        public const int MaxRetries = 2;

        /// <summary>重试间隔 (ms)</summary>
        public const int RetryDelayMs = 50;

        // ===== 多帧寻址 =====

        /// <summary>单帧最大数据长度 (CAN 8 字节帧 = 7 字节有效载荷)</summary>
        public const int SingleFrameMaxData = 7;

        /// <summary>首帧最大数据长度 (CAN 8 字节帧 = 6 字节有效载荷)</summary>
        public const int FirstFrameMaxData = 6;

        /// <summary>连续帧最大数据长度 (CAN 8 字节帧 = 7 字节有效载荷)</summary>
        public const int ConsecutiveFrameMaxData = 7;

        // ===== CAN FD 帧容量（ISO 15765-2:2016）=====

        /// <summary>CAN FD 最大帧容量</summary>
        public const int CanFdFrameSize = 64;

        /// <summary>CAN FD 单帧最大数据长度 (PCI byte = 长度, 1-62 直接编码)</summary>
        public const int CanFdSingleFrameMaxData = 62;

        /// <summary>CAN FD 首帧最大数据长度 (2 字节 PCI 后可用)</summary>
        public const int CanFdFirstFrameMaxData = 62;

        /// <summary>CAN FD 连续帧最大数据长度 (1 字节 PCI 后可用)</summary>
        public const int CanFdConsecutiveFrameMaxData = 63;

        /// <summary>ISO-TP 最大传输单元 (4095 字节)</summary>
        public const int MaxPduSize = 4095;

        /// <summary>Tester Present 默认间隔</summary>
        public static readonly TimeSpan DefaultTesterPresentInterval = TimeSpan.FromSeconds(3);

        /// <summary>Tester Present 超时（S3Client），必须小于 P2*_CAN 与 S3Server 的最小值</summary>
        public static readonly TimeSpan S3ClientTimeout = TimeSpan.FromMilliseconds(4000);

        // ===== ECU 复位时序（ISO 14229-1 P3 服务器恢复时间）=====

        /// <summary>硬复位/KeyOffOn 恢复延迟 (ms)，ECU 需要时间重新初始化</summary>
        public const int HardResetDelayMs = 2000;

        /// <summary>软复位恢复延迟 (ms)，比硬复位快</summary>
        public const int SoftResetDelayMs = 500;
    }

    /// <summary>
    /// 诊断服务与所需会话等级的映射常量。
    /// </summary>
    public static class UdsSessionRequirements
    {
        /// <summary>
        /// 需要 Extended 会话的诊断服务 SID 集合。
        /// 由责任链会话校验（SessionCheckHandler）使用，仅用于日志提示（不拦截）。
        /// 不包含 0x10(SessionControl)/0x22(ReadDataByIdentifier)/0x19(ReadDTCInformation)/0x3E(TesterPresent)
        /// 等 Default 会话即可执行的服务，亦不包含 0x34/0x36/0x37/0x38 等需 Programming 会话的刷写服务。
        /// </summary>
        public static readonly IReadOnlySet<byte> ExtendedSessionServices = new HashSet<byte>
        {
            0x11, // ECUReset
            0x27, // SecurityAccess
            0x2E, // WriteDataByIdentifier
            0x2F, // InputOutputControlByIdentifier
            0x31, // RoutineControl
            0x28, // CommunicationControl
            0x85, // ControlDTCSetting
            0x14, // ClearDiagnosticInformation
            0x23  // ReadMemoryByAddress
        };
    }

    /// <summary>
    /// ISO-TP PCI (Protocol Control Information) 类型。
    /// 定义 ISO 15765-2 中四种帧类型的标识。
    /// </summary>
    public enum IsoTpPciType : byte
    {
        /// <summary>单帧 (SF)：高 4 位 = 0x0</summary>
        SingleFrame = 0x0,

        /// <summary>首帧 (FF)：高 4 位 = 0x1</summary>
        FirstFrame = 0x1,

        /// <summary>连续帧 (CF)：高 4 位 = 0x2</summary>
        ConsecutiveFrame = 0x2,

        /// <summary>流控帧 (FC)：高 4 位 = 0x3</summary>
        FlowControl = 0x3
    }

    /// <summary>
    /// 流控帧状态 (Flow Status)。
    /// </summary>
    public enum FlowStatus : byte
    {
        /// <summary>继续发送 (CTS)</summary>
        ContinueToSend = 0x0,

        /// <summary>等待 (WT)</summary>
        Wait = 0x1,

        /// <summary>溢出/中止 (OVFLW)</summary>
        Overflow = 0x2
    }
}
