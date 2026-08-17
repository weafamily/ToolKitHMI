using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Xunit;

namespace ToolKitHMI.Tests.TestInfrastructure;

/// <summary>
/// 测试夹具:启动专门的 UI 线程运行 WPF Dispatcher 消息泵。
/// 仅创建 <see cref="Application"/> 实例是不够的 —— 主测试线程不会自动运行消息循环,
/// 导致 <see cref="Dispatcher.Invoke"/> 同步调用永久阻塞(死锁)。
/// 本夹具启动一个专用 STA 线程,调用 <see cref="Dispatcher.Run"/> 持续处理消息队列,
/// 所有需要 UI 线程的操作通过 <see cref="DispatcherHelper.InvokeAsync"/> 调度到该线程。
/// </summary>
public sealed class WpfApplicationFixture : IDisposable
{
    /// <summary>专用 UI 线程 Dispatcher(消息泵已启动)</summary>
    public Dispatcher Dispatcher { get; private set; } = null!;

    private Thread? _uiThread;
    private readonly ManualResetEventSlim _readyEvent = new();

    public WpfApplicationFixture()
    {
        if (Application.Current != null)
        {
            // 已有 Application(可能是另一个测试 host),复用其 Dispatcher
            Dispatcher = Application.Current.Dispatcher;
            WpfDispatcherFixtureDispatcherHolder.Dispatcher = Dispatcher;
            _readyEvent.Set();
            return;
        }

        // 启动专用 STA 线程运行 Dispatcher 消息泵
        // 使用 STA 而非 MTA,因为 WPF 控件(如 BatchObservableCollection 内部用到 CollectionView)
        // 要求 STA 线程上下文。
        _uiThread = new Thread(ThreadStart)
        {
            IsBackground = true,
            Name = "WpfTestUiThread"
        };
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.Start();

        // 等待 UI 线程就绪
        _readyEvent.Wait(TimeSpan.FromSeconds(10));
    }

    private void ThreadStart()
    {
        // 在 UI 线程创建 Application 实例(确保 Dispatcher.CurrentDispatcher 与 Application 关联)
        _ = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        // 获取当前线程 Dispatcher,保存到属性供测试使用
        // 注意:必须在调用 Run 之前获取,Run 之后会阻塞
        Dispatcher = Dispatcher.CurrentDispatcher;

        // 同步到全局 holder,让 DispatcherHelper 静态类可访问
        WpfDispatcherFixtureDispatcherHolder.Dispatcher = Dispatcher;

        // 通知主线程就绪
        _readyEvent.Set();

        // 启动消息泵(阻塞直到 Dispatcher.InvokeShutdown 被调用)
        Dispatcher.Run();
    }

    public void Dispose()
    {
        try
        {
            Dispatcher?.BeginInvokeShutdown(DispatcherPriority.Background);
            _uiThread?.Join(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 测试结束时的清理失败可忽略
        }
    }
}

/// <summary>
/// 集合夹具:所有需要 WPF Dispatcher 的测试共享同一个 UI 线程。
/// 用法:[CollectionDefinition("WpfDispatcher")] 标记集合名。
/// P0-12 修复:同集合托管 DataPageConfigFixture(大配置文件生成),保证 Dispatcher 生命周期
/// 与使用它的数据页测试完全对齐(避免跨并行集合共享 Dispatcher 被提前关闭导致挂起)。
/// </summary>
[CollectionDefinition("WpfDispatcher")]
public sealed class WpfDispatcherCollection : ICollectionFixture<WpfApplicationFixture>,
    ICollectionFixture<ToolKitHMI.Tests.ViewModels.DataPageConfigFixture> { }
