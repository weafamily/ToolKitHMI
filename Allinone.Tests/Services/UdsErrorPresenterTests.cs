using System;
using FluentAssertions;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Presentation;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UDS 日志状态错误信息呈现策略测试。
    ///
    /// 覆盖:
    ///   1. 8 个 <see cref="IUdsErrorPresenter"/> 策略各自的错误信息生成逻辑
    ///   2. <see cref="UdsErrorPresenterRegistry"/> 按状态分发、全集覆盖、未命中兜底
    ///
    /// 设计依据: 状态列收敛为 Positive/Negative 二态后，错误详情下沉到 StatusDetail，
    /// 由策略体系生成。本测试确保每个状态都有对应策略且文案正确，防止新增枚举值后漏注册。
    /// </summary>
    public class UdsErrorPresenterTests
    {
        private static UdsErrorPresenterRegistry CreateDefaultRegistry()
            => new UdsErrorPresenterRegistry();

        // ═══════════════════════════════════════════════════════════
        //  正响应策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void PositiveStatusPresenter_BuildErrorMessage_ReturnsNull()
        {
            var presenter = new PositiveStatusPresenter();
            presenter.Status.Should().Be(UdsResponseStatus.Positive);

            var entry = new UdsLogEntry { Status = UdsResponseStatus.Positive };
            presenter.BuildErrorMessage(entry).Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  负响应策略
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x35, "密钥无效 (invalidKey)")]
        [InlineData((byte)0x78, "响应待定 (requestCorrectlyReceivedResponsePending)")]
        [InlineData((byte)0x33, "安全访问被拒")]
        public void NegativeStatusPresenter_WithNrc_ReturnsNrcDescription(byte nrc, string expectedDesc)
        {
            var presenter = new NegativeStatusPresenter();
            presenter.Status.Should().Be(UdsResponseStatus.Negative);

            var entry = new UdsLogEntry { Status = UdsResponseStatus.Negative, NrcCode = nrc };
            presenter.BuildErrorMessage(entry).Should().Be($"NRC=0x{nrc:X2}（{expectedDesc}）");
        }

        [Fact]
        public void NegativeStatusPresenter_WithoutNrc_ReturnsFallbackMessage()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Negative };
            new NegativeStatusPresenter().BuildErrorMessage(entry).Should().Be("负响应（未返回 NRC 码）");
        }

        // ═══════════════════════════════════════════════════════════
        //  超时策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void TimeoutStatusPresenter_BuildErrorMessage_ReturnsTimeoutMessage()
        {
            var presenter = new TimeoutStatusPresenter();
            presenter.Status.Should().Be(UdsResponseStatus.Timeout);

            var entry = new UdsLogEntry { Status = UdsResponseStatus.Timeout };
            presenter.BuildErrorMessage(entry).Should().Be("传输超时（P2/P2* 超时）");
        }

        // ═══════════════════════════════════════════════════════════
        //  校验失败策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ValidationStatusPresenter_WithDetail_ReturnsDetail()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Validation, StatusDetail = "响应长度不匹配" };
            new ValidationStatusPresenter().BuildErrorMessage(entry).Should().Be("响应长度不匹配");
        }

        [Fact]
        public void ValidationStatusPresenter_WithoutDetail_ReturnsFallback()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Validation };
            new ValidationStatusPresenter().BuildErrorMessage(entry).Should().Be("响应校验失败");
        }

        // ═══════════════════════════════════════════════════════════
        //  通用失败策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void FailStatusPresenter_BuildErrorMessage_ReturnsFailMessage()
        {
            var presenter = new FailStatusPresenter();
            presenter.Status.Should().Be(UdsResponseStatus.Fail);

            var entry = new UdsLogEntry { Status = UdsResponseStatus.Fail };
            presenter.BuildErrorMessage(entry).Should().Be("通用失败（未知原因）");
        }

        // ═══════════════════════════════════════════════════════════
        //  协议栈错误策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ErrorStatusPresenter_WithDetail_ReturnsDetail()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Error, StatusDetail = "发送循环异常退出" };
            new ErrorStatusPresenter().BuildErrorMessage(entry).Should().Be("发送循环异常退出");
        }

        [Fact]
        public void ErrorStatusPresenter_WithoutDetail_ReturnsFallback()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Error };
            new ErrorStatusPresenter().BuildErrorMessage(entry).Should().Be("协议栈内部错误");
        }

        // ═══════════════════════════════════════════════════════════
        //  UI 层异常策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ExceptionStatusPresenter_WithDetail_ReturnsDetail()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Exception, StatusDetail = "Object reference not set" };
            new ExceptionStatusPresenter().BuildErrorMessage(entry).Should().Be("Object reference not set");
        }

        [Fact]
        public void ExceptionStatusPresenter_WithoutDetail_ReturnsFallback()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Exception };
            new ExceptionStatusPresenter().BuildErrorMessage(entry).Should().Be("UI 层执行异常");
        }

        // ═══════════════════════════════════════════════════════════
        //  CAN 未连接策略
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void CanNotConnectedStatusPresenter_BuildErrorMessage_ReturnsMessage()
        {
            var presenter = new CanNotConnectedStatusPresenter();
            presenter.Status.Should().Be(UdsResponseStatus.CanNotConnected);

            var entry = new UdsLogEntry { Status = UdsResponseStatus.CanNotConnected };
            presenter.BuildErrorMessage(entry).Should().Be("CAN 适配器未连接");
        }

        // ═══════════════════════════════════════════════════════════
        //  注册表分发
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Registry_BuildErrorMessage_Positive_ReturnsNull()
        {
            var registry = CreateDefaultRegistry();
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Positive };

            registry.BuildErrorMessage(entry).Should().BeNull();
        }

        [Fact]
        public void Registry_BuildErrorMessage_NegativeWithNrc_ReturnsNrcText()
        {
            var registry = CreateDefaultRegistry();
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Negative, NrcCode = 0x35 };

            registry.BuildErrorMessage(entry).Should().Be("NRC=0x35（密钥无效 (invalidKey)）");
        }

        [Fact]
        public void Registry_BuildErrorMessage_Timeout_ReturnsTimeoutText()
        {
            var registry = CreateDefaultRegistry();
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Timeout };

            registry.BuildErrorMessage(entry).Should().Be("传输超时（P2/P2* 超时）");
        }

        [Fact]
        public void Registry_AllStatuses_HaveCorrespondingPresenter()
        {
            var registry = CreateDefaultRegistry();

            foreach (UdsResponseStatus status in Enum.GetValues<UdsResponseStatus>())
            {
                var entry = new UdsLogEntry { Status = status, NrcCode = 0x35, StatusDetail = "detail" };

                var message = registry.BuildErrorMessage(entry);
                // Positive 与 Pending 为非错误状态（Pending 为两阶段发布的瞬态等待态）→ 无错误信息
                if (status is UdsResponseStatus.Positive or UdsResponseStatus.Pending)
                    message.Should().BeNull();
                else
                    message.Should().NotBeNullOrEmpty();
            }
        }
    }
}
