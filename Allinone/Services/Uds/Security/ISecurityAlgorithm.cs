using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
    /// <summary>
    /// <b>策略模式 (Strategy Pattern)</b> — 安全算法接口。
    ///
    /// UDS 安全访问 (SID 0x27) 的 Seed→Key 握手中，由 ECU 返回的 Seed
    /// 需通过特定算法计算得到 Key，再回送给 ECU 完成解锁。
    /// 不同 OEM / 供应商使用不同的私有算法，实现此接口即可扩展。
    /// </summary>
    public interface ISecurityAlgorithm
    {
        /// <summary>算法标识名称（与 OemType 对应，如 "General"/"AVATR"/"Supplier"）</summary>
        string Name { get; }

        /// <summary>算法所属 OEM 类型</summary>
        OemType Oem { get; }

        /// <summary>
        /// 根据种子和安全访问等级计算密钥。
        /// </summary>
        /// <param name="seed">ECU 返回的种子（已剥离 SID/子功能字节）</param>
        /// <param name="accessLevel">安全访问等级（RequestSeedLevel1/3/5）</param>
        /// <returns>计算得到的密钥字节数组</returns>
        byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel);
    }
}
