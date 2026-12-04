using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Factory;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Pipeline;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ISO 14229 UDS 请求指令合规测试 — 阶段 1（协议栈层）。
    ///
    /// 覆盖三个维度（依据 docs/uds/ISO14229-ComplianceTestDesign.md §5.1/§5.2/§5.3）：
    ///   A. ENC 编码向量（数据驱动，iso14229-vectors.json，直接断言 Handler.BuildRequest 输出）
    ///   B. NRC 端到端（栈级 mock `7F &lt;sid&gt; &lt;nrc&gt;` → Success=false / NrcCode 映射）
    ///   C. TIM 时序（P2/P2*/P2_TP 超时捕获、0x78 单次挂起、SPR 无等待、0x27 奇数功能寻址不抑制）
    ///   D. Phase 0/1 集成（服务未启用 / 不支持的 SID / 超时参数越界）
    ///
    /// 已由既有测试覆盖、此处不重写的内容（见 UdsProtocolStackTests.cs）：
    ///   0x78 预算耗尽（:213）、0x78 取消（:237）、Dispose/序列化（:41-109）、TesterPresent（:350-453）。
    /// 空 SID / 子功能 0xFF 的管线拦截已由 UdsRequestPipelineTests.cs 精确覆盖，故 D 组不重复。
    /// </summary>
    public class UdsIso14229ComplianceTests
    {
        private readonly Mock<ICanControllerAdapter> _adapterMock = new(MockBehavior.Loose);

        // 发送/接收计数器（xUnit 每个用例实例化本类，字段天然隔离，无需显式复位）
        private int _sendCount;
        private readonly List<uint> _sentCanIds = new();
        private readonly List<int> _receiveTimeouts = new();
        private int _receiveCount;

        /// <summary>构造协议栈（未打开），AsyncSend 计数并记录 CAN ID。</summary>
        private UdsProtocolStack CreateStack()
        {
            _adapterMock.Reset();
            _adapterMock.SetupGet(a => a.TxId).Returns(0x7E0);
            _adapterMock.SetupGet(a => a.RxId).Returns(0x7E8);
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((canId, _, _, _, _, _) =>
                {
                    _sendCount++;
                    _sentCanIds.Add(canId);
                });
            // 桥接 BeginReceive → 各用例的 AsyncReceive 桩（协议栈已改为发送前注册接收者）
            _adapterMock.StubDeferredReceive();
            return new UdsProtocolStack(_adapterMock.Object, log: null);
        }

        /// <summary>按默认物理寻址配置打开协议栈（P2/P2* 走 UdsConnectionConfig 默认 50/5000）。</summary>
        private async Task<UdsProtocolStack> OpenStackAsync(UdsConnectionConfig? config = null)
        {
            var stack = CreateStack();
            config ??= new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF"
            };
            (await stack.AsyncOpen(0, config)).Should().BeTrue();
            return stack;
        }

        // ═══════════════════════════════════════════════════════════
        //  A. ENC 编码向量（JSON 数据驱动）
        // ═══════════════════════════════════════════════════════════

        /// <summary>ENC 向量模型（对应 iso14229-vectors.json 单个 vector 对象）。</summary>
        public sealed class EncVector
        {
            public string Id { get; set; } = string.Empty;
            public string Sid { get; set; } = string.Empty;
            public string? SubFunction { get; set; }
            public string? DataIdentifier { get; set; }
            public string? DataPayload { get; set; }
            public bool SuppressPositiveResponse { get; set; }
            public string ExpectedRequest { get; set; } = string.Empty;
            public string? ExpectedErrorContains { get; set; }
            public string ExpectedOutcome { get; set; } = string.Empty;
            public string? Note { get; set; }
        }

        private sealed class VectorFile
        {
            public List<EncVector> Vectors { get; set; } = new();
        }

        public static IEnumerable<object[]> EncVectors()
        {
            foreach (var vector in LoadVectors().Vectors)
                yield return new object[] { vector.Id, vector };
        }

        [Theory]
        [MemberData(nameof(EncVectors))]
        public void EncVector_BuildRequest_MatchesExpected(string id, EncVector vector)
        {
            byte sid = ParseHexByte(vector.Sid);
            var handler = new UdsServiceFactory().Create(sid);
            var context = new UdsServiceContext
            {
                Sid = sid,
                SubFunctionId = ParseByteOrNull(vector.SubFunction),
                DataIdentifier = ParseHex(vector.DataIdentifier),
                DataPayload = ParseHex(vector.DataPayload),
                SuppressPositiveResponse = vector.SuppressPositiveResponse
            };

            if (string.Equals(vector.ExpectedOutcome, "Success", StringComparison.OrdinalIgnoreCase))
            {
                byte[] request = handler.BuildRequest(context);
                ToHex(request).Should().Be(vector.ExpectedRequest, $"{id} 请求编码不符");
            }
            else
            {
                Action act = () => handler.BuildRequest(context);
                var ex = act.Should().Throw<InvalidOperationException>($"{id} 应抛 InvalidOperationException").Which;
                ex.Message.Should().Contain(vector.ExpectedErrorContains!, $"{id} 校验文案不符");
            }
        }

        private static VectorFile LoadVectors()
        {
            string path = LocateVectorFile();
            string json = File.ReadAllText(path, System.Text.Encoding.UTF8);
            return JsonSerializer.Deserialize<VectorFile>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new VectorFile();
        }

        /// <summary>从 AppContext.BaseDirectory 向上定位含 Allinone.sln 的仓库根，再拼 TestData 路径。</summary>
        private static string LocateVectorFile()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Allinone.sln")))
                    return Path.Combine(dir.FullName, "Allinone.Tests", "TestData", "iso14229-vectors.json");
                dir = dir.Parent;
            }
            throw new FileNotFoundException("未找到 Allinone.sln，无法定位向量表 iso14229-vectors.json");
        }

        private static string ToHex(byte[] data) => BitConverter.ToString(data).Replace("-", " ");

        private static byte ParseHexByte(string hex) =>
            Convert.ToByte(hex.Replace("0x", "").Replace("0X", "").Replace(" ", ""), 16);

        private static byte? ParseByteOrNull(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return null;
            return Convert.ToByte(hex.Replace("0x", "").Replace("0X", "").Replace(" ", ""), 16);
        }

        private static byte[]? ParseHex(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return null;

            string cleaned = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            var bytes = new byte[cleaned.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(cleaned.Substring(i * 2, 2), 16);
            return bytes;
        }

        // ═══════════════════════════════════════════════════════════
        //  B. NRC 端到端（栈级 mock 7F <sid> <nrc>）
        //     0x78 行不在本表内——其端到端循环由 TIM-078-01 覆盖
        //     （0x78 连发等待/窗口超时/取消已由 UdsProtocolStackTests 覆盖）。
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData("ISO14229-NRC-0x10-01", (byte)0x22, (byte)0x10)]
        [InlineData("ISO14229-NRC-0x11-01", (byte)0x22, (byte)0x11)]
        [InlineData("ISO14229-NRC-0x12-01", (byte)0x22, (byte)0x12)]
        [InlineData("ISO14229-NRC-0x13-01", (byte)0x22, (byte)0x13)]
        [InlineData("ISO14229-NRC-0x14-01", (byte)0x22, (byte)0x14)]
        [InlineData("ISO14229-NRC-0x21-01", (byte)0x22, (byte)0x21)]
        [InlineData("ISO14229-NRC-0x22-01", (byte)0x22, (byte)0x22)]
        [InlineData("ISO14229-NRC-0x24-01", (byte)0x22, (byte)0x24)]
        [InlineData("ISO14229-NRC-0x31-01", (byte)0x22, (byte)0x31)]
        [InlineData("ISO14229-NRC-0x7E-01", (byte)0x22, (byte)0x7E)]
        [InlineData("ISO14229-NRC-0x7F-01", (byte)0x22, (byte)0x7F)]
        [InlineData("ISO14229-NRC-0x33-01", (byte)0x27, (byte)0x33)]
        [InlineData("ISO14229-NRC-0x35-01", (byte)0x27, (byte)0x35)]
        [InlineData("ISO14229-NRC-0x37-01", (byte)0x27, (byte)0x37)]
        public async Task NrcEndToEnd_MapsNrcCode(string id, byte sid, byte nrc)
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x03, 0x7F, sid, nrc });

            UdsServiceResult result = sid == 0x27
                ? await stack.AsyncExecute(0x27, subFunction: (byte)0x01)
                : await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeFalse($"{id}");
            result.NrcCode.Should().Be(nrc, $"{id} NRC 映射不符");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  C. TIM 时序（端到端）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TIM_P2_01_P2Timeout_SendsOnce_ThenTimeout()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => _receiveTimeouts.Add(timeoutMs))
                .ThrowsAsync(new TimeoutException("响应超时 (mock)"));

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeFalse();
            result.TransportError.Should().Contain("响应超时");
            _sendCount.Should().Be(1, "响应超时不重发，请求仅发送一次");
            _receiveTimeouts.Should().Equal(new[] { 50 }, "Phase 0 应为 0x22 选 P2=50ms");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_P2_02_TimeoutResult_CarriesMeasuredFrameLogs()
        {
            // 回归：超时结果的 FrameLogs 必须携带实测上总线的请求帧（响应超时不重发，仅 1 帧）——
            // 此前超时路径丢弃传输层帧日志，显示层回退合成帧（按编码规则推测，与实测帧
            // 格式不一致）；修复后诊断日志请求列以实测帧为单一来源
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("响应超时 (mock)"));

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeFalse();
            result.TransportError.Should().Contain("响应超时");
            result.FrameLogs.Should().NotBeEmpty("超时结果应携带传输层实测帧日志");
            result.FrameLogs.Count(f => f.Direction == IsoTpFrameDirection.Send)
                .Should().Be(1, "响应超时不重发，帧级证据只应有首次发送帧");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_P2STAR_01_EcuReset_UsesP2StarTimeout()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => _receiveTimeouts.Add(timeoutMs))
                // 用 NRC 0x12 响应，避免正响应触发 Phase 5.1 的 2s 复位恢复延迟
                .ReturnsAsync(new byte[] { 0x03, 0x7F, 0x11, 0x12 });

            var result = await stack.AsyncExecute(0x11, subFunction: (byte)0x01);

            result.Success.Should().BeFalse();
            result.NrcCode.Should().Be(0x12);
            _receiveTimeouts.Should().Equal(new[] { 5000 }, "Phase 0 应为 0x11 选 P2*=5000ms");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_P2TP_01_TesterPresent_UsesDedicatedP2TpTimeout()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => _receiveTimeouts.Add(timeoutMs))
                .ReturnsAsync(new byte[] { 0x02, 0x7E, 0x80 });

            var result = await stack.AsyncExecute(0x3E, subFunction: (byte)0x00);

            result.Success.Should().BeTrue();
            // D1 修复（2026-08-19）：0x3E 改读专用常量 UdsTiming.TesterPresentP2Ms=2000ms，
            // 原实现读 P2StarTimeoutMs（默认 5000）导致 P2_TP 设计意图失效。
            _receiveTimeouts.Should().Equal(new[] { 2000 }, "0x3E 应使用专用 P2_TP=2000ms");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_078_01_SinglePending_ThenSuccess_NoResend()
        {
            var stack = await OpenStackAsync();
            int receiveCall = 0;
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => _receiveTimeouts.Add(timeoutMs))
                .Returns((uint canId, int timeoutMs, CancellationToken ct) =>
                {
                    byte[] frame = ++receiveCall == 1
                        ? new byte[] { 0x03, 0x7F, 0x22, 0x78 }
                        : new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 };
                    return Task.FromResult(frame);
                });

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeTrue();
            _sendCount.Should().Be(1, "0x78 等待期间不得重发请求");
            _receiveTimeouts.Should().Equal(new[] { 50, 5000 }, "首次 P2=50ms，0x78 后切换 P2*=5000ms");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_SPR_01_FunctionalAddressing_SendsWithoutWait()
        {
            var stack = await OpenStackAsync();
            stack.IsFunctionalAddressing = true;
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, _, _) => _receiveCount++)
                .ReturnsAsync(Array.Empty<byte>());

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("已发送（抑制正响应）");
            _sendCount.Should().Be(1);
            _sentCanIds.Should().ContainSingle().Which.Should().Be(0x7DF, "SPR 分支应使用功能寻址 0x7DF");
            _receiveCount.Should().Be(0, "SPR 分支不得等待响应");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_TIM_0x27_OddSubFunction_FunctionalAddressing_DoesNotSuppress()
        {
            var stack = await OpenStackAsync();
            stack.IsFunctionalAddressing = true;
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, _, _) => _receiveCount++)
                .ReturnsAsync(new byte[] { 0x02, 0x67, 0x01 });

            var result = await stack.AsyncExecute(0x27, subFunction: (byte)0x01);

            result.Success.Should().BeTrue();
            _sendCount.Should().Be(1);
            _receiveCount.Should().Be(1, "0x27 奇数子功能在功能寻址下不抑制（Phase 0 SPR 例外），走正常等待路径");
            stack.Dispose();
        }

        [Fact]
        public void ISO14229_TIM_S3_01_S3ClientPolicy_BelowP2Star_AndTesterPresentInterval()
        {
            // ISO 14229-2：TesterPresent 间隔必须短于 S3Client（否则两次 0x3E 之间 ECU 已判
            // 会话超时并回退 Default）；S3Client 必须短于 P2*_CAN，保证客户端等待窗口覆盖
            // ECU 处理时长。此处锁定常量关系，防止后续调参破坏会话保持能力。
            var s3ClientMs = (int)UdsTiming.S3ClientTimeout.TotalMilliseconds;
            var tpIntervalMs = (int)UdsTiming.DefaultTesterPresentInterval.TotalMilliseconds;

            s3ClientMs.Should().Be(4000, "S3Client 为 4000ms");
            tpIntervalMs.Should().Be(3000, "TesterPresent 间隔为 3000ms");
            tpIntervalMs.Should().BeLessThan(s3ClientMs, "发送间隔必须短于 S3Client");
            s3ClientMs.Should().BeLessThan(UdsTiming.ExtendedP2Ms, "S3Client 必须短于 P2*_CAN（5000ms）");
        }

        // ═══════════════════════════════════════════════════════════
        //  D. Phase 0/1 集成
        //     空 SID / 子功能 0xFF 已由 UdsRequestPipelineTests.cs 精确覆盖，此处不重复。
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_Phase0_ServiceNotEnabled_ReturnsValidationError()
        {
            var config = new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                EnabledServices = new List<string> { "0x10" }
            };
            var stack = await OpenStackAsync(config);

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("未在配置中启用");
            _sendCount.Should().Be(0, "服务未启用时不得发送");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_Phase3_UnsupportedSid_ReturnsValidationError()
        {
            var stack = await OpenStackAsync();

            var result = await stack.AsyncExecute(0x30);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("不支持的 SID");
            _sendCount.Should().Be(0, "不支持的 SID 不得发送");
            stack.Dispose();
        }

        [Theory]
        [InlineData(5, "超时时间过短: 5ms（最小 10ms）")]
        [InlineData(60001, "超时时间过长: 60001ms（最大 60s）")]
        public void ISO14229_Phase1_TimeoutOutOfRange_ReturnsValidationError(int timeoutMs, string expectedError)
        {
            using var sm = new UdsSessionStateMachine();
            var pipeline = new UdsRequestPipeline();
            var context = new UdsServiceContext { Sid = 0x22, TimeoutMs = timeoutMs };

            pipeline.Execute(context, sm).Should().Be(expectedError);
        }

        [Fact]
        public async Task ISO14229_Phase3_InvalidSubFunction_ReturnsValidationError()
        {
            // D2 修复（2026-08-19）：0x10/0x11 Handler 增加合法子功能集合校验，
            // 非法值在 BuildRequest 抛出 → Phase 3 捕获 → ValidationError，零发送。
            var stack = await OpenStackAsync();

            var result = await stack.AsyncExecute(0x10, subFunction: (byte)0x05);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("请求构建失败");
            result.ValidationError.Should().Contain("0x05");
            _sendCount.Should().Be(0, "非法子功能不得发送");
            stack.Dispose();
        }
    }
}
