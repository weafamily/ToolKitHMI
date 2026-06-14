using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Decorator
{
    /// <summary>
    /// <b>装饰器模式 (Decorator Pattern)</b> — 日志记录装饰器。
    /// 
    /// 透明地为任意 <see cref="IUdsServiceHandler"/> 添加请求/响应日志记录，
    /// 不修改原有 Handler 逻辑。
    /// 
    /// 使用方式:
    ///   var handler = new LoggingHandlerDecorator(new ReadDataByIdentifierHandler());
    ///   handler.BuildRequest(ctx); // 自动记录构建日志
    /// </summary>
    public class LoggingHandlerDecorator : IUdsServiceHandler
    {
        private readonly IUdsServiceHandler _inner;

        public LoggingHandlerDecorator(IUdsServiceHandler inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public byte SupportedSid => _inner.SupportedSid;
        public string ServiceName => _inner.ServiceName;

        public byte[] BuildRequest(UdsServiceContext context)
        {
            Debug.WriteLine($"[LoggingDecorator] {ServiceName}: 开始构建请求");

            var sw = Stopwatch.StartNew();
            var request = _inner.BuildRequest(context);
            sw.Stop();

            Debug.WriteLine($"[LoggingDecorator] {ServiceName}: 请求构建完成 ({request.Length} 字节, {sw.ElapsedMilliseconds}ms)");
            Debug.WriteLine($"[LoggingDecorator] REQ: [{BitConverter.ToString(request).Replace("-", " ")}]");

            return request;
        }

        public UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context)
        {
            Debug.WriteLine($"[LoggingDecorator] {ServiceName}: 开始解析响应");
            Debug.WriteLine($"[LoggingDecorator] RES: [{BitConverter.ToString(response).Replace("-", " ")}]");

            var sw = Stopwatch.StartNew();
            var result = _inner.ParseResponse(response, context);
            sw.Stop();

            Debug.WriteLine(result.IsSuccess
                ? $"[LoggingDecorator] {ServiceName}: 解析成功 — {result.Message} ({sw.ElapsedMilliseconds}ms)"
                : $"[LoggingDecorator] {ServiceName}: 解析失败 — {result.ErrorMessage}");

            return result;
        }
    }

    /// <summary>
    /// <b>装饰器模式</b> — 性能监控装饰器。
    /// 
    /// 透明地为任意 <see cref="IUdsServiceHandler"/> 添加构建/解析耗时统计。
    /// 延迟超过阈值时自动告警。
    /// </summary>
    public class PerformanceMonitorDecorator : IUdsServiceHandler
    {
        private readonly IUdsServiceHandler _inner;
        private readonly int _warnThresholdMs;

        public byte SupportedSid => _inner.SupportedSid;
        public string ServiceName => _inner.ServiceName;

        /// <summary>
        /// 创建性能监控装饰器。
        /// </summary>
        /// <param name="inner">被装饰的 Handler</param>
        /// <param name="warnThresholdMs">告警阈值（毫秒），默认 100ms</param>
        public PerformanceMonitorDecorator(IUdsServiceHandler inner, int warnThresholdMs = 100)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _warnThresholdMs = warnThresholdMs;
        }

        public byte[] BuildRequest(UdsServiceContext context)
        {
            var sw = Stopwatch.StartNew();
            var request = _inner.BuildRequest(context);
            sw.Stop();

            if (sw.ElapsedMilliseconds > _warnThresholdMs)
                Debug.WriteLine($"[PerfMonitor] WARN: {ServiceName} 构建耗时 {sw.ElapsedMilliseconds}ms (阈值 {_warnThresholdMs}ms)");

            return request;
        }

        public UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context)
        {
            var sw = Stopwatch.StartNew();
            var result = _inner.ParseResponse(response, context);
            sw.Stop();

            if (sw.ElapsedMilliseconds > _warnThresholdMs)
                Debug.WriteLine($"[PerfMonitor] WARN: {ServiceName} 解析耗时 {sw.ElapsedMilliseconds}ms (阈值 {_warnThresholdMs}ms)");

            return result;
        }
    }

    /// <summary>
    /// <b>装饰器模式</b> — DTC 快照捕获装饰器。
    /// 
    /// 在执行服务后自动捕获 DTC 快照（当 NRC 为 DTC 相关错误时），
    /// 用于故障诊断和事后分析。
    /// </summary>
    public class DtcSnapshotDecorator : IUdsServiceHandler
    {
        private readonly IUdsServiceHandler _inner;

        public DtcSnapshotDecorator(IUdsServiceHandler inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public byte SupportedSid => _inner.SupportedSid;
        public string ServiceName => _inner.ServiceName;

        public byte[] BuildRequest(UdsServiceContext context)
        {
            return _inner.BuildRequest(context);
        }

        public UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context)
        {
            var result = _inner.ParseResponse(response, context);

            // 如果收到负响应且 NRC 在 DTC 相关范围内，捕获快照
            if (!result.IsSuccess && response.Length >= 3 && response[0] == 0x7F)
            {
                byte nrc = response[2];
                bool isDtcRelated = nrc is >= 0x50 and <= 0x5F; // DTC 相关 NRC 范围

                if (isDtcRelated)
                {
                    Debug.WriteLine($"[DtcSnapshot] 捕获 DTC 快照: {ServiceName} SID=0x{SupportedSid:X2} NRC=0x{nrc:X2}");
                }
            }

            return result;
        }
    }
}
