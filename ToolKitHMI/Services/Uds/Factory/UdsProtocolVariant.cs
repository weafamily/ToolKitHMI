using System.Collections.Generic;
using System.Linq;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.Services.Uds.Factory
{
    /// <summary>
    /// 协议变体具体实现 — 封装特定变体下的处理工厂。
    /// 基于内部 <see cref="UdsServiceFactory"/> 创建 Handler，但限制 SID 白名单。
    /// </summary>
    internal class UdsProtocolVariant : IUdsProtocolVariant
    {
        private readonly IUdsServiceFactory _innerFactory;
        private readonly HashSet<byte> _supportedSids;

        public string VariantName { get; }
        public IReadOnlyList<byte> SupportedSids => _supportedSids.ToList().AsReadOnly();

        public UdsProtocolVariant(string name, byte[] supportedSids)
        {
            VariantName = name;
            _supportedSids = new HashSet<byte>(supportedSids);
            _innerFactory = new UdsServiceFactory();
        }

        public IUdsServiceHandler CreateHandler(byte sid)
        {
            if (!IsSidSupported(sid))
                throw new NotSupportedException(
                    $"协议变体 '{VariantName}' 不支持 SID 0x{sid:X2}");
            return _innerFactory.Create(sid);
        }

        public bool IsSidSupported(byte sid) => _supportedSids.Contains(sid);
    }
}
