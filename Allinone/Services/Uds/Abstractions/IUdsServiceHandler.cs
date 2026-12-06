using System.Threading;
using System.Threading.Tasks;
using Allinone.Models.Uds;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// <b>策略模式 (Strategy Pattern)</b> — UDS 服务处理器接口。
    /// 
    /// 每个 UDS SID（0x10, 0x22, 0x2E 等）对应一个独立的 <see cref="IUdsServiceHandler"/> 实现，
    /// 通过 <see cref="UdsServiceFactory"/> 根据 SID 动态创建策略实例，避免大量 if/else 分支。
    /// 
    /// 设计意图:
    ///   1. 每个服务封装为独立策略类，职责单一
    ///   2. 通过工厂上下文动态切换，运行时根据 SID 选择处理器
    ///   3. 新增 UDS 服务只需实现此接口并注册即可，符合开闭原则
    /// </summary>
    public interface IUdsServiceHandler
    {
        /// <summary>本处理器对应的 UDS 服务 SID（如 0x10, 0x22）</summary>
        byte SupportedSid { get; }

        /// <summary>服务的可读名称（用于日志/调试）</summary>
        string ServiceName { get; }

        /// <summary>
        /// 校验请求参数是否符合 ISO 14229-1 定义的服务请求格式。
        /// 返回 null 表示通过；返回非空文案表示拒绝发送，文案用于 UI 诊断日志。
        /// </summary>
        /// <param name="context">服务上下文（含子功能、DID、数据负载等）</param>
        string? ValidateRequest(UdsServiceContext context);

        /// <summary>构建 UDS 请求帧（不含传输层头部）</summary>
        /// <param name="context">服务上下文（含子功能、DID、数据负载等）</param>
        /// <returns>构建好的请求字节数组</returns>
        byte[] BuildRequest(UdsServiceContext context);

        /// <summary>解析 UDS 响应帧</summary>
        /// <param name="response">ECU 响应数据（不含传输层头部）</param>
        /// <param name="context">服务上下文</param>
        /// <returns>解析结果</returns>
        UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context);
    }
}
