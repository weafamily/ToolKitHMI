using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// <b>单例模式 (Singleton Pattern)</b> — UDS 诊断协议栈核心接口。
    /// 
    /// 作为协议栈的编排入口（门面模式 Facade），整合以下**经代码核实为真**的设计模式:
    ///   - 策略模式 (Strategy)       : 根据 SID 动态切换服务处理器
    ///   - 工厂模式 (Factory)        : 通过 IUdsServiceFactory 创建 Handler
    ///   - 责任链模式 (Chain of Resp) : 预处理管道（参数 → 定时 → 会话，共 3 个处理器）
    ///   - 会话状态机 (State Machine) : 会话/安全状态集中管理（enum SessionType + lock 驱动，
    ///                                 非 GoF State——无状态对象多态）
    ///   - 观察者模式 (Observer)     : DiagnosticEvent / SessionChanged / StackError 事件回调
    ///   - 适配器模式 (Adapter)      : ICanControllerAdapter 适配 CAN 驱动
    ///   - 模板方法模式 (Template)   : UdsServiceHandlerBase 定义处理骨架
    ///
    /// 已移除的设计模式（2026-08 死代码治理，详见 docs/uds/UDS_PROTOCOL_STACK_ARCHITECTURE.md §12.1）:
    /// 命令模式（Command/ 目录，无撤销/重做）、建造者模式（Builder/IsoTpFrameBuilder，
    /// 组帧已由 UdsTransportLayer 统一负责）、装饰器模式（Decorator/，Handler 无包装层）。
    /// 新增模式宣称前必须已有接入调用链的代码，禁止"声明但未接入"（AGENTS §11.2）。
    ///
    /// 生命周期: 通过 Prism 容器注册为 Singleton，全应用唯一实例。
    /// </summary>
    public interface IUdsProtocolStack : IDisposable
    {
        #region 生命周期

        Task<bool> OpenAsync(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false, uint functionCanId = 0x7DF, CancellationToken ct = default);
        Task CloseAsync(CancellationToken ct = default);

        /// <summary>
        /// 热更新协议栈 CAN ID（物理寻址收发 + 功能寻址）。
        /// 仅更新内部 ID 字段，不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 未打开时不执行任何操作。
        /// </summary>
        void UpdateAddresses(uint txId, uint rxId, uint functionCanId);

        bool IsOpen { get; }

        /// <summary>设置 S3 会话超时时间（ISO 14229-1 默认 5 秒）</summary>
        void SetS3Timeout(TimeSpan timeout);

        #endregion

        #region 会话管理

        UdsSessionInfo SessionInfo { get; }
        /// <summary>切换到指定诊断会话（发送 10 xx 会话控制请求）。</summary>
        Task<UdsServiceResult> ChangeSessionAsync(SessionType session, CancellationToken ct = default);
        /// <summary>
        /// 执行安全访问 Seed→Key 握手流程。
        /// </summary>
        /// <param name="level">安全访问等级（RequestSeed 奇数 / SendKey 偶数）</param>
        /// <param name="oem">OEM 算法类型</param>
        /// <param name="ct">取消令牌</param>
        Task<UdsServiceResult> RequestSecurityAccessAsync(
            SecurityAccessLevelType level, OemType oem, CancellationToken ct = default);

        #endregion

        #region 诊断服务执行

        /// <summary>执行一条 UDS 诊断服务（完整参数形式）</summary>
        Task<UdsServiceResult> ExecuteAsync(
            byte sid, byte? subFunction = null, byte[]? dataIdentifier = null,
            byte[]? dataPayload = null, CancellationToken ct = default,
            bool suppressDiagnosticEvent = false);

        /// <summary>
        /// 执行一条 UDS 诊断服务（允许控制传输层是否重发）。
        /// 用于安全访问 RequestSeed 等不可重发的握手步骤：<paramref name="allowRetry"/> = false
        /// 时传输层仅发送一次、超时即放弃，避免重复请求干扰 ECU 安全状态机。
        /// 其余语义同 <see cref="ExecuteAsync(byte, byte?, byte[]?, byte[]?, CancellationToken, bool)"/>。
        /// </summary>
        Task<UdsServiceResult> ExecuteAsync(
            byte sid, byte? subFunction, byte[]? dataIdentifier, byte[]? dataPayload,
            CancellationToken ct, bool suppressDiagnosticEvent, bool allowRetry);

        /// <summary>执行原始 UDS 请求（跳过验证，用于底层调试）</summary>
        Task<UdsServiceResult> ExecuteRawAsync(byte[] requestData, byte expectedSid, CancellationToken ct = default);

        #endregion

        #region Tester Present

        Task StartTesterPresentAsync(TimeSpan interval, CancellationToken ct = default);
        Task StopTesterPresentAsync();
        bool IsTesterPresentRunning { get; }

        #endregion

        #region 功能寻址

        bool IsFunctionalAddressing { get; set; }

        #endregion

        #region 事件

        event EventHandler<UdsLogEntry>? DiagnosticEvent;
        event EventHandler<UdsSessionInfo>? SessionChanged;
        event EventHandler<UdsStackError>? StackError;

        #endregion
    }
}
