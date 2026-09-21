using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Output;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// OutputDataViewModel 卡片点击测试（P1-6）。
    /// 覆盖：① 负 TestByteIdx 守卫；② 构造失败零状态变更；
    /// ③ 连点竞态代际守卫（旧回滚不覆盖新状态）；④ TestBitOffset 0..7 校验；
    /// ⑤ GetConnectedChannel 竞态降级（不全局弹窗）。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class OutputDataViewModelTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<ICanServiceManager> _canManagerMock = new(MockBehavior.Loose);
        private readonly IJsonConfigLoader _configLoader = new JsonConfigLoader();

        // ═══════════════════════════════════════════════════════════
        //  P2-5：构造函数参数非空校验（AGENTS 2.4）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Constructor_NullLog_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(null!, _canManagerMock.Object, _configLoader);
            act.Should().Throw<ArgumentNullException>().WithParameterName("log");
        }

        [Fact]
        public void Constructor_NullCanManager_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(_logMock.Object, null!, _configLoader);
            act.Should().Throw<ArgumentNullException>().WithParameterName("canManager");
        }

        [Fact]
        public void Constructor_NullConfigLoader_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(_logMock.Object, _canManagerMock.Object, null!);
            act.Should().Throw<ArgumentNullException>().WithParameterName("configLoader");
        }

        private OutputDataViewModel CreateVm()
        {
            _canManagerMock.Reset();
            _canManagerMock.Setup(m => m.IsAvailable).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
            _canManagerMock.Setup(m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            return new OutputDataViewModel(_logMock.Object, _canManagerMock.Object, _configLoader);
        }

        private static OutputDataCardModel CreateCard(
            uint canId = 0x100, int byteIdx = 0, int bitOffset = 0, bool isPwm = false)
        {
            return new OutputDataCardModel
            {
                EnumId = "TEST_01",
                TestCanId = canId,
                TestByteIdx = byteIdx,
                TestBitOffset = bitOffset,
                IsPwm = isPwm,
                TestDataLen = 64,
                IsCanFdFrame = false
            };
        }

        [Fact]
        public void ExecuteCardClick_NegativeTestByteIdx_IgnoresClick_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(byteIdx: -1);

            vm.CardClickCommand.Execute(card);

            card.IsSelected.Should().BeFalse("负 TestByteIdx 必须忽略点击（不翻转）");
            _canManagerMock.Verify(
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ExecuteCardClick_TestBitOffsetOutOfRange_IgnoresClick_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(byteIdx: 0, bitOffset: 8); // DIG 位偏移 ≥8 非法

            vm.CardClickCommand.Execute(card);

            card.IsSelected.Should().BeFalse("TestBitOffset=8 必须忽略点击（不得清整字节误伤同字节信号）");
            _canManagerMock.Verify(
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ExecuteCardClick_CanMessageConstructionFails_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(canId: 0xFFFFFFFF); // 超出 29 位 → CanMessage 构造抛 ArgumentException

            vm.CardClickCommand.Execute(card);

            // P1-6 ②：构造失败不得产生任何状态变更（翻转发生在构造之后）
            card.IsSelected.Should().BeFalse("构造失败后 IsSelected 不得被翻转");
            card.PwmDutyCycle.Should().Be(0);
            _canManagerMock.Verify(
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ExecuteCardClick_RapidClicks_OldFailureRollbackDroppedByGenerationGuard()
        {
            // 连点竞态（P1-6 ③）：第一次发送挂起 → 第二次点击成功 → 第一次失败的回滚
            // 必须被代际守卫丢弃（不得把 PWM 占空比改回随机值覆盖新状态）
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int sendCall = 0;
            _canManagerMock.Setup(m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken _) =>
                {
                    if (Interlocked.Increment(ref sendCall) == 1)
                        return gate.Task; // 第一次发送挂起
                    return Task.FromResult(true); // 后续发送成功
                });

            var vm = CreateVm();
            var card = CreateCard(byteIdx: 0, isPwm: true);

            // 点击 1：OFF → ON（PwmDutyCycle = 随机值 > 0），发送挂起
            vm.CardClickCommand.Execute(card);
            card.IsSelected.Should().BeTrue();
            int firstDuty = card.PwmDutyCycle;
            firstDuty.Should().BeGreaterThan(0);

            // 点击 2：ON → OFF（PwmDutyCycle = 0），发送成功
            vm.CardClickCommand.Execute(card);
            card.IsSelected.Should().BeFalse();
            card.PwmDutyCycle.Should().Be(0);

            // 放行第一次发送：失败 → 旧回滚被代际守卫丢弃
            gate.SetResult(false);

            // 等待异步链完成（fire-and-forget）
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (sendCall < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            card.IsSelected.Should().BeFalse("旧操作失败不得覆盖最新操作状态");
            card.PwmDutyCycle.Should().Be(0, "旧操作的回滚不得把 PWM 占空比改回随机值（代际守卫）");
        }

        [Fact]
        public void ExecuteCardClick_GetConnectedChannelThrows_DegradesToWarn_NoEscaping()
        {
            var vm = CreateVm();
            _canManagerMock.Setup(m => m.GetConnectedChannel())
                .Throws(new InvalidOperationException("硬件切换中"));

            var card = CreateCard();
            var act = () => vm.CardClickCommand.Execute(card);

            // P1-6 ⑤：竞态窗口捕获——不得逃逸到全局异常处理
            act.Should().NotThrow();
            card.IsSelected.Should().BeFalse("获取通道失败不得翻转状态");
            _canManagerMock.Verify(
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }
}
