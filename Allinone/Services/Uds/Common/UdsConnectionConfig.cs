using System;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Allinone.Services.Uds.Core;

namespace Allinone.Services.Uds.Common
{
    /// <summary>UDS 连接配置（CAN ID + 安全算法）</summary>
    public class UdsConnectionConfig
    {
        /// <summary>物理寻址请求 CAN ID（Tester → ECU）</summary>
        [JsonPropertyName("RequestCanId")]
        public string RequestCanId { get; set; } = "0x7E4";

        /// <summary>物理寻址响应 CAN ID（ECU → Tester）</summary>
        [JsonPropertyName("ResponseCanId")]
        public string ResponseCanId { get; set; } = "0x7EC";

        /// <summary>功能寻址 CAN ID（默认 0x7DF，用于 TesterPresent 广播）</summary>
        [JsonPropertyName("FunctionCanId")]
        public string FunctionCanId { get; set; } = "0x7DF";

        /// <summary>安全算法类型（对应 OemType 枚举名，如 B70KSVDC / B70KSVIU / AVATR / Supplier）</summary>
        [JsonPropertyName("SecurityAlgorithm")]
        public string SecurityAlgorithm { get; set; } = "B70KSVDC";

        /// <summary>S3 会话超时时间（秒），ISO 14229-1 默认 5 秒</summary>
        [JsonPropertyName("SessionTimeoutSeconds")]
        public int SessionTimeoutSeconds { get; set; } = 5;

        /// <summary>是否使用 CAN FD 帧格式（默认 true）。
        /// true: 所有帧使用 CAN FD 格式（最大 64 字节，SF escape 编码）
        /// false: 所有帧使用经典 CAN 格式（最大 8 字节）</summary>
        [JsonPropertyName("FdFrame")]
        public bool FdFrame { get; set; } = true;

        /// <summary>CAN FD 帧是否启用比特率切换（BRS, Bit Rate Switch），默认 true。
        /// 仅在 FdFrame=true 时有效。
        /// true: FD 帧在数据段使用高比特率传输
        /// false: FD 帧始终使用标称比特率（无 BRS）</summary>
        [JsonPropertyName("FdBrs")]
        public bool FdBrs { get; set; } = true;

        /// <summary>
        /// ISO 15765-2 寻址模式（Normal / Extended），默认 Normal。
        /// Extended 时每个收发帧的首字节为地址扩展 N_TA（见 <see cref="AddressExtension"/>）。
        /// </summary>
        [JsonPropertyName("AddressingMode")]
        public string AddressingMode { get; set; } = nameof(UdsAddressingMode.Normal);

        /// <summary>
        /// 扩展寻址地址字节 N_TA（0x00-0xFF），仅 <see cref="AddressingMode"/> = Extended 时生效。
        /// </summary>
        [JsonPropertyName("AddressExtension")]
        public int AddressExtension { get; set; }

        /// <summary>是否启用扩展寻址（大小写不敏感匹配 Extended）。</summary>
        [JsonIgnore]
        public bool IsExtendedAddressing =>
            string.Equals(AddressingMode, nameof(UdsAddressingMode.Extended), StringComparison.OrdinalIgnoreCase);

        /// <summary>P2_CAN — 首个响应等待超时 (ms)，ISO 14229-2 默认 50ms。
        /// 收到 0x50 正响应后按 ECU 广播的 P2ServerMax + <see cref="P2ClientMarginMs"/> 动态覆盖。</summary>
        [JsonPropertyName("P2TimeoutMs")]
        public int P2TimeoutMs { get; set; } = UdsTiming.DefaultP2Ms;

        /// <summary>P2_client 余量 (ms)。ECU 广播 P2ServerMax 后，客户端等待时间 = 广播值 + 该余量。</summary>
        [JsonPropertyName("P2ClientMarginMs")]
        public int P2ClientMarginMs { get; set; } = UdsTiming.P2ClientMarginMs;

