using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Interfaces
{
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

        /// <summary>OEM 类型（用于安全算法选择）</summary>
        public OemType Oem { get; set; }

        /// <summary>超时时间（毫秒）</summary>
        public int TimeoutMs { get; set; } = 3000;

        /// <summary>创建快照副本</summary>
        public UdsServiceContext Clone() => (UdsServiceContext)MemberwiseClone();
    }
}
