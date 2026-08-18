using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Services.Uds.Interfaces
{
    /// <summary>
    /// <b>单例模式 (Singleton Pattern)</b> — UDS 诊断协议栈核心接口。
    /// 
    /// 作为所有设计模式的编排入口（门面模式 Facade），整合以下设计模式:
    ///   - 策略模式 (Strategy)       : 根据 SID 动态切换服务处理器
    ///   - 工厂模式 (Factory)        : 通过 IUdsServiceFactory 创建 Handler
    ///   - 命令模式 (Command)        : 封装请求为命令对象，支持撤销/重做
    ///   - 责任链模式 (Chain of Resp) : 预处理管道（参数→定时→会话→安全）
    ///   - 状态模式 (State)          : 会话状态机管理
    ///   - 观察者模式 (Observer)     : Prism EventAggregator 发布事件
    ///   - 建造者模式 (Builder)      : ISO-TP 帧构造器
    ///   - 适配器模式 (Adapter)      : ICanControllerAdapter 适配 CAN 驱动
    ///   - 模板方法模式 (Template)   : UdsServiceHandlerBase 定义处理骨架
    ///   - 装饰器模式 (Decorator)    : 日志/性能监控/DTC 捕获透明扩展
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

    #region 结果模型

    /// <summary>UDS 服务执行结果</summary>
    public class UdsServiceResult
    {
        public bool Success { get; init; }
        public byte[] RequestData { get; set; } = Array.Empty<byte>();
        public byte[] ResponseData { get; set; } = Array.Empty<byte>();
        public byte Sid { get; init; }
        public byte? NrcCode { get; set; }
        public string? Message { get; init; }
        public string? ValidationError { get; init; }
        public string? TransportError { get; init; }
        public long ElapsedMs { get; set; }
        public IReadOnlyList<IsoTpFrameLog> FrameLogs { get; set; } = Array.Empty<IsoTpFrameLog>();

        public bool IsSuccess => Success;
        public string NrcDescription => NrcCode.HasValue
            ? UdsResponse.GetNrcDescriptionStatic(NrcCode.Value) : string.Empty;
        public string ErrorMessage => ValidationError ?? TransportError ?? NrcDescription;

        /// <summary>
        /// 是否为 NRC 0x78 (requestCorrectlyReceivedResponsePending)。
        /// ISO 14229-1 要求测试仪在 P2* 时间内继续等待,不应触发超时。
        /// 协议栈层据此判断是否需要重置 P2* 定时器。
        /// </summary>
        public bool IsResponsePending => NrcCode.HasValue && NrcCode.Value == 0x78;

        /// <summary>
        /// 该 NRC 是否未在 ISO 14229-1:2020 Annex A.1 为本服务定义的范围内。
        /// 由 UdsServiceHandlerBase.BuildNrcResult 设置, true 表示 ECU 返回了非预期的 NRC。
        /// </summary>
        public bool IsNrcNonCompliant { get; init; }

        public static UdsServiceResult SuccessResult(byte sid, string message, string dataHex)
        {
            var result = new UdsServiceResult { Success = true, Sid = sid, Message = message };
            if (!string.IsNullOrEmpty(dataHex))
            {
                // P1-24：复用 UdsMessageFormatter.HexDisplayToBytes（防御性解析）——
                // 原 byte.Parse 遇非法十六进制片段抛 FormatException（潜伏崩溃点）；
                // 现统一契约：全合法 → 字节数组；含非法片段/空 → 空数组，绝不抛异常。
                // 连字符分隔符（BitConverter 风格）先归一化为空格。
                result.ResponseData = UdsMessageFormatter.HexDisplayToBytes(dataHex.Replace('-', ' '));
            }
            return result;
        }

        public static UdsServiceResult NrcError(byte sid, byte nrc)
            => new() { Success = false, Sid = sid, NrcCode = nrc };

        public static UdsServiceResult CreateValidationError(string error, byte sid = 0)
            => new() { Success = false, ValidationError = error, Sid = sid };

        public UdsLogEntry ToLogEntry(string serviceName)
        {
            var dataHex = BitConverter.ToString(RequestData).Replace("-", " ");
            var respHex = ResponseData.Length > 0
                ? BitConverter.ToString(ResponseData).Replace("-", " ") : string.Empty;

            return new UdsLogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                Direction = ">>>",
                Service = serviceName,
                RequestData = dataHex,
                ResponseData = respHex,
                ResponsePayload = respHex,
                Status = Success ? UdsResponseStatus.Positive
                        : NrcCode.HasValue ? UdsResponseStatus.Negative
                        : UdsResponseStatus.Fail,
                NrcCode = NrcCode,
                IsPositive = Success,
                FrameLogs = FrameLogs
            };
        }
    }

    /// <summary>协议栈错误信息</summary>
    public class UdsStackError : EventArgs
    {
        public string Message { get; init; } = string.Empty;
        public Exception? Exception { get; init; }
        public DateTime Timestamp { get; init; } = DateTime.Now;
    }

    #endregion
}
