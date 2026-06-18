using System;
using System.Collections.Generic;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.Services.Uds.Factory
{
    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — UDS 服务处理器工厂。
    /// 
    /// 根据 SID 创建对应的策略实例，结合 Prism DI 容器注册实现解耦。
    /// 通过字典映射 SID → Handler 类型，避免 switch/if-else 硬编码。
    /// 
    /// 使用方式（配合 Prism）:
    ///   container.RegisterSingleton&lt;IUdsServiceFactory, UdsServiceFactory&gt;();
    ///   var factory = container.Resolve&lt;IUdsServiceFactory&gt;();
    ///   var handler = factory.Create(0x22); // 获取 ReadDataByIdentifierHandler
    /// </summary>
    public class UdsServiceFactory : IUdsServiceFactory
    {
        private readonly IServiceProvider? _serviceProvider;

        /// <summary>SID → Handler 类型映射表（支持运行时注册新 SID）</summary>
        private static readonly Dictionary<byte, Type> HandlerRegistry = new()
        {
            [0x10] = typeof(SessionControlHandler),
            [0x11] = typeof(EcuResetHandler),
            [0x22] = typeof(ReadDataByIdentifierHandler),
            [0x27] = typeof(SecurityAccessHandler),
            [0x2E] = typeof(WriteDataByIdentifierHandler),
            [0x2F] = typeof(InputOutputControlHandler),
            [0x31] = typeof(RoutineControlHandler),
            [0x3E] = typeof(TesterPresentHandler),
            [0x14] = typeof(ClearDiagnosticInfoHandler),
            [0x19] = typeof(ReadDtcInfoHandler),
            [0x28] = typeof(CommunicationControlHandler),
            [0x85] = typeof(ControlDtcSettingHandler),
            [0x23] = typeof(ReadMemoryAddressHandler),
        };

        /// <summary>无参构造（向后兼容测试场景）</summary>
        public UdsServiceFactory() : this(null) { }

        /// <summary>注入构造（生产环境使用，通过 DI 容器解析 Handler）</summary>
        public UdsServiceFactory(IServiceProvider? serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        public IUdsServiceHandler Create(byte sid)
        {
            if (!HandlerRegistry.TryGetValue(sid, out var handlerType))
                throw new NotSupportedException($"不支持的 SID: 0x{sid:X2}。请检查是否已注册 Handler。");

            // 修复 P3：优先通过 DI 容器解析，支持 Handler 注入依赖；失败时回退到 Activator
            if (_serviceProvider != null)
            {
                var handler = _serviceProvider.GetService(handlerType);
                if (handler is IUdsServiceHandler h)
                    return h;
            }

            return (IUdsServiceHandler)Activator.CreateInstance(handlerType)!;
        }

        public bool IsSupported(byte sid) => HandlerRegistry.ContainsKey(sid);

        /// <summary>运行时注册新的 SID → Handler 映射（用于 OEM 扩展）</summary>
        public static void RegisterHandler(byte sid, Type handlerType)
        {
            if (!typeof(IUdsServiceHandler).IsAssignableFrom(handlerType))
                throw new ArgumentException($"类型 {handlerType.Name} 必须实现 IUdsServiceHandler", nameof(handlerType));

            HandlerRegistry[sid] = handlerType;
        }

        /// <summary>获取所有已注册的 SID 列表</summary>
        public static IReadOnlyCollection<byte> RegisteredSids => HandlerRegistry.Keys;
    }
}
