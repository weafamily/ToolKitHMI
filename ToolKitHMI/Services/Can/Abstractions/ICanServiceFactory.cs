using System;
using Prism.Ioc;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 服务工厂接口（工厂模式 + DI 集成）。
    /// 根据硬件类型创建或获取缓存的 ICanService 实例。
    /// 实现类应通过 Prism 容器（<see cref="IContainerProvider"/>）解析服务类型，
    /// 让构造函数依赖自动注入。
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
        /// 注册硬件类型与服务实现的映射。
        /// 实现类在首次创建实例时通过 DI 容器解析，自动注入构造函数依赖。
        /// </summary>
        void Register<TServiceImpl>(CanHardwareType hardwareType)
            where TServiceImpl : ICanService;

        /// <summary>
        /// 注册硬件类型与服务实现类型的映射（非泛型版本）。
        /// </summary>
        void Register(CanHardwareType hardwareType, Type serviceImplType);

        /// <summary>
        /// 注册自定义工厂方法（用于需要特殊构造逻辑的场景）。
        /// </summary>
        void Register(CanHardwareType hardwareType, Func<ICanService> factoryMethod);

        /// <summary>
        /// 尝试获取已注册的硬件类型列表。
        /// </summary>
        CanHardwareType[] GetRegisteredTypes();
    }
}
