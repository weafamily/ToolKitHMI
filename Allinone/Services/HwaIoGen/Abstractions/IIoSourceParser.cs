using System.Threading;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// IO 源文件解析器接口 — 从 hwa_Io_test.c 解析 4 种信号映射模式。
    /// 遵循 IHeaderParser/IDoutConfigParser 的 Parser 层契约。
    /// </summary>
    public interface IIoSourceParser
    {
        /// <summary>
        /// 从 hwa_Io_test.c 源码解析 4 种模式：InputMonitor / OutputMonitor /
        /// HWA_vTestOutput / AdcMonitor，返回汇总结果。
        /// </summary>
        /// <param name="source">.c 文件完整源码</param>
        /// <param name="cancellationToken">后台任务取消令牌</param>
        ParsedIoResult Parse(string source, CancellationToken cancellationToken = default);
    }
}
