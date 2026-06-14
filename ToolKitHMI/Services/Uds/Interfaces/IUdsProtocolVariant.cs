using System.Collections.Generic;

namespace ToolKitHMI.Services.Uds.Interfaces
{
    /// <summary>
    /// <b>抽象工厂模式 (Abstract Factory Pattern)</b> — UDS 协议变体族接口。
    /// 
    /// 管理不同 ISO 14229-1 子集（如基础子集、增强子集、OEM 自定义扩展）的完整服务族。
    /// 切换协议版本时，整套服务处理器实现可统一替换。
    /// 
    /// 典型场景:
    ///   - ISO 14229-1 基础子集: 仅支持 0x10, 0x11, 0x22, 0x27, 0x3E 等基本服务
    ///   - OEM 增强子集: 额外支持 0x31, 0x2F, 0x28 等高级服务
    ///   - 自定义扩展子集: 支持 OEM 私有 SID
    /// 
    /// 使用方式:
    ///   var variant = factory.CreateVariant("ISO14229-Base");
    ///   var handler = variant.CreateHandler(0x10); // 获取该变体下的 0x10 处理器
    /// </summary>
    public interface IUdsProtocolVariant
    {
        /// <summary>协议变体唯一标识（如 "ISO14229-Base", "ISO14229-Enhanced", "OEM-Avatr"）</summary>
        string VariantName { get; }

        /// <summary>该变体支持的 SID 列表</summary>
        IReadOnlyList<byte> SupportedSids { get; }

        /// <summary>是否为指定 SID 创建服务处理器（策略）</summary>
        IUdsServiceHandler CreateHandler(byte sid);

        /// <summary>该变体是否支持指定 SID</summary>
        bool IsSidSupported(byte sid);
    }

    /// <summary>
    /// <b>抽象工厂</b> — 协议变体工厂接口，负责创建完整的协议变体实例。
    /// 每个变体内部包含一套完整的服务处理器族。
    /// </summary>
    public interface IUdsProtocolVariantFactory
    {
        /// <summary>获取所有可用的协议变体</summary>
        IReadOnlyList<IUdsProtocolVariant> GetAllVariants();

        /// <summary>根据名称获取指定协议变体</summary>
        IUdsProtocolVariant GetVariant(string variantName);
    }
}
