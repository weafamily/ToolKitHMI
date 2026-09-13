namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — UDS 服务处理器工厂接口。
    /// 
    /// 根据 UDS 服务 SID 创建对应的 <see cref="IUdsServiceHandler"/> 策略实现，
    /// 结合 Prism 依赖注入容器管理实例生命周期。
    /// 
    /// 扩展点:
    ///   - 可通过注册表动态添加新的 SID 映射，无需修改工厂代码
    ///   - 支持装饰器模式包装（参见 <see cref="Decorator"/> 命名空间）
    /// </summary>
    public interface IUdsServiceFactory
    {
        /// <summary>根据服务 SID 创建对应的处理器策略实例</summary>
        /// <param name="sid">UDS 服务 SID（如 0x10, 0x22）</param>
        /// <returns>对应的服务处理器；若 SID 不支持则抛出异常</returns>
        IUdsServiceHandler Create(byte sid);

        /// <summary>检查指定 SID 是否已注册处理器</summary>
        bool IsSupported(byte sid);
    }
}
