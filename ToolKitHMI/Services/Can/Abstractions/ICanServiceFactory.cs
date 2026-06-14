using System;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 服务工厂接口（工厂模式）。
    /// 根据硬件类型创建或获取缓存的 ICanService 实例。
    /// </summary>
    public interface ICanServiceFactory : IDisposable
    {
        /// <summary>
        /// 获取或创建指定硬件类型的 CAN 服务实例。
        /// 同一硬件类型仅创建一次，后续返回缓存实例。
        /// </summary>
        /// <param name="hardwareType">硬件类型</param>
        /// <returns>CAN 服务实例</returns>
        /// <exception cref="ArgumentException">不支持的硬件类型</exception>
        ICanService GetOrCreate(CanHardwareType hardwareType);

        /// <summary>
        /// 注册自定义硬件类型和服务实现的映射。
        /// 允许外部扩展新的硬件支持。
        /// </summary>
        void Register<TServiceImpl>(CanHardwareType hardwareType)
            where TServiceImpl : ICanService, new();

        /// <summary>
        /// 尝试获取已注册的硬件类型列表。
        /// </summary>
        CanHardwareType[] GetRegisteredTypes();
    }
}