        /// <summary>P2*_CAN — 扩展响应超时 (ms)，ISO 14229-1 默认 5000ms。
        /// 亦作为 NRC 0x78 等待窗口时长的初值——ECU 连发 0x78 每次重启该窗口继续等待，
        /// 仅当窗口内 ECU 无任何响应才超时失败（收到 0x50 正响应后按 ECU 广播的 P2*ServerMax 动态覆盖）</summary>
        [JsonPropertyName("P2StarTimeoutMs")]
        public int P2StarTimeoutMs { get; set; } = UdsTiming.ExtendedP2Ms;

        /// <summary>N_Bs — 发送方等待流控帧超时 (ms)，ISO 15765-2 默认 75ms</summary>
        [JsonPropertyName("N_BsTimeoutMs")]
        public int N_BsTimeoutMs { get; set; } = 75;

        /// <summary>N_Cr — 接收方等待连续帧超时 (ms)，ISO 15765-2 默认 75ms</summary>
        [JsonPropertyName("N_CrTimeoutMs")]
        public int N_CrTimeoutMs { get; set; } = 75;

        /// <summary>N_As — 发送方等待帧发送确认的超时上限 (ms)，默认取 <see cref="UdsTiming.N_AsMs"/></summary>
        [JsonPropertyName("N_AsTimeoutMs")]
        public int N_AsTimeoutMs { get; set; } = UdsTiming.N_AsMs;

        /// <summary>N_Ar — 接收方发送流控帧的确认超时上限 (ms)，默认取 <see cref="UdsTiming.N_ArMs"/></summary>
        [JsonPropertyName("N_ArTimeoutMs")]
        public int N_ArTimeoutMs { get; set; } = UdsTiming.N_ArMs;

        /// <summary>
        /// 发送方容忍的 FC.WAIT 帧数上限（C_TL_WFTmax），默认取 <see cref="UdsTiming.MaxFCWaitFrames"/>；
        /// 0 表示 ECU 不允许任何 WAIT，收到第一个 WAIT 即失败。
        /// </summary>
        [JsonPropertyName("MaxFCWaitFrames")]
        public int MaxFCWaitFrames { get; set; } = UdsTiming.MaxFCWaitFrames;

        /// <summary>
        /// 校验寻址与 ISO-TP 时序配置；非法值直接拒绝打开连接（配置错误不静默降级）。
        /// </summary>
        public void Validate()
        {
            if (!string.Equals(AddressingMode, nameof(UdsAddressingMode.Normal), StringComparison.OrdinalIgnoreCase)
                && !IsExtendedAddressing)
            {
                throw new ArgumentException(
                    $"AddressingMode 仅支持 Normal / Extended，当前值: {AddressingMode}");
            }

            if (IsExtendedAddressing && (AddressExtension < 0 || AddressExtension > 0xFF))
            {
                throw new ArgumentException(
                    $"扩展寻址的 AddressExtension 必须在 0x00-0xFF，当前值: 0x{AddressExtension:X}");
            }

            if (N_AsTimeoutMs <= 0 || N_ArTimeoutMs <= 0)
                throw new ArgumentException("N_AsTimeoutMs / N_ArTimeoutMs 必须为正数");

            if (MaxFCWaitFrames < 0)
                throw new ArgumentException("MaxFCWaitFrames 不能为负数");
        }

        /// <summary>STmin — 连续帧最小间隔时间 (ms)，ISO 15765-2 默认 10ms，取值引用 <see cref="UdsTiming.STminMs"/> 常量</summary>
        [JsonPropertyName("STminMs")]
        public int STminMs { get; set; } = UdsTiming.STminMs;

        /// <summary>BS (Block Size) — 流控帧允许的连续帧数量，0 表示不限制，取值引用 <see cref="UdsTiming.BlockSize"/> 常量</summary>
        [JsonPropertyName("BlockSize")]
        public int BlockSize { get; set; } = UdsTiming.BlockSize;

        /// <summary>启用的 UDS 服务列表（用于运行时服务过滤）</summary>
        [JsonPropertyName("EnabledServices")]
        public List<string>? EnabledServices { get; set; }

        public bool IsServiceEnabled(byte sid)
        {
            if (EnabledServices == null || EnabledServices.Count == 0)
                return true;
            string sidHex = $"0x{sid:X2}";
            return EnabledServices.Any(s => s.Equals(sidHex, StringComparison.OrdinalIgnoreCase));
        }
    }
}
