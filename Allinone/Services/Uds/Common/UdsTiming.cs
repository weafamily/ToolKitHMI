using System;

namespace Allinone.Services.Uds.Common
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

        /// <summary>P2*_CAN — 扩展响应超时 (ms)，仅在收到 NRC 0x78 后使用</summary>
        public const int ExtendedP2Ms = 5000;

        /// <summary>
        /// P2_client 相对 ECU 广播 P2ServerMax 的客户端余量 (ms)。
        /// ISO 14229-2 的 P2_client 应大于等于 P2ServerMax；本项目默认取 50ms 余量。
        /// </summary>
        public const int P2ClientMarginMs = 50;

        // ===== Transport 层时序（ISO 15765-2）=====

        /// <summary>N_As — 发送方等待帧发送确认（总线 ACK）的超时上限 (ms)，不是发送后的固定延时</summary>
        public const int N_AsMs = 25;

        /// <summary>N_Ar — 接收方发送流控帧的确认超时上限 (ms)，不是帧间最小延迟</summary>
        public const int N_ArMs = 25;

        /// <summary>N_Bs — 发送方等待流控帧超时 (ms)</summary>
        public const int N_BsMs = 75;

        /// <summary>
        /// N_Br — 接收方自 FF 接收完成到发出 FC 的超时 (ms)。
        /// 本工具收到 FF 后立即发送 FC，未单独计时；FC 发送确认由 N_Ar 约束。
        /// </summary>
        public const int N_BrMs = 75;

        /// <summary>
        /// N_Cs — 发送方连续帧发送启动超时 (ms)。
        /// 本工具以 N_As 逐帧约束发送确认，未单独计时。
        /// </summary>
        public const int N_CsMs = 75;

        /// <summary>N_Cr — 接收方等待连续帧超时 (ms)，与 N_Br 相同</summary>
        public const int N_CrMs = 75;

        /// <summary>STmin — 连续帧最小间隔时间 (ms)</summary>
        public const int STminMs = 10;

        /// <summary>
        /// 发送方等待流控时允许的 FC.WAIT 帧数上限（ISO 15765-2 C_TL_WFTmax）。
        /// 0 表示 ECU 不允许等待；超过上限视为传输失败。
        /// </summary>
        public const int MaxFCWaitFrames = 10;

        /// <summary>BS (Block Size) — 流控帧允许的连续帧数量</summary>
        public const int BlockSize = 0; // 0 = 不限制

        // ===== 重试策略 =====

        /// <summary>最大重试次数（传输失败后）</summary>
        public const int MaxRetries = 2;

        /// <summary>重试间隔 (ms)</summary>
        public const int RetryDelayMs = 50;

        // ===== NRC 0x78 (ResponsePending) 等待护栏（可选客户端自保，非 ISO 14229-2 要求）=====

        /// <summary>
        /// 单次请求内 NRC 0x78 的最大等待次数；<b>0 = 不限制（默认，ISO 14229-2 语义）</b>。
        /// ISO 14229-2 只要求客户端在 P2* 窗口内等待 ECU 的响应（含连续的 0x78），
        /// 不规定次数/总时长上限；ECU 的合法长处理（例程、擦写等）可持续数十次 0x78。
        /// 设为正数时作为防异常 ECU 无限拖延的兜底护栏（如 100 次），需要时按 ECU 规范调整。
        /// </summary>
        public const int MaxPendingRetryCount = 0;

        /// <summary>
        /// 单次请求内 NRC 0x78 等待的总时长预算 (ms)；<b>0 = 不限制（默认，ISO 14229-2 语义）</b>。
        /// 非 0 时按<b>实际经过时间</b>累计（非"名义窗口 × 次数"），
        /// 超预算后以明确原因失败，不再等待；单次请求的<b>首个</b> 0x78 窗口始终无条件放行。
        /// </summary>
        public const int PendingTotalBudgetMs = 0;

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

        /// <summary>CAN FD 合法数据长度集合（ISO 11898-1，36/44 等长度非法）</summary>
        private static readonly int[] CanFdValidLengths = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20, 24, 32, 48, 64 };

        /// <summary>
        /// CAN FD 帧物理填充字节（补齐到合法数据长度 / 最小 8 字节时使用）。
        /// ECU 依 SF_DL 或帧长取数、忽略填充值，仅影响显示与总线字节。
        /// 如需改为 OEM 要求的填充值（如 0x00），只改此处。
        /// </summary>
        public const byte CanFdPaddingByte = 0xCC;

        /// <summary>
        /// 返回 ≥ length 的最小合法 CAN FD 数据长度（ISO 11898-1: 0-8, 12, 16, 20, 24, 32, 48, 64）。
        /// 非法长度（如 0x27 02 + 34B 密钥的 36 字节帧）会被 CAN 控制器截断或拒发，必须先补齐。
        /// </summary>
        public static int GetValidCanFdLength(int length)
        {
            foreach (int valid in CanFdValidLengths)
                if (valid >= length) return valid;
            return CanFdFrameSize;
        }

        /// <summary>经典 CAN 的 ISO-TP 最大传输单元 (12 位 FF_DL = 4095 字节)</summary>
        public const int MaxPduSize = 4095;

        /// <summary>
        /// CAN FD 的 PDU 上限 — FF_DL 超过 4095 时使用 32 位转义首帧，协议可表达至 4GiB；
        /// 此处按客户端内存护栏取 1MiB（远超常规诊断/刷写单块长度）。
        /// </summary>
        public const int MaxCanFdPduSize = 1024 * 1024;

        /// <summary>按帧格式返回 PDU 上限：经典 CAN 12 位 FF_DL；CAN FD 可用 32 位转义格式。</summary>
        public static int GetMaxPduSize(bool fdFrame) => fdFrame ? MaxCanFdPduSize : MaxPduSize;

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
}
