using System;
using System.Collections.Generic;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Services.Uds.Security
{
    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — 安全算法工厂接口。
    ///
    /// 负责按 OEM 类型创建/获取对应的安全算法实例。
    /// </summary>
    public interface ISecurityAlgorithmFactory
    {
        /// <summary>按 OEM 类型获取算法实例</summary>
        ISecurityAlgorithm Create(OemType oem);

        /// <summary>按算法名称获取算法实例</summary>
        ISecurityAlgorithm Create(string name);

        /// <summary>获取所有已注册的算法</summary>
        IReadOnlyList<ISecurityAlgorithm> GetAll();
    }

    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — 安全算法工厂实现。
    ///
    /// 通过预注册的算法字典按 OEM 类型/名称查找算法实例。
    /// 支持运行时动态注册新算法。
    /// </summary>
    public class SecurityAlgorithmFactory : ISecurityAlgorithmFactory
    {
        private readonly Dictionary<OemType, ISecurityAlgorithm> _byOem = new();
        private readonly Dictionary<string, ISecurityAlgorithm> _byName = new(StringComparer.OrdinalIgnoreCase);

        public SecurityAlgorithmFactory()
        {
            // 注册内置算法
            Register(new GeneralSecurityAlgorithm());
            Register(new AvatrSecurityAlgorithm());
            Register(new SupplierSecurityAlgorithm());
        }

        /// <summary>注册一个算法实例（可扩展点）</summary>
        public void Register(ISecurityAlgorithm algorithm)
        {
            if (algorithm == null) throw new ArgumentNullException(nameof(algorithm));
            _byOem[algorithm.Oem] = algorithm;
            _byName[algorithm.Name] = algorithm;
        }

        public ISecurityAlgorithm Create(OemType oem)
        {
            if (_byOem.TryGetValue(oem, out var alg))
                return alg;
            // 回退到 General
            return _byOem.TryGetValue(OemType.General, out var fallback)
                ? fallback
                : throw new InvalidOperationException($"未注册 OEM={oem} 的安全算法，且无 General 回退");
        }

        public ISecurityAlgorithm Create(string name)
        {
            if (!string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var alg))
                return alg;
            return Create(OemType.General);
        }

        public IReadOnlyList<ISecurityAlgorithm> GetAll() => new List<ISecurityAlgorithm>(_byOem.Values);
    }

    /// <summary>
    /// <b>管理器模式 (Manager Pattern)</b> — 安全算法管理器。
    ///
    /// 封装 Factory，对外提供简洁的密钥计算 API。
    /// 维护当前选中的算法，供协议栈调用；同时支持按 OEM 切换。
    /// </summary>
    public class SecurityAlgorithmManager
    {
        private readonly ISecurityAlgorithmFactory _factory;
        private ISecurityAlgorithm _current;

        public SecurityAlgorithmManager(ISecurityAlgorithmFactory factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _current = _factory.Create(OemType.General);
        }

        /// <summary>当前选中的算法</summary>
        public ISecurityAlgorithm Current => _current;

        /// <summary>当前算法名称</summary>
        public string CurrentName => _current.Name;

        /// <summary>当前算法对应的 OEM 类型</summary>
        public OemType CurrentOem => _current.Oem;

        /// <summary>切换当前算法（按 OEM）</summary>
        public void Select(OemType oem)
        {
            _current = _factory.Create(oem);
        }

        /// <summary>切换当前算法（按名称）</summary>
        public void Select(string name)
        {
            _current = _factory.Create(name);
        }

        /// <summary>使用当前算法计算密钥</summary>
        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            return _current.CalculateKey(seed, accessLevel);
        }

        /// <summary>使用指定 OEM 算法计算密钥（不改变当前选中算法）</summary>
        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel, OemType oem)
        {
            return _factory.Create(oem).CalculateKey(seed, accessLevel);
        }

        /// <summary>获取所有已注册算法</summary>
        public IReadOnlyList<ISecurityAlgorithm> GetAllAlgorithms() => _factory.GetAll();
    }
}
