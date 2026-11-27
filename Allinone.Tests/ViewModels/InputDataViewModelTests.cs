using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models.Input;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// InputDataViewModel 导航生命周期与报文位解析回归测试。
    /// <para>
    /// P0-12 回归：OnNavigatedTo 的配置加载（await 续体总是异步投递到 Dispatcher）期间导航离开——
    /// 旧实现加载完成后无条件注册观察者到已销毁 VM（常驻泄漏）；
    /// 新实现（ActivationScope 激活会话）在途会话失效，不注册。
    /// P1-2 回归：配置加载受取消令牌约束（离开即取消），在途续体既不写卡片状态、也不注册观察者。
    /// </para>
    /// <para>
    /// 归属 <c>WpfDispatcher</c> 集合（该集合托管 <see cref="DataPageConfigFixture"/>）——
    /// 保证 Dispatcher 生命周期与测试对齐。顺序保证：OnNavigatedTo 的 await 捕获
    /// DispatcherSynchronizationContext → 续体总是异步投递，因此同一 Dispatcher 动作内
    /// "先 OnNavigatedTo 后 OnNavigatedFrom"时，离开必然先于加载续体执行——确定性竞态。
    /// </para>
    /// </summary>
    [Collection("WpfDispatcher")]
    public class InputDataViewModelTests
    {
        private const int SignalCount = 10_000;
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

        /// <summary>共享夹具生成的 input 配置路径（含 10,000 信号，由 DataPageConfigFixture 生成）。</summary>
        private static string FixtureConfigPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "input.json");

        /// <summary>
        /// 以内嵌读取替身注入共享夹具配置：取消固定路径自动加载后，大配置（10,000 信号，
        /// 用于拉长加载窗口）改由替身供给，保持既有导航竞态断言不变。
        /// </summary>
        private static IJsonConfigLoader CreateFixtureLoader() =>
            new JsonConfigLoader(_ => File.ReadAllText(FixtureConfigPath));

        /// <summary>线程安全计数器（Interlocked 实现，供 Moq Callback 跨线程自增）。</summary>
        private sealed class Counter
        {
            private int _value;
            public int Value => Volatile.Read(ref _value);
            public void Increment() => Interlocked.Increment(ref _value);
        }

        private static NavigationContext CreateContext() =>
            new(new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative));

        /// <summary>带超时的条件轮询（替代固定 Task.Delay——加载耗时不确定，轮询确定性强）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, string failMessage)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > WaitTimeout)
                    throw new TimeoutException(failMessage);
                await Task.Delay(50);
            }
        }

        /// <summary>统计 AttachObserver 调用次数的线程安全计数器（经 Moq Callback 自增）。</summary>
        private static (Mock<ICanServiceManager> Mock, Counter AttachCount) CreateCanMock()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            var attachCount = new Counter();
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback(() => attachCount.Increment());
            return (canMock, attachCount);
        }

        // ──────────── 导航竞态（P0-12） ────────────

        /// <summary>
        /// P0-12 回归：配置加载在途时导航离开，加载续体不得把观察者注册到已销毁 VM；
        /// 再次进入则以新激活会话正常注册。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var (canMock, attachCount) = CreateCanMock();
            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, CreateFixtureLoader());

            var ctx = CreateContext();
            // 同一 Dispatcher 动作内：先 OnNavigatedTo（加载挂起）后 OnNavigatedFrom——
            // 离开既使激活会话失效（P0-12），也取消在途加载（P1-2），续体随即以取消结束，
            // 因此该断言不依赖"加载是否已完成"（消除取消生效时机的竞态）
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.OnNavigatedTo(ctx);
                vm.OnNavigatedFrom(ctx);
            });

            await Task.Delay(200); // 留出取消传播 + 续体收尾时间
            attachCount.Value.Should().Be(0, "导航离开后加载续体不得注册观察者（P0-12）");

            // 再次进入：新激活会话 + 新取消源，加载完成并正常注册
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "再次进入后配置未在超时内加载完成");
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        // ──────────── 配置编码告警（中文乱码回归守卫） ────────────

        /// <summary>
        /// 回归守卫：右键选定的外部配置以 GBK/ANSI 保存时，中文描述按 UTF-8 解码会产生 U+FFFD（界面显示 □）。
        /// 加载器必须显式 Warn 告警，不得静默乱码；乱码不阻断加载（重载语义 = 外部命中）。
        /// 临时文件独立于共享夹具，finally 清理。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_ReloadFromNonUtf8File_LogsWarnAndKeepsLoading()
        {
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var (canMock, attachCount) = CreateCanMock();
            var vm = new InputDataViewModel(logMock.Object, canMock.Object, CreateFixtureLoader());

            // 先按默认来源加载，确认页面已就绪
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "默认配置未在超时内加载完成");

            // GBK 字节序列 "没贴片"（0xC3BB 0xCCF9 0xC6AC）：按 UTF-8 解码得到 û + U+FFFD + Ƭ
            var gbkBytes = new byte[] { 0x44, 0x31, 0x39, 0xC3, 0xBB, 0xCC, 0xF9, 0xC6, 0xAC };
            // 以 Latin1 逐字节落盘，保证字节原样（不被 UTF-8 重编码）
            var json = "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":1535,\"DataLength\":8}]," +
                       "\"Signals\":[{\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0," +
                       "\"EnumId\":\"SI_X_IN\",\"Description\":\"" +
                       System.Text.Encoding.Latin1.GetString(gbkBytes) + "\"}]}";
            var tempPath = Path.Combine(Path.GetTempPath(), $"InputGbk_{Guid.NewGuid():N}.json");

            try
            {
                File.WriteAllBytes(tempPath, System.Text.Encoding.Latin1.GetBytes(json));

                var reload = await DispatcherHelper.InvokeAsync(() => vm.ReloadConfigurationAsync(tempPath));
                await reload;

                vm.Cards.Should().HaveCount(1, "重载须按外部文件重建卡片（旧卡片的 10,000 张已清空）");
                vm.Cards[0].Description.Should().Contain("\uFFFD", "GBK 中文按 UTF-8 解码必然产生替换字符");
                attachCount.Value.Should().Be(1, "重载不得重复注册 CAN 观察者");
                logMock.Verify(
                    l => l.Warn(
                        It.Is<string>(s => s.IndexOf("不是有效的 UTF-8", StringComparison.Ordinal) >= 0),
                        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                    Times.Once,
                    "非 UTF-8 配置必须伴随告警，不得静默乱码");
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        // ──────────── 报文位解析 + 合并刷新（批量刷新回归守卫） ────────────

        /// <summary>构造一帧 Rx 报文（fixture 帧：CanId=0x5FF、CAN FD、DataLength=64）。</summary>
        private static CanMessage NewRxFrame(byte[] data) =>
            new(0, 0, 0x5FF, data, CanDirectionType.Rx, CanFrameFormat.CANFD, isCanFd: true);

        /// <summary>构造 64 字节、全部填充为指定值的帧数据。</summary>
        private static byte[] FillFrameData(byte value)
        {
            var data = new byte[64];
            for (int i = 0; i < data.Length; i++) data[i] = value;
            return data;
        }

        /// <summary>进入页面并等待观察者注册，返回被测 VM 与捕获到的观察者。</summary>
        private static async Task<(InputDataViewModel Vm, ICanMessageObserver Observer)> SetupInputVmWithObserverAsync()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, CreateFixtureLoader());

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "配置加载未在超时内完成");
            await WaitUntilAsync(() => observer != null, "观察者未在超时内注册");
            return (vm, observer!);
        }

        /// <summary>
        /// 位解析经预分配缓冲 + 合并刷新落到卡片：全 1 帧点亮全部卡片，全 0 帧全部熄灭。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_RxFrameBits_AppliedToAllCards()
        {
            var (vm, observer) = await SetupInputVmWithObserverAsync();

            await DispatcherHelper.InvokeAsync(() =>
                observer.OnMessageReceived(this, NewRxFrame(FillFrameData(0xFF))));
            await WaitUntilAsync(() => vm.Cards.All(c => c.IsRunning), "全 1 帧未在超时内点亮全部卡片");

            await DispatcherHelper.InvokeAsync(() =>
                observer.OnMessageReceived(this, NewRxFrame(FillFrameData(0x00))));
            await WaitUntilAsync(() => vm.Cards.All(c => !c.IsRunning), "全 0 帧未在超时内熄灭全部卡片");
        }

        /// <summary>
        /// 同一 Dispatcher 周期内连投多帧：刷新被合并，且以最后一帧的位模式为准（不丢更新）。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_BurstFrames_CoalescedFlushKeepsLastState()
        {
            var (vm, observer) = await SetupInputVmWithObserverAsync();

            var on = FillFrameData(0xFF);
            var off = FillFrameData(0x00);
            await DispatcherHelper.InvokeAsync(() =>
            {
                observer.OnMessageReceived(this, NewRxFrame(on));
                observer.OnMessageReceived(this, NewRxFrame(off));
                observer.OnMessageReceived(this, NewRxFrame(on));
            });

            await WaitUntilAsync(() => vm.Cards.All(c => c.IsRunning), "合并刷新未以最后一帧状态收敛");
        }

        /// <summary>
        /// 回归守卫：报文已请求刷新但刷新回调尚未执行时导航离开——
        /// 在途刷新必须失效（映射表已置空），不得把已熄灭的卡片重新点亮。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_NavigateAwayWithPendingFlush_CardsStayOff()
        {
            var (vm, observer) = await SetupInputVmWithObserverAsync();

            var ctx = CreateContext();
            await DispatcherHelper.InvokeAsync(() =>
            {
                observer.OnMessageReceived(this, NewRxFrame(FillFrameData(0xFF))); // 刷新仍在 Dispatcher 队列中
                vm.OnNavigatedFrom(ctx);                                          // 熄灭卡片 + 置空映射表
            });

            vm.Cards.Should().OnlyContain(c => !c.IsRunning, "离开时卡片应全部熄灭");

            // 留出在途刷新回调的执行时间，确认其确实已失效
            await Task.Delay(200);
            vm.Cards.Should().OnlyContain(c => !c.IsRunning, "在途刷新回调必须失效，不得重新点亮卡片");
        }

        /// <summary>
        /// 回归守卫：通道断开必须同时重置解析基线。仅熄灭卡片而不重置位基线时，
        /// 重连后 ECU 仍上报"断链前为 1"的同一位会走 changed=false 短路，
        /// 卡片将保持熄灭直到该位再次发生 0→1 翻转——视觉状态与真实信号长期不一致。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_ReconnectWithUnchangedBits_CardsRelight()
        {
            var (vm, observer) = await SetupInputVmWithObserverAsync();

            // 点亮全部卡片（位基线全为 true）
            await DispatcherHelper.InvokeAsync(() =>
                observer.OnMessageReceived(this, NewRxFrame(FillFrameData(0xFF))));
            await WaitUntilAsync(() => vm.Cards.All(c => c.IsRunning), "全 1 帧未在超时内点亮全部卡片");

            // 断链：熄灭全部卡片（修复点还包括同步重置位基线）
            await DispatcherHelper.InvokeAsync(() =>
                observer.OnChannelStatusChanged(this,
                    new ChannelStatusInfo(0, ChannelConnectionState.Disconnected)));
            await WaitUntilAsync(() => vm.Cards.All(c => !c.IsRunning), "断链后卡片未在超时内全部熄灭");

            // 重连后 ECU 上报同一位模式（位值未变化）——必须重新点亮，不得被"未变化"短路
            await DispatcherHelper.InvokeAsync(() =>
                observer.OnMessageReceived(this, NewRxFrame(FillFrameData(0xFF))));
            await WaitUntilAsync(() => vm.Cards.All(c => c.IsRunning),
                "重连后同一位模式未重新点亮——断链未重置解析基线");
        }

        // ──────────── 悬浮统计徽标：点亮计数 ────────────

        /// <summary>隔离配置：单帧（0x5FF）+ 3 个信号（Byte0.0 / Byte0.1 / Byte1.0），便于精确断言计数。</summary>
        private const string CountBadgeJson =
            "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":1535,\"CanIdHex\":\"0x5FF\",\"DataLength\":64}]," +
            "\"Signals\":[{\"EnumId\":\"SI_A\",\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0}," +
            "{\"EnumId\":\"SI_B\",\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":1}," +
            "{\"EnumId\":\"SI_C\",\"FrameIndex\":0,\"ByteIdx\":1,\"BitOffset\":0}]}";

        /// <summary>
        /// 点亮计数与卡片状态严格同步：位变化才增减（重复上报同一状态不重复计数，防计数漂移）、
        /// 全 0 帧归零、断链归零、导航离开归零；总数随配置加载回填。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_LitCount_TracksBitChangesAndResets()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object,
                new JsonConfigLoader(_ => CountBadgeJson));

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => observer != null, "观察者未在超时内注册");

            vm.TotalCardCount.Should().Be(3, "总数须随配置加载回填");
            vm.LitCardCount.Should().Be(0, "刚加载完成时尚无点亮的卡片");

            // Byte0=0x01 → 仅 SI_A 点亮
            var one = new byte[64];
            one[0] = 0x01;
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(one)));
            await WaitUntilAsync(() => vm.LitCardCount == 1, "1 位点亮后计数未在超时内变为 1");
            vm.Cards.Count(c => c.IsRunning).Should().Be(1, "计数必须与卡片实际状态一致");

            // Byte0=0x03 → 再点亮 SI_B
            var two = new byte[64];
            two[0] = 0x03;
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(two)));
            await WaitUntilAsync(() => vm.LitCardCount == 2, "2 位点亮后计数未在超时内变为 2");

            // 同一状态重复上报 → 计数幂等
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(two)));
            await Task.Delay(200);
            vm.LitCardCount.Should().Be(2, "同一状态重复上报不得重复计数");

            // 全 0 帧 → 全部熄灭
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(new byte[64])));
            await WaitUntilAsync(() => vm.LitCardCount == 0, "全 0 帧后计数未在超时内归零");

            // 断链 → 计数归零
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(two)));
            await WaitUntilAsync(() => vm.LitCardCount == 2, "断链前重新点亮失败");
            await DispatcherHelper.InvokeAsync(() => observer!.OnChannelStatusChanged(
                this, new ChannelStatusInfo(0, ChannelConnectionState.Disconnected)));
            await WaitUntilAsync(() => vm.LitCardCount == 0, "断链后计数未在超时内归零");

            // 导航离开 → 计数归零
            await DispatcherHelper.InvokeAsync(() => observer!.OnMessageReceived(this, NewRxFrame(two)));
            await WaitUntilAsync(() => vm.LitCardCount == 2, "导航离开前重新点亮失败");
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(CreateContext()));
            vm.LitCardCount.Should().Be(0, "导航离开须把点亮计数归零");
        }

        // ──────────── 在途配置加载取消（P1-2 回归守卫） ────────────

        /// <summary>
        /// P1-2 回归：导航离开必须把 VM 的取消令牌传给配置加载并取消之——
        /// 续体以取消结束，既不写入卡片状态（AGENTS §11.3），也不注册观察者（P0-12）。
        /// 用可挂起的加载替身确定性地证明"令牌确实传到了加载器"，不依赖文件读取耗时。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_NavigateAway_CancelsInFlightConfigLoad()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            // 挂起的加载：令牌取消时该任务以取消结束，模拟"读文件被取消"
            var loadGate = new TaskCompletionSource<ConfigLoadResult<InputFrameConfig>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            bool loaderCalled = false;
            var tokenSeen = CancellationToken.None;
            var loaderMock = new Mock<IJsonConfigLoader>(MockBehavior.Loose);
            loaderMock
                .Setup(l => l.LoadAsync<InputFrameConfig>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, CancellationToken>((_, ct) =>
                {
                    loaderCalled = true;
                    tokenSeen = ct;
                    ct.Register(() => loadGate.TrySetCanceled(ct));
                    return loadGate.Task;
                });

            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, loaderMock.Object);
            var ctx = CreateContext();

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            loaderCalled.Should().BeTrue("OnNavigatedTo 必须同步进入配置加载");
            tokenSeen.CanBeCanceled.Should().BeTrue("加载必须收到可取消令牌（P1-2）");

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(ctx));
            tokenSeen.IsCancellationRequested.Should().BeTrue("导航离开必须取消在途配置加载（P1-2 / §11.3）");

            // 排空 Dispatcher 队列：取消续体（async void 边界内的 catch）先于本次空操作执行完毕
            await DispatcherHelper.InvokeAsync(() => { });

            vm.Cards.Should().BeEmpty("已取消的加载不得写入卡片状态（AGENTS §11.3）");
            observer.Should().BeNull("已取消的加载不得注册观察者（P0-12）");
        }

        // ──────────── 右键菜单重载外部配置（AGENTS 12.4：新公开方法正/反用例） ────────────

        /// <summary>
        /// 正向：以有效的共享夹具配置重载——按外部文件来源重建全部卡片，且不重复注册观察者。
        /// 断言以"来源日志含外部文件路径"区分外部命中与内嵌回退（两者信号数相同）。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_ReloadFromValidFile_RebuildsCardsFromFile()
        {
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var (canMock, attachCount) = CreateCanMock();
            var vm = new InputDataViewModel(logMock.Object, canMock.Object, CreateFixtureLoader());

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "默认配置未在超时内加载完成");
            await WaitUntilAsync(() => attachCount.Value >= 1, "观察者未在超时内注册");

            var reload = await DispatcherHelper.InvokeAsync(() => vm.ReloadConfigurationAsync(FixtureConfigPath));
            await reload;

            vm.Cards.Should().HaveCount(SignalCount, "重载须按外部文件重建全部卡片");
            attachCount.Value.Should().Be(1, "重载不得重复注册 CAN 观察者");
            logMock.Verify(
                l => l.Info(
                    It.Is<string>(s => s.IndexOf(FixtureConfigPath, StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "重载的来源必须是被选定的外部文件");
        }

        /// <summary>
        /// 反向：选定的文件不存在——加载器回退内嵌资源，卡片仍按内嵌配置重建（回退语义沿用）。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_ReloadFromMissingFile_FallsBackToEmbedded()
        {
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var (canMock, _) = CreateCanMock();
            var vm = new InputDataViewModel(logMock.Object, canMock.Object, CreateFixtureLoader());

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "默认配置未在超时内加载完成");

            var missingPath = Path.Combine(Path.GetTempPath(), $"InputMissing_{Guid.NewGuid():N}.json");
            var reload = await DispatcherHelper.InvokeAsync(() => vm.ReloadConfigurationAsync(missingPath));
            await reload;

            vm.Cards.Should().HaveCount(SignalCount, "文件不可用须回退内嵌源并按内嵌配置重建卡片");
            logMock.Verify(
                l => l.Warn(
                    It.Is<string>(s => s.IndexOf("外部配置文件不可用", StringComparison.Ordinal) >= 0
                        && s.IndexOf(missingPath, StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "回退须伴随可追溯的告警（含被拒文件路径）");
        }

        /// <summary>反向：路径为空白——公开方法须显式拒绝（AGENTS 2.4）。</summary>
        [Fact]
        public async Task InputDataViewModel_ReloadWithBlankPath_ThrowsArgumentNullException()
        {
            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object,
                new Mock<ICanServiceManager>(MockBehavior.Loose).Object,
                CreateFixtureLoader());

            var act = async () => await vm.ReloadConfigurationAsync("   ");

            await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("filePath");
        }

        /// <summary>
        /// 回归守卫：重载在途时导航离开——在途重载被取消，续体不写卡片状态（AGENTS §3.4 / §11.3）。
        /// 用可挂起的加载替身确定性地证明"令牌确实传到了文件加载路径"。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_NavigateAwayDuringReload_CancelsReloadAndWritesNothing()
        {
            var loadGate = new TaskCompletionSource<ConfigLoadResult<InputFrameConfig>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var tokenSeen = CancellationToken.None;
            var loaderMock = new Mock<IJsonConfigLoader>(MockBehavior.Loose);
            loaderMock
                .Setup(l => l.LoadFromFileAsync<InputFrameConfig>(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, string, CancellationToken>((_, _, ct) =>
                {
                    tokenSeen = ct;
                    ct.Register(() => loadGate.TrySetCanceled(ct));
                    return loadGate.Task;
                });

            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object,
                new Mock<ICanServiceManager>(MockBehavior.Loose).Object, loaderMock.Object);
            var ctx = CreateContext();

            Task? reload = null;
            await DispatcherHelper.InvokeAsync(() => { reload = vm.ReloadConfigurationAsync("C:\\cfg.json"); });
            tokenSeen.CanBeCanceled.Should().BeTrue("重载必须收到可取消令牌（P1-2）");

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(ctx));
            tokenSeen.IsCancellationRequested.Should().BeTrue("导航离开必须取消在途重载（P1-2 / §11.3）");

            var act = async () => await reload!;
            await act.Should().ThrowAsync<OperationCanceledException>("取消必须向上传播，不得降级为加载失败");

            vm.Cards.Should().BeEmpty("已取消的重载不得写入卡片状态（AGENTS §11.3）");
        }
    }
}