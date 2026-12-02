using System;
using System.Collections.Concurrent;
using Prism.Ioc;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging;

namespace Allinone.Services.Can.Factory
{
    /// <summary>
    /// CAN 服务工厂（工厂模式 + 实例缓存 + DI 集成）。
    /// 维护硬件类型到 ICanService 的注册映射与已创建实例缓存。
    /// 线程安全。
    ///
    /// <b>依赖倒置</b>：不在构造函数中硬编码具体硬件类型，
    /// 而是由组合根（App.xaml.cs）在容器配置阶段调用 Register 完成注册。
    /// 注册时传入服务类型，工厂通过 <see cref="IContainerProvider"/> 让容器
    /// 自动解析构造函数依赖（IConfiguration、ILogService 等），
    /// 避免在工厂内部用 <c>new</c> 绕过 DI 容器。
    /// </summary>
    public sealed class CanServiceFactory : ICanServiceFactory
    {
        private readonly ConcurrentDictionary<CanHardwareType, ICanService> _cache = new();
        private readonly ConcurrentDictionary<CanHardwareType, Func<ICanService>> _registrations = new();
        private readonly IContainerProvider _container;
        private readonly object _lock = new();
        private int _disposed;  // 0=未释放, 1=已释放（用 Interlocked 保证原子性与可见性）

        /// <summary>
        /// 构造时注入 Prism 容器。所有注册的硬件服务在首次创建时，
        /// 都通过 <paramref name="container"/> 解析，依赖会自动注入。
        /// </summary>
        /// <param name="container">Prism 容器（IUnityContainer 的封装）</param>
        public CanServiceFactory(IContainerProvider container)
        {
            _container = container ?? throw new ArgumentNullException(nameof(container));
        }

        /// <summary>
        /// 注册硬件类型与服务实现类型的映射。
        /// 首次创建实例时，工厂通过 DI 容器解析该类型（构造函数依赖会自动注入）。
        /// 推荐方式：组合根中注册 <c>factory.Register&lt;TosunCanService&gt;(CanHardwareType.TOSUN)</c>。
        /// </summary>
        public void Register<TServiceImpl>(CanHardwareType hardwareType)
            where TServiceImpl : ICanService
        {
            Register(hardwareType, typeof(TServiceImpl));
        }

        /// <summary>
        /// 注册硬件类型与服务实现类型的映射（非泛型版本）。
        /// 首次创建实例时，工厂通过 DI 容器解析该类型。
        /// </summary>
        public void Register(CanHardwareType hardwareType, Type serviceImplType)
        {
            if (serviceImplType == null) throw new ArgumentNullException(nameof(serviceImplType));
            if (!typeof(ICanService).IsAssignableFrom(serviceImplType))
                throw new ArgumentException($"{serviceImplType.Name} 必须实现 ICanService", nameof(serviceImplType));

            // lock 保护的是"失效缓存 + 注册新工厂"这个复合操作的原子性，
            // 而非单个字典操作（ConcurrentDictionary 自身线程安全）。
            // 无锁时并发 Register 同一 hardwareType 可能导致缓存与注册表不一致。
            lock (_lock)
            {
                InvalidateCacheFor(hardwareType);
                _registrations[hardwareType] = () => (ICanService)_container.Resolve(serviceImplType);
            }
        }

        /// <summary>
        /// 注册自定义工厂方法（适用于需要特殊构造参数或生命周期的场景）。
        /// 多数情况下推荐使用 <see cref="Register{TServiceImpl}(CanHardwareType)"/>，
        /// 让 DI 容器处理依赖注入。
        /// </summary>
        public void Register(CanHardwareType hardwareType, Func<ICanService> factoryMethod)
        {
            if (factoryMethod == null) throw new ArgumentNullException(nameof(factoryMethod));
            // 同上：保护"失效缓存 + 注册"复合操作原子性
            lock (_lock)
            {
                InvalidateCacheFor(hardwareType);
                _registrations[hardwareType] = factoryMethod;
            }
        }

        /// <summary>
        /// 获取或创建指定硬件类型的 CAN 服务实例。
        /// 首次调用时通过 DI 容器解析并缓存，后续返回缓存实例。
        /// </summary>
        public ICanService GetOrCreate(CanHardwareType hardwareType)
        {
            ThrowIfDisposed();
            return _cache.GetOrAdd(hardwareType, type =>
            {
                if (!_registrations.TryGetValue(type, out var factory))
                    throw new ArgumentException($"不支持的硬件类型: {type}（请先在组合根中调用 factory.Register 注册）");
                return factory();
            });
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
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var service in _cache.Values)
            {
                try { service.Dispose(); }
                catch (Exception ex)
                {
                    // 释放路径不外抛：致命异常仍向上传播（AGENTS §5.2），其余记日志（§5.2.1-1）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    LogService.DefaultInstance?.Debug($"[CAN Factory] 释放缓存服务失败: {ex.Message}");
                }
            }
            _cache.Clear();
            _registrations.Clear();
        }

        /// <summary>释放该硬件类型的缓存实例（重新注册前调用）</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
            Justification = "oldService 在 try 内显式释放；分析器无法跟踪异常路径。")]
        private void InvalidateCacheFor(CanHardwareType hardwareType)
        {
            if (_cache.TryRemove(hardwareType, out var oldService))
            {
                try { oldService.Dispose(); }
                catch (Exception ex)
                {
                    // 释放路径不外抛：致命异常仍向上传播（AGENTS §5.2），其余记日志（§5.2.1-1）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    LogService.DefaultInstance?.Debug($"[CAN Factory] 失效缓存释放服务失败: {ex.Message}");
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(CanServiceFactory));
        }
    }
}
