using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Command
{
    /// <summary>
    /// <b>命令模式 (Command Pattern)</b> — 命令历史管理器。
    /// 
    /// 维护双栈结构:
    ///   <see cref="_historyStack"/>    — 已执行命令（Undo 时弹出）
    ///   <see cref="_redoStack"/>       — 已撤销命令（Redo 时弹出）
    ///
    /// 新命令执行后自动清空 Redo 栈（标准 undo/redo 语义）。
    /// 配合 Prism DelegateCommand 在 ViewModel 中使用。
    /// </summary>
    public class UdsCommandHistory : IUdsCommandHistory
    {
        private readonly Stack<IUdsCommand> _historyStack = new();
        private readonly Stack<IUdsCommand> _redoStack = new();
        private readonly object _lock = new(); // 修复 P2：线程安全保护
        private const int MaxHistory = 50; // 最大保留条数

        public bool CanUndo { get { lock (_lock) return _historyStack.Count > 0; } }
        public bool CanRedo { get { lock (_lock) return _redoStack.Count > 0; } }
        public int Count { get { lock (_lock) return _historyStack.Count; } }

        public void Push(IUdsCommand command)
        {
            lock (_lock)
            {
                _historyStack.Push(command);
                _redoStack.Clear(); // 新命令清空重做栈

                // 容量限制
                if (_historyStack.Count > MaxHistory)
                {
                    var temp = new Stack<IUdsCommand>();
                    for (int i = 0; i < MaxHistory && _historyStack.Count > 0; i++)
                        temp.Push(_historyStack.Pop());
                    _historyStack.Clear();
                    while (temp.Count > 0)
                        _historyStack.Push(temp.Pop());
                }
            }

            Debug.WriteLine($"[UDS History] 命令已记录 (共 {_historyStack.Count} 条)");
        }

        public async Task<UdsServiceResult> UndoLastAsync(CancellationToken ct = default)
        {
            IUdsCommand command;
            lock (_lock)
            {
                if (!CanUndo)
                    return UdsServiceResult.CreateValidationError("无可撤销的命令");

                command = _historyStack.Pop();
                _redoStack.Push(command);
            }

            Debug.WriteLine($"[UDS History] 撤销: {command.Description}");

            if (command.CanUndo)
                return await command.UndoAsync(ct);

            return UdsServiceResult.CreateValidationError($"命令 '{command.Description}' 不支持撤销");
        }

        public async Task<UdsServiceResult> RedoLastAsync(CancellationToken ct = default)
        {
            IUdsCommand command;
            lock (_lock)
            {
                if (!CanRedo)
                    return UdsServiceResult.CreateValidationError("无可重做的命令");

                command = _redoStack.Pop();
            }

            var result = await command.ExecuteAsync(ct);
            lock (_lock) { _historyStack.Push(command); }

            Debug.WriteLine($"[UDS History] 重做: {command.Description}");
            return result;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _historyStack.Clear();
                _redoStack.Clear();
            }
            Debug.WriteLine("[UDS History] 历史已清空");
        }
    }
}
