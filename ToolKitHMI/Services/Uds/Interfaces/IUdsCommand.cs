using System.Threading;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.Uds.Interfaces
{
    /// <summary>
    /// <b>命令模式 (Command Pattern)</b> — UDS 请求命令接口。
    /// 
    /// 将 UDS 请求封装为命令对象，支持:
    ///   1. 撤销/重做（Undo/Redo）
    ///   2. 请求队列管理（批量诊断任务）
    ///   3. 日志记录
    ///   4. 配合 Prism 的 DelegateCommand 在 ViewModel 中使用
    /// 
    /// 典型生命周期:
    ///   command.ExecuteAsync() → 成功 → history.Push(command)
    ///   用户撤销          → history.Undo()   → command.UndoAsync()
    /// </summary>
    public interface IUdsCommand
    {
        /// <summary>命令描述（用于日志和 UI 展示）</summary>
        string Description { get; }

        /// <summary>命令执行时间戳</summary>
        System.DateTime Timestamp { get; }

        /// <summary>执行 UDS 诊断请求</summary>
        Task<UdsServiceResult> ExecuteAsync(CancellationToken ct = default);

        /// <summary>撤销此命令（发送回滚请求）</summary>
        Task<UdsServiceResult> UndoAsync(CancellationToken ct = default);

        /// <summary>此命令是否支持撤销</summary>
        bool CanUndo { get; }
    }

    /// <summary>
    /// 命令历史管理器 — 维护执行历史和撤销/重做栈。
    /// </summary>
    public interface IUdsCommandHistory
    {
        /// <summary>压入一条已执行的命令</summary>
        void Push(IUdsCommand command);

        /// <summary>撤销最近一条命令</summary>
        Task<UdsServiceResult> UndoLastAsync(CancellationToken ct = default);

        /// <summary>重做最近一条已撤销的命令</summary>
        Task<UdsServiceResult> RedoLastAsync(CancellationToken ct = default);

        /// <summary>清空历史记录</summary>
        void Clear();

        /// <summary>当前是否有可撤销命令</summary>
        bool CanUndo { get; }

        /// <summary>当前是否有可重做命令</summary>
        bool CanRedo { get; }

        /// <summary>历史记录总数</summary>
        int Count { get; }
    }
}
