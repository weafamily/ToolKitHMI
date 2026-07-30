using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using ToolKitHMI.Tests.TestInfrastructure;

namespace ToolKitHMI.Tests.TestInfrastructure;

/// <summary>
/// 在 UI 线程上执行测试代码,确保 DispatcherTimer、PropertyChanged、
/// CollectionChanged 在正确的线程上下文中触发。
/// 依赖 <see cref="WpfApplicationFixture"/> 启动的专用 UI 线程消息泵。
/// 用法:await DispatcherHelper.InvokeAsync(() => { /* 测试代码 */ });
/// </summary>
public static class DispatcherHelper
{
    /// <summary>获取 UI 线程 Dispatcher(来自 WpfApplicationFixture)</summary>
    public static Dispatcher Dispatcher => WpfDispatcherFixtureDispatcherHolder.Dispatcher;

    /// <summary>
    /// 在 UI 线程上异步执行指定操作并等待完成。
    /// 测试线程(非 UI 线程)通过 BeginInvoke 调度到 UI 线程,捕获异常回传给测试线程。
    /// </summary>
    public static Task InvokeAsync(Action action)
    {
        var dispatcher = Dispatcher;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                action();
                tcs.SetResult(true);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }), DispatcherPriority.Normal);

        return tcs.Task;
    }

    /// <summary>
    /// 在 UI 线程上异步执行指定函数并返回结果。
    /// </summary>
    public static Task<T> InvokeAsync<T>(Func<T> func)
    {
        var dispatcher = Dispatcher;
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }), DispatcherPriority.Normal);

        return tcs.Task;
    }
}

/// <summary>
/// 静态 Dispatcher 持有者:由 WpfApplicationFixture 在构造时设置,
/// 让 DispatcherHelper 无需实例即可访问。
/// </summary>
internal static class WpfDispatcherFixtureDispatcherHolder
{
    private static Dispatcher? _dispatcher;
    private static readonly object _lock = new();

    public static Dispatcher Dispatcher
    {
        get
        {
            lock (_lock)
            {
                if (_dispatcher == null)
                {
                    // 延迟初始化:首次访问时创建 WpfApplicationFixture
                    // 通过懒加载确保即使不通过集合夹具也能工作
                    var fixture = new WpfApplicationFixture();
                    _dispatcher = fixture.Dispatcher;
                }
                return _dispatcher;
            }
        }
        set
        {
            lock (_lock)
            {
                _dispatcher = value;
            }
        }
    }
}
