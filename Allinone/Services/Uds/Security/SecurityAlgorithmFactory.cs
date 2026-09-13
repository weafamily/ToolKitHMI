using System;
using System.Collections.Generic;
using Allinone.Models.Uds;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Security
{
    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — 安全算法工厂实现（实现 <see cref="ISecurityAlgorithmFactory"/>）。
    ///
    /// 通过预注册的算法字典按 OEM 类型/名称查找算法实例。
    /// 支持运行时动态注册新算法。
    /// </summary>
    public class SecurityAlgorithmFactory : ISecurityAlgorithmFactory
    {
        private readonly Dictionary<OemType, ISecurityAlgorithm> _byOem = new();
        private readonly Dictionary<string, ISecurityAlgorithm> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly ILogService? _log;

        /// <summary>创建工厂（log 可选：回退告警可诊断性，无日志时静默）。</summary>
        public SecurityAlgorithmFactory(ILogService? log = null)
        {
            _log = log;

            // 注册内置算法
            Register(new B70KSVDCSecurityAlgorithm());
            Register(new B70KSVIUSecurityAlgorithm());
            Register(new AVATRSecurityAlgorithm());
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

            // P1-19：回退可诊断化——OEM 未注册（如配置 SecurityAlgorithm 拼写错误）时
            // 回退默认算法会算出错误密钥，必须显式告警，不再静默
            _log?.Warn($"[SecurityAlgorithm] OEM={oem} 未注册，回退 B70KSVDC——" +
                       "请检查配置中的 SecurityAlgorithm 拼写");
            return _byOem.TryGetValue(OemType.B70KSVDC, out var fallback)
                ? fallback
                : throw new InvalidOperationException($"未注册 OEM={oem} 的安全算法，且无 B70KSVDC 回退");
        }

        public ISecurityAlgorithm Create(string name)
        {
            if (!string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var alg))
                return alg;

            // P1-19：非空名字未匹配（拼写错误）→ 回退时告警；空/默认名字回退属正常默认语义不告警
            if (!string.IsNullOrEmpty(name))
            {
                _log?.Warn($"[SecurityAlgorithm] 算法名 '{name}' 未注册，回退 B70KSVDC——" +
                           "请检查配置中的 SecurityAlgorithm 拼写");
            }
            return Create(OemType.B70KSVDC);
        }

        public IReadOnlyList<ISecurityAlgorithm> GetAll() => new List<ISecurityAlgorithm>(_byOem.Values);
    }
}
