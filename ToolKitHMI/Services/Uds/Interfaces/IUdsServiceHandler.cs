using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Interfaces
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

    /// <summary>
    /// UDS 服务执行上下文 — 封装一次诊断服务调用所需的全部参数。
    /// 适配策略模式中"上下文"角色，使各 Handler 不直接依赖 ViewModel 或 Session。
    /// </summary>
    public class UdsServiceContext
    {
        /// <summary>目标服务 SID</summary>
        public byte Sid { get; set; }

        /// <summary>子功能 ID（可选，用于 0x10, 0x11, 0x27 等）</summary>
        public byte? SubFunctionId { get; set; }

        /// <summary>数据标识符 DID（用于 0x22, 0x2E）</summary>
        public byte[]? DataIdentifier { get; set; }

        /// <summary>用户数据负载（用于 0x2E, 0x31 等）</summary>
        public byte[]? DataPayload { get; set; }

        /// <summary>是否抑制正响应（功能寻址模式）</summary>
        public bool SuppressPositiveResponse { get; set; }

        /// <summary>当前诊断会话类型</summary>
        public SessionType CurrentSession { get; set; }

        /// <summary>当前安全访问状态（已认证 = true）</summary>
        public bool IsAuthenticated { get; set; }

        /// <summary>OEM 类型（用于安全算法选择）</summary>
        public OemType Oem { get; set; }

        /// <summary>超时时间（毫秒）</summary>
        public int TimeoutMs { get; set; } = 3000;

        /// <summary>创建快照副本</summary>
        public UdsServiceContext Clone() => (UdsServiceContext)MemberwiseClone();
    }
}
