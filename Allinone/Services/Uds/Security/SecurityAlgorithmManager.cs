using System;
using System.Collections.Generic;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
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
