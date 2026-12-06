using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Adapter;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 台架验证：真实 ECU 的完整内存传输流程。
    ///
    /// 流程：0x10 编程会话 → 0x27 安全访问（种子/密钥）→ 0x31 擦除（可选）
    ///       → 0x34 请求下载 → 0x36 数据传输（按 ECU 返回的 maxNumberOfBlockLength 分块）
    ///       → 0x37 请求传输退出 → 0x11 ECU 复位（默认硬复位，可跳过）。
    ///
    /// <b>破坏性警告</b>：0x34/0x36 会擦写 ECU 内存。仅允许在隔离台架、
    /// 使用 OEM 规范给定的数据文件与地址执行；禁止对车辆或在用车运行。
    ///
    /// 安全闸门（AGENTS AGT-09）：仅当 <c>ALLINONE_HIL_FLOW=1</c> 且
    /// <c>HIL_AUTORUN_ENABLED=true</c> 时运行，且由
    /// <c>scripts/hil/Test-RealEcuMemoryTransferFlow.ps1</c> 在双重人工确认后设置。
    /// </summary>
    [Trait("Category", "HIL")]
    public sealed class HilRealEcuMemoryTransferFlowTests
    {
        private static bool Enabled =>
            string.Equals(Environment.GetEnvironmentVariable("ALLINONE_HIL_FLOW"), "1", StringComparison.Ordinal)
            && string.Equals(Environment.GetEnvironmentVariable("HIL_AUTORUN_ENABLED"), "true",
                StringComparison.OrdinalIgnoreCase);

        [Fact]
        public async Task RealEcu_FullMemoryTransferFlow()
        {
            if (!Enabled) return;

            // ── 参数解析（环境变量由脚本注入） ──
            string dataFilePath = Required("ALLINONE_HIL_FLOW_DATA_FILE");
            uint address = HexEnv("ALLINONE_HIL_FLOW_ADDRESS", 0);
            byte alfid = (byte)HexEnv("ALLINONE_HIL_FLOW_ALFID", 0x44);
            byte sessionType = (byte)HexEnv("ALLINONE_HIL_FLOW_SESSION", 0x02);
            byte securityLevel = (byte)HexEnv("ALLINONE_HIL_FLOW_SECURITY_LEVEL", 0x01);
            bool skipSecurity = IsSet("ALLINONE_HIL_FLOW_SKIP_SECURITY");
            byte[] securityKey = ParseHex(Environment.GetEnvironmentVariable("ALLINONE_HIL_FLOW_SECURITY_KEY"));
            int blockBytes = IntEnv("ALLINONE_HIL_FLOW_BLOCK_BYTES", 128);
            byte[] eraseRoutine = ParseHex(Env("ALLINONE_HIL_FLOW_ERASE_ROUTINE"));
            byte[] eraseOption = ParseHex(Env("ALLINONE_HIL_FLOW_ERASE_OPTION"));
            int erasePollIntervalMs = IntEnv("ALLINONE_HIL_FLOW_ERASE_POLL_INTERVAL_MS", 200);
            int erasePollTimeoutMs = IntEnv("ALLINONE_HIL_FLOW_ERASE_POLL_TIMEOUT_MS", 30_000);
            bool skipErasePoll = IsSet("ALLINONE_HIL_FLOW_SKIP_ERASE_POLL");
            byte resetType = (byte)HexEnv("ALLINONE_HIL_FLOW_RESET_TYPE", 0x01);
            bool skipReset = IsSet("ALLINONE_HIL_FLOW_SKIP_RESET");

            (securityLevel & 1).Should().Be(1, "安全等级必须为奇数（请求种子子功能）");
            blockBytes.Should().BeGreaterThan(0);
            if (eraseRoutine.Length > 0)
            {
                eraseRoutine.Length.Should().Be(2, "例程标识符 RID 必须为 2 字节");
                erasePollIntervalMs.Should().BeGreaterThan(0, "轮询间隔必须为正数");
                erasePollTimeoutMs.Should().BeGreaterThanOrEqualTo(erasePollIntervalMs,
                    "轮询总超时必须不小于轮询间隔");
            }
            resetType.Should().BeInRange((byte)0x01, (byte)0x03,
                "复位类型仅支持 0x01 硬复位 / 0x02 KeyOffOn / 0x03 软复位");

            var data = File.ReadAllBytes(dataFilePath);
            data.Length.Should().BeGreaterThan(0, "数据文件不能为空");
            data.Length.Should().BeLessThanOrEqualTo(64 * 1024 * 1024, "数据文件超过 64MiB 护栏，已拒绝");

            await using var bench = await FlowBench.OpenAsync();

            // ── 1. 进入编程会话 ──
            var session = await bench.Stack.AsyncExecute(sid: 0x10, subFunction: sessionType);
            EnsureSuccess($"0x10 诊断会话 0x{sessionType:X2}", session);

            // ── 2. 安全访问 ──
            if (!skipSecurity)
            {
                var seedResult = await bench.Stack.AsyncExecute(sid: 0x27, subFunction: securityLevel);
                EnsureSuccess($"0x27 请求种子（等级 0x{securityLevel:X2}）", seedResult);

                byte[] seed = seedResult.ResponseData.Skip(2).ToArray();
                if (seed.Length > 0 && seed.Any(b => b != 0))
                {
                    securityKey.Length.Should().BeGreaterThan(0,
                        "ECU 返回非零种子，必须通过 -SecurityKey 提供 OEM 算法计算出的密钥");
                    var keyResult = await bench.Stack.AsyncExecute(
                        sid: 0x27, subFunction: (byte)(securityLevel + 1), dataPayload: securityKey);
                    EnsureSuccess("0x27 发送密钥", keyResult);
                }
            }

            // ── 3. 擦除例程（可选） ──
            if (eraseRoutine.Length > 0)
            {
                var erase = await bench.Stack.AsyncExecute(
                    sid: 0x31,
                    subFunction: 0x01, // startRoutine
                    dataIdentifier: eraseRoutine,
                    dataPayload: eraseOption.Length > 0 ? eraseOption : null);
                EnsureSuccess($"0x31 擦除例程（RID=0x{eraseRoutine[0]:X2}{eraseRoutine[1]:X2}）", erase);

                // 0x31 0x03 轮询：异步擦除时 ECU 在完成前会返回 0x21/0x22（忙），
                // 直到正响应表示例程结束；0x78 已由协议栈内部按 P2* 处理。
                if (!skipErasePoll)
                {
                    await RoutineResultPoller.PollAsync(
                        () => bench.Stack.AsyncExecute(
                            sid: 0x31, subFunction: 0x03, dataIdentifier: eraseRoutine),
                        erasePollIntervalMs,
                        erasePollTimeoutMs,
                        "0x31 擦除结果查询");
                }
            }

            // ── 4. 请求下载 ──
            byte[] downloadPayload = BuildDownloadPayload(alfid, address, data.Length);
            var download = await bench.Stack.AsyncExecute(sid: 0x34, dataPayload: downloadPayload);
            EnsureSuccess("0x34 请求下载", download);

            int maxBlockLength = ParseMaxBlockLength(download.ResponseData);
            maxBlockLength.Should().BeGreaterThan(2,
                $"ECU 返回的 maxNumberOfBlockLength 必须大于 2（实际 {maxBlockLength}）");

            // 0x36 的 DataRecord = BSC(1) + 数据，因此单次数据上限 = maxBlockLength - 2
            int chunkSize = Math.Min(blockBytes, maxBlockLength - 2);
            chunkSize.Should().BeGreaterThan(0);

            // ── 5. 数据传输（BSC 从 0x01 开始，模 256 回绕） ──
            int offset = 0;
            byte bsc = 1;
            while (offset < data.Length)
            {
                int len = Math.Min(chunkSize, data.Length - offset);
                var block = new byte[len + 1];
                block[0] = bsc;
                Array.Copy(data, offset, block, 1, len);

                var transfer = await bench.Stack.AsyncExecute(sid: 0x36, dataPayload: block);
                EnsureSuccess($"0x36 数据传输（BSC=0x{bsc:X2}，偏移 {offset}，长度 {len}）", transfer);

                offset += len;
                bsc = (byte)(bsc + 1); // 0xFF → 0x00 回绕
            }

            // ── 6. 请求传输退出 ──
            var exit = await bench.Stack.AsyncExecute(sid: 0x37);
            EnsureSuccess("0x37 请求传输退出", exit);

            // ── 7. ECU 复位（默认硬复位；协议栈会等待 P3 恢复时间） ──
            if (!skipReset)
            {
                var reset = await bench.Stack.AsyncExecute(sid: 0x11, subFunction: resetType);
                EnsureSuccess($"0x11 ECU 复位（类型 0x{resetType:X2}）", reset);
            }
        }

        // ── 请求构造与解析 ──

        /// <summary>
        /// 构造 0x34 参数：dataFormatIdentifier(0x00) + ALFID + 地址 + 大小。
        /// ALFID 高半字节为地址长度，低半字节为大小长度（均 1-4 字节）。
        /// </summary>
        private static byte[] BuildDownloadPayload(byte alfid, uint address, int size)
        {
            int addrLen = (alfid >> 4) & 0x0F;
            int sizeLen = alfid & 0x0F;
            addrLen.Should().BeInRange(1, 4, $"ALFID=0x{alfid:X2} 的地址长度非法");
            sizeLen.Should().BeInRange(1, 4, $"ALFID=0x{alfid:X2} 的大小长度非法");

            if (addrLen < 4)
                address.Should().BeLessThan(1u << (addrLen * 8), $"地址 0x{address:X} 超出 {addrLen} 字节表示范围");
            if (sizeLen < 4)
                size.Should().BeLessThan(1 << (sizeLen * 8), $"数据长度 {size} 超出 {sizeLen} 字节表示范围");

            var payload = new List<byte> { 0x00, alfid };
            for (int i = addrLen - 1; i >= 0; i--) payload.Add((byte)(address >> (i * 8)));
            for (int i = sizeLen - 1; i >= 0; i--) payload.Add((byte)(size >> (i * 8)));
            return payload.ToArray();
        }

        /// <summary>
        /// 解析 0x34 正响应：74 + LFI + maxNumberOfBlockLength。
        /// LFI 高半字节为随后的字节数（1-4），低半字节保留。
        /// </summary>
        private static int ParseMaxBlockLength(byte[] response)
        {
            response.Length.Should().BeGreaterThanOrEqualTo(3, "0x34 正响应至少包含 SID + LFI + 1 字节块长度");
            response[0].Should().Be(0x74);

            int lengthBytes = (response[1] >> 4) & 0x0F;
            lengthBytes.Should().BeInRange(1, 4, $"LFI=0x{response[1]:X2} 的块长度字节数非法");
            (response.Length - 2).Should().BeGreaterThanOrEqualTo(lengthBytes,
                "0x34 正响应长度不足以容纳 maxNumberOfBlockLength");

            int value = 0;
            for (int i = 0; i < lengthBytes; i++) value = (value << 8) | response[2 + i];
            return value;
        }

        private static void EnsureSuccess(string step, UdsServiceResult result)
        {
            if (result.Success) return;

            string nrc = result.NrcCode.HasValue ? $"0x{result.NrcCode.Value:X2} {result.NrcDescription}" : "-";
            string response = result.ResponseData.Length > 0
                ? BitConverter.ToString(result.ResponseData).Replace("-", " ")
                : "-";
            throw new Xunit.Sdk.XunitException(
                $"{step} 失败：NRC={nrc}；ValidationError={result.ValidationError ?? "-"}；" +
                $"TransportError={result.TransportError ?? "-"}；响应={response}");
        }

        // ── 环境变量 ──

        private static string Required(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException($"缺少台架参数环境变量 {name}");
            return value.Trim();
        }

        private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

        private static bool IsSet(string name) =>
            string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.Ordinal);

        private static int IntEnv(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int value) ? value : fallback;

        private static uint HexEnv(string name, uint fallback)
        {
            string? raw = Environment.GetEnvironmentVariable(name)?.Trim();
            if (string.IsNullOrEmpty(raw)) return fallback;
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
            return uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                out uint value) ? value : fallback;
        }

        private static byte[] ParseHex(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<byte>();

            string normalized = raw
                .Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("-", " ")
                .Replace(",", " ");

            var bytes = new List<byte>();
            foreach (string token in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length % 2 != 0)
                    throw new InvalidOperationException($"安全密钥应为偶数个十六进制字符: {token}");
                for (int i = 0; i < token.Length; i += 2)
                    bytes.Add(byte.Parse(token.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            return bytes.ToArray();
        }

        // ══════════════════════════════════════════════════════════════
        //  台架会话（真实驱动，无脚本化 ECU）
        // ══════════════════════════════════════════════════════════════

        private sealed class FlowBench : IAsyncDisposable
        {
            private readonly ICanService _service;

            private FlowBench(UdsProtocolStack stack, CanControllerAdapter adapter,
                CanServiceManager manager, ICanService service)
            {
                Stack = stack;
                Adapter = adapter;
                Manager = manager;
                _service = service;
            }

            public UdsProtocolStack Stack { get; }

            public CanControllerAdapter Adapter { get; }

            public CanServiceManager Manager { get; }

            public static async Task<FlowBench> OpenAsync()
            {
                string driver = (Environment.GetEnvironmentVariable("ALLINONE_HIL_DRIVER") ?? "KVASER")
                    .Trim().ToUpperInvariant();

                ICanService service;
                CanHardwareType hardwareType;
                switch (driver)
                {
                    case "KVASER":
                        service = new KvaserCanService();
                        hardwareType = CanHardwareType.KVASER;
                        break;
                    case "TOSUN":
                        service = new TosunCanService();
                        hardwareType = CanHardwareType.TOSUN;
                        break;
                    case "VIRTUAL":
                        service = new VirtualCanService();
                        hardwareType = CanHardwareType.VIRTUAL;
                        break;
                    default:
                        throw new InvalidOperationException($"未知的 ALLINONE_HIL_DRIVER: {driver}");
                }

                var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
                factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);

                var manager = new CanServiceManager(factory.Object, null);
                try
                {
                    await manager.AsyncSwitchHardware(hardwareType);

                    bool canFd = IsSet("ALLINONE_HIL_CANFD");
                    var connectResult = await manager.AsyncConnectChannelDetailed(
                        new CanChannelConfig(
                            IntEnv("ALLINONE_HIL_CHANNEL", 0),
                            IntEnv("ALLINONE_HIL_BAUDRATE", 500_000),
                            canFd ? IntEnv("ALLINONE_HIL_FD_BAUDRATE", 2_000_000) : 0,
                            canFd,
                            canFd && IsSet("ALLINONE_HIL_BRS")));
                    connectResult.IsSuccess.Should().BeTrue($"台架通道连接失败: {connectResult.ErrorMessage}");

                    var inner = new CanControllerAdapter(manager);
                    var stack = new UdsProtocolStack(inner);
                    var config = new UdsConnectionConfig
                    {
                        RequestCanId = HexEnvText("ALLINONE_HIL_TX_ID", "0x7E0"),
                        ResponseCanId = HexEnvText("ALLINONE_HIL_RX_ID", "0x7E8"),
                        FunctionCanId = HexEnvText("ALLINONE_HIL_FUNCTION_ID", "0x7DF"),
                        FdFrame = canFd,
                        FdBrs = canFd && IsSet("ALLINONE_HIL_BRS"),
                        AddressingMode = Environment.GetEnvironmentVariable("ALLINONE_HIL_ADDRESSING_MODE") ?? "Normal",
                        AddressExtension = (int)HexEnv("ALLINONE_HIL_ADDRESS_EXTENSION", 0)
                    };
                    bool opened = await stack.AsyncOpen(IntEnv("ALLINONE_HIL_CHANNEL", 0), config);
                    opened.Should().BeTrue("UDS 协议栈打开失败（请检查 AddressingMode/AddressExtension 与 CAN ID）");

                    return new FlowBench(stack, inner, manager, service);
                }
                catch
                {
                    await manager.DisposeAsync();
                    (service as IDisposable)?.Dispose();
                    throw;
                }
            }

            public async ValueTask DisposeAsync()
            {
                Stack.Dispose();
                Adapter.Dispose();
                await Manager.DisposeAsync();
                (_service as IDisposable)?.Dispose();
            }

            private static string HexEnvText(string name, string fallback) =>
                Environment.GetEnvironmentVariable(name)?.Trim() is { Length: > 0 } value ? value : fallback;
        }
    }
}
