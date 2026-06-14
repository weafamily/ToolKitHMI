using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Hardware;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Factory
{
    /// <summary>
    /// CAN 服务工厂（工厂模式 + 实例缓存）。
    /// 维护硬件类型到 ICanService 的注册映射与已创建实例缓存。
    /// 线程安全。
    /// 
    /// <b>依赖倒置</b>：不在构造函数中硬编码具体硬件类型，
    /// 而是由组合根（App.xaml.cs）在容器配置阶段调用 Register 完成注册。
    /// </summary>
    public sealed class CanServiceFactory : ICanServiceFactory
    {
        private readonly ConcurrentDictionary<CanHardwareType, ICanService> _cache = new();
        private readonly ConcurrentDictionary<CanHardwareType, Func<ICanService>> _registrations = new();
        private readonly object _lock = new();
        private bool _disposed;

        /// <summary>
        /// 无参构造。注册映射由外部容器配置阶段负责。
        /// 如需内置默认值，可调用 <c>RegisterDefaults()</c>。
        /// </summary>
        public CanServiceFactory() { }

        /// <summary>注册默认内置硬件类型（Kvaser + TOSUN）。</summary>
        public void RegisterDefaults()
        {
            Register<KvaserCanService>(CanHardwareType.KVASER);
            Register<TosunCanService>(CanHardwareType.TOSUN);
        }

        /// <summary>
        /// 注册硬件类型与服务实现的映射（无参构造函数版本）。
        /// 若该类型已有缓存实例，会先释放旧实例再注册新映射。
        /// </summary>
        public void Register<TServiceImpl>(CanHardwareType hardwareType)
            where TServiceImpl : ICanService, new()
        {
            lock (_lock)
            {
                if (_cache.TryRemove(hardwareType, out var oldService))
                {
                    try { oldService.Dispose(); } catch { }
                }
                _registrations[hardwareType] = () => new TServiceImpl();
            }
        }

        /// <summary>
        /// 注册自定义工厂方法（适用于构造函数需要参数的场景）。
        /// 推荐方式：在 App.xaml.cs 组合根中通过 DI 容器解析委托注册。
        /// </summary>
        public void Register(CanHardwareType hardwareType, Func<ICanService> factoryMethod)
        {
            if (factoryMethod == null) throw new ArgumentNullException(nameof(factoryMethod));
            lock (_lock)
            {
                if (_cache.TryRemove(hardwareType, out var oldService))
                {
                    try { oldService.Dispose(); } catch { }
                }
                _registrations[hardwareType] = factoryMethod;
            }
        }

        /// <summary>
        /// 获取或创建指定硬件类型的 CAN 服务实例。
        /// 首次调用时创建并缓存，后续返回缓存实例。
        /// </summary>
        public ICanService GetOrCreate(CanHardwareType hardwareType)
        {
            ThrowIfDisposed();
            return _cache.GetOrAdd(hardwareType, type =>
            {
                if (!_registrations.TryGetValue(type, out var factory))
                    throw new ArgumentException($"不支持的硬件类型: {type}");
                return factory();
            });
        }

        /// <summary>
        /// 根据硬件类型名称获取或创建实例。
        /// </summary>
        public ICanService GetOrCreate(string hardwareTypeName)
        {
            if (Enum.TryParse<CanHardwareType>(hardwareTypeName, true, out var type))
                return GetOrCreate(type);
            throw new ArgumentException($"无效的硬件类型名称: {hardwareTypeName}");
        }

        /// <summary>
        /// 尝试直接创建新实例（不走缓存）。
        /// 用于需要独立隔离实例的场景（如多设备测试）。
        /// </summary>
        public ICanService CreateNew(CanHardwareType hardwareType)
        {
            if (!_registrations.TryGetValue(hardwareType, out var factory))
                throw new ArgumentException($"不支持的硬件类型: {hardwareType}");
            return factory();
        }

        public CanHardwareType[] GetRegisteredTypes()
        {
            var keys = _registrations.Keys;
            var result = new CanHardwareType[keys.Count];
            keys.CopyTo(result, 0);
            return result;
        }

        /// <summary>清空缓存并释放所有服务实例。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var service in _cache.Values)
            {
                try { service.Dispose(); } catch { }
            }
            _cache.Clear();
            _registrations.Clear();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CanServiceFactory));
        }
    }
}
