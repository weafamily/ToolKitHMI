using System.Collections.Generic;

namespace ToolKitHMI.Services.Uds.Interfaces
{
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
