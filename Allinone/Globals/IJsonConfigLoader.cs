using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// JSON 配置加载器：读取 JSON 配置并反序列化，来源分「程序集内嵌资源」与「调用方指定文件」两类。
    /// <para>
    /// 供各数据页（InputData / AnalogData / OutputData）统一复用，消除各 ViewModel 中
    /// 重复的路径拼装、编码告警与异常吞并逻辑。
    /// </para>
    /// <para>
    /// 设计约定：实现**不写日志**——返回值携带全部诊断信息（来源、告警、错误），
    /// 由调用方按自身日志门面（<c>ILogService</c>）分级记录，保证本类可独立单测。
    /// </para>
    /// </summary>
    public interface IJsonConfigLoader
    {
        /// <summary>
        /// 仅从程序集内嵌资源加载并反序列化配置——页面默认来源，不含任何外部文件回退。
        /// </summary>
        /// <typeparam name="T">配置模型类型（引用类型）</typeparam>
        /// <param name="embeddedResourceName">内嵌资源逻辑名（如 <c>Files.input.json</c>）</param>
        /// <param name="cancellationToken">取消令牌（<see cref="System.OperationCanceledException"/> 原样向上传播）</param>
        /// <returns>
        /// 加载结果；内嵌资源不可用时 <see cref="ConfigLoadResult{T}.Success"/> 为 <c>false</c>，
        /// 失败原因见 <see cref="ConfigLoadResult{T}.Error"/>。本方法不抛出业务异常（仅传播取消与致命异常）。
        /// </returns>
        Task<ConfigLoadResult<T>> LoadAsync<T>(
            string embeddedResourceName,
            CancellationToken cancellationToken = default)
            where T : class;

        /// <summary>
        /// 从调用方指定的外部文件加载并反序列化配置（页面右键菜单手动选定文件）。
        /// <para>
        /// 文件读取或解析失败时，以 <see cref="ConfigLoadResult{T}.Warning"/> 记录原因后
        /// 回退内嵌资源 <paramref name="embeddedResourceName"/>；两源均不可用时
        /// <see cref="ConfigLoadResult{T}.Success"/> 为 <c>false</c>。
        /// </para>
        /// </summary>
        /// <typeparam name="T">配置模型类型（引用类型）</typeparam>
        /// <param name="filePath">外部配置文件路径（由调用方的文件对话框选定）</param>
        /// <param name="embeddedResourceName">回退用内嵌资源逻辑名（如 <c>Files.input.json</c>）</param>
        /// <param name="cancellationToken">取消令牌（<see cref="System.OperationCanceledException"/> 原样向上传播）</param>
        /// <returns>
        /// 加载结果；两种来源均不可用时失败原因见 <see cref="ConfigLoadResult{T}.Error"/>。
        /// 本方法不抛出业务异常（仅传播取消与致命异常）。
        /// </returns>
        Task<ConfigLoadResult<T>> LoadFromFileAsync<T>(
            string filePath,
            string embeddedResourceName,
            CancellationToken cancellationToken = default)
            where T : class;
    }
}