using System.Collections.Generic;
using System.Linq;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.Services.Uds.Factory
{
    /// <summary>
    /// <b>抽象工厂模式 (Abstract Factory Pattern)</b> — UDS 协议变体工厂。
    /// 
    /// 管理不同 ISO 14229-1 子集的完整服务族。
    /// 切换协议版本时，整套服务处理器实现可统一替换。
    /// 
    /// 预定义变体:
    ///   - "ISO14229-Base"     : 基础服务（0x10, 0x11, 0x22, 0x27, 0x3E）
    ///   - "ISO14229-Enhanced" : 增强服务（基础 + 0x2E, 0x2F, 0x31, 0x14, 0x19）
    ///   - "ISO14229-Full"     : 全量服务（全部 13 个 SID）
    /// </summary>
    public class UdsProtocolVariantFactory : IUdsProtocolVariantFactory
    {
        private readonly Dictionary<string, IUdsProtocolVariant> _variants = new();

        public UdsProtocolVariantFactory()
        {
            RegisterVariant("ISO14229-Base", new byte[] { 0x10, 0x11, 0x22, 0x27, 0x3E });
            RegisterVariant("ISO14229-Enhanced", new byte[] { 0x10, 0x11, 0x22, 0x27, 0x3E, 0x2E, 0x2F, 0x31, 0x14, 0x19 });
            RegisterVariant("ISO14229-Full", new byte[] { 0x10, 0x11, 0x22, 0x27, 0x2E, 0x2F, 0x31, 0x3E, 0x14, 0x19, 0x28, 0x85, 0x23 });
        }

        public IReadOnlyList<IUdsProtocolVariant> GetAllVariants() => _variants.Values.ToList().AsReadOnly();

        public IUdsProtocolVariant GetVariant(string variantName)
        {
            if (_variants.TryGetValue(variantName, out var variant))
                return variant;
            throw new KeyNotFoundException($"未找到协议变体: {variantName}");
        }

        public void RegisterVariant(string name, byte[] supportedSids)
        {
            _variants[name] = new UdsProtocolVariant(name, supportedSids);
        }
    }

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
