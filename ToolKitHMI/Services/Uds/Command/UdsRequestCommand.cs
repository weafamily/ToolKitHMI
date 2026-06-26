using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Command
{
    /// <summary>
    /// <b>命令模式 (Command Pattern)</b> — UDS 请求命令封装。
    /// 
    /// 将 UDS 请求封装为可撤销的命令对象，支持:
    ///   1. <see cref="ExecuteAsync"/> — 发送 UDS 请求
    ///   2. <see cref="UndoAsync"/>    — 撤销此请求（发送回滚请求）
    ///   3. <see cref="Description"/>  — 日志记录
    ///   4. <see cref="Timestamp"/>    — 执行时间戳
    ///
    /// 撤销机制:
    ///   - 0x2E (WriteDataByIdentifier): 读取原值 + 写入原值（需缓存原 DID 值）
    ///   - 0x31 (RoutineControl Start): 发送 Stop 例程
    ///   - 0x14 (ClearDiagnosticInfo): 不可撤销
    ///   - 0x10 (SessionControl): 回退到上一会话
    /// </summary>
    public class UdsRequestCommand : IUdsCommand
    {
        private readonly IUdsProtocolStack _stack;
        private readonly UdsServiceContext _context;
        private readonly UdsServiceContext? _rollbackContext;
        private UdsServiceResult? _lastResult;

        public string Description => $"[{Timestamp:HH:mm:ss}] {_context.Sid:X2}: {_stack.SessionInfo.CurrentSessionDisplay}";
        public DateTime Timestamp { get; private set; } = DateTime.Now;

        /// <summary>是否支持撤销（取决于服务类型）</summary>
        public bool CanUndo => _rollbackContext != null;

        /// <summary>
        /// 创建 UDS 请求命令。
        /// </summary>
        /// <param name="stack">协议栈引用（用于执行实际通信）</param>
        /// <param name="context">请求上下文</param>
        /// <param name="rollbackContext">撤销用的回滚上下文（可选）</param>
        public UdsRequestCommand(IUdsProtocolStack stack, UdsServiceContext context,
            UdsServiceContext? rollbackContext = null)
        {
            _stack = stack ?? throw new ArgumentNullException(nameof(stack));
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _rollbackContext = rollbackContext;
        }

        public async Task<UdsServiceResult> ExecuteAsync(CancellationToken ct = default)
        {
            Timestamp = DateTime.Now;
            Debug.WriteLine($"[UDS Command] 执行: {Description}");

            _lastResult = await _stack.ExecuteAsync(
                _context.Sid,
                _context.SubFunctionId,
                _context.DataIdentifier,
                _context.DataPayload,
                ct);

            return _lastResult;
        }

        public async Task<UdsServiceResult> UndoAsync(CancellationToken ct = default)
        {
            if (_rollbackContext == null)
                return UdsServiceResult.CreateValidationError("此命令不支持撤销");

            Debug.WriteLine($"[UDS Command] 撤销: {Description}");
            return await _stack.ExecuteAsync(
                _rollbackContext.Sid,
                _rollbackContext.SubFunctionId,
                _rollbackContext.DataIdentifier,
                _rollbackContext.DataPayload,
                ct);
        }

        /// <summary>获取上次执行结果</summary>
        public UdsServiceResult? LastResult => _lastResult;
    }
}
