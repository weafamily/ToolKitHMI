using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models.Analog;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// AnalogDataViewModel 圆环动画异常路径回归测试。
    /// <para>
    /// <c>AnimateRingAsync</c> 由 <c>TriggerRingAnimationIfNeeded</c> 以 fire-and-forget 方式启动
    /// （<c>_ = AnimateRingAsync(card)</c>），故其内部异常必须自行分级处理：致命异常上抛，其余记
    /// Debug 后自吞，且 <c>finally</c> 复位 <c>IsRingAnimating</c>——否则动画标志一旦残留为 true，
    /// 该卡片后续所有 AD 值变化都会被 <c>TriggerRingAnimationIfNeeded</c> 永久跳过（动画静默失效）。
    /// </para>
    /// </summary>
    [Collection("WpfDispatcher")]
    public class AnalogDataViewModelTests
    {
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

        /// <summary>最小 analog.json：单帧（0x7FF）+ 单信号（Byte0）。</summary>
        private const string AnalogJson =
            "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":2047,\"CanIdHex\":\"0x7FF\",\"DataLength\":8}]," +
            "\"Signals\":[{\"EnumId\":\"AIN_TEST\",\"AdcType\":\"MCU\",\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0}]}";

        /// <summary><c>AnalogDataCardModel.IsRingAnimating</c> 为 internal 字段（跨程序集不可见），经反射读取。</summary>
        private static readonly FieldInfo IsRingAnimatingField = typeof(AnalogDataCardModel)
            .GetField("IsRingAnimating", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 AnalogDataCardModel.IsRingAnimating 字段");

        private static NavigationContext CreateContext() =>
            new(new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative));

        /// <summary>带超时的条件轮询（OnNavigatedTo 为 async void，禁止用固定 Task.Delay 断言时序）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, string failMessage)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > WaitTimeout)
                    throw new TimeoutException(failMessage);
                await Task.Delay(20);
            }
        }

        /// <summary>
        /// 隔离配置来源：基准目录指向全新临时目录（无 Files\analog.json），
        /// 由内嵌读取替身返回内存中的最小配置——不污染测试输出目录、不受共享夹具影响。
        /// </summary>
        private static IJsonConfigLoader CreateIsolatedLoader() =>
            new JsonConfigLoader(
                _ => AnalogJson,
                Path.Combine(Path.GetTempPath(), $"AnalogAnimTest_{Guid.NewGuid():N}"));

        /// <summary>注入 Rx 报文并等待 UiDispatcher 投递的 UI 更新回调执行完毕（同优先级 FIFO）。</summary>
        private static async Task InjectRxAsync(ICanMessageObserver observer, byte adValue)
        {
            observer.OnMessageReceived(null!, new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: 0x7FF,
                data: new byte[] { adValue, 0, 0, 0, 0, 0, 0, 0 },
                direction: CanDirectionType.Rx));

            await DispatcherHelper.InvokeAsync(() => { });
        }

        private static bool ReadIsRingAnimating(AnalogDataCardModel card) =>
            (bool)IsRingAnimatingField.GetValue(card)!;

        /// <summary>
        /// 回归守卫：动画期间发生非致命异常（以 PropertyChanged 订阅方抛出模拟 UI 绑定/渲染异常）时，
        /// 异常必须被分级自吞并记 Debug，且 <c>finally</c> 复位 <c>IsRingAnimating</c>，
        /// 使后续 AD 值变化仍能正常触发动画。
        /// </summary>
        [Fact]
        public async Task AnimateRingAsync_SubscriberThrows_LogsDebugAndResetsIsRingAnimating()
        {
            // Arrange：加载单信号配置并注册观察者
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            var vm = new AnalogDataViewModel(logMock.Object, canMock.Object, CreateIsolatedLoader());
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "配置未在超时内加载完成");
            observer.Should().NotBeNull("加载完成后应注册 CAN 观察者");

            var card = vm.Cards[0];

            // 首帧仅建立 PreviousAdValue（old < 0 不触发动画）
            await InjectRxAsync(observer!, 10);
            await WaitUntilAsync(() => card.AdValue == "10", "首帧未在超时内刷新");

            bool subscriberFired = false;
            card.PropertyChanged += (_, e) =>
            {
                // 仅在动画首帧写入的属性上抛出：该写入位于 AnimateRingAsync 的 try 块内
                if (e.PropertyName == nameof(AnalogDataCardModel.RingOpacity))
                {
                    subscriberFired = true;
                    throw new InvalidOperationException("模拟订阅方异常");
                }
            };

            // Act：10 → 20 为十位变化，经报文回调触发圆环动画（异常在动画首帧抛出并中断动画）
            await InjectRxAsync(observer!, 20);

            // Assert
            subscriberFired.Should().BeTrue("异常须发生在 AnimateRingAsync 已进入动画之后，否则未覆盖目标路径");
            ReadIsRingAnimating(card).Should().BeFalse(
                "异常被自吞后 finally 必须复位 IsRingAnimating，否则该卡片后续动画被永久跳过");
            logMock.Verify(
                l => l.Debug(
                    It.Is<string>(s => s.IndexOf("圆环动画异常中断", StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "非致命异常须记 Debug 后自吞（不得逃逸为 UnobservedTaskException）");
        }
    }
}