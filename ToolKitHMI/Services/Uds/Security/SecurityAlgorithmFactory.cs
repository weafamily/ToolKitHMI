using System;
using System.Collections.Generic;
using ToolKitHMI.Models.Uds;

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
            Register(new B70KSVDCSecurityAlgorithm());
            Register(new B70KSVIUSecurityAlgorithm());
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
            return _byOem.TryGetValue(OemType.B70KSVDC, out var fallback)
                ? fallback
                : throw new InvalidOperationException($"未注册 OEM={oem} 的安全算法，且无 B70KSVDC 回退");
        }

        public ISecurityAlgorithm Create(string name)
        {
            if (!string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var alg))
                return alg;
            return Create(OemType.B70KSVDC);
        }

        public IReadOnlyList<ISecurityAlgorithm> GetAll() => new List<ISecurityAlgorithm>(_byOem.Values);
    }

    /// <summary>
    /// <b>管理器模式 (Manager Pattern)</b> — 安全算法管理器。
    ///
    /// 封装 Factory，对外提供简洁的密钥计算 API。
    /// 不维护"当前选中算法"状态——每次调用显式指定 OEM 类型，
    /// 避免状态不一致风险，调用方（如 ViewModel）自行维护当前选择。
    /// </summary>
    public class SecurityAlgorithmManager
    {
        private readonly ISecurityAlgorithmFactory _factory;

        public SecurityAlgorithmManager(ISecurityAlgorithmFactory factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        }

        /// <summary>
        /// 使用指定 OEM 算法计算密钥（P1-12 ② 修复）。
        /// 算法实现是插件扩展点，可抛参数类异常（如种子长度不足 4 字节的
        /// <see cref="ArgumentException"/>）或工厂查找异常（<see cref="InvalidOperationException"/>）；
        /// 本适配边界将其转换为 <see cref="SecurityKeyResult"/> 业务结果，不向协议栈逃逸。
        /// 致命异常（OutOfMemory/AccessViolation 等）按 AGENTS 5.3 不捕获。
        /// </summary>
        public SecurityKeyResult CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel, OemType oem)
        {
            try
            {
                var algorithm = _factory.Create(oem);
                return SecurityKeyResult.Ok(algorithm.CalculateKey(seed, accessLevel));
            }
            catch (Exception ex) when (ex is ArgumentException
                or InvalidOperationException
                or NotSupportedException)
            {
                return SecurityKeyResult.Fail(ex.Message);
            }
        }

        /// <summary>获取所有已注册算法（供 UI 列表绑定用）</summary>
        public IReadOnlyList<ISecurityAlgorithm> GetAllAlgorithms() => _factory.GetAll();
    }
}
