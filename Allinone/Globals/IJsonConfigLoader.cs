using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// JSON 配置加载器：按"外部覆盖文件 → 程序集内嵌资源"优先级读取配置并反序列化。
    /// <para>
    /// 供各数据页（InputData / AnalogData / OutputData）统一复用，消除各 ViewModel 中
    /// 重复的路径拼装、编码告警与异常吞并逻辑。
    /// </para>
    /// <para>
    /// 设计约定：实现**不写日志**——返回值携带全部诊断信息（来源、告警、错误），
    /// 由调用方按自身的条件编译日志符号（<c>ENABLE_LOG_XXX</c>）分级记录，保证本类可独立单测。
    /// </para>
    /// </summary>
    public interface IJsonConfigLoader
    {
        /// <summary>
        /// 按优先级加载并反序列化 JSON 配置。
        /// <para>优先级 1：<c>{BaseDirectory}\Files\{overrideFileName}</c>（外部覆盖文件，用户可手工替换）；</para>
        /// <para>优先级 2：程序集内嵌资源 <paramref name="embeddedResourceName"/>（随产物分发，作为兜底）。</para>
        /// 外部文件存在但读取或解析失败时，以 <see cref="ConfigLoadResult{T}.Warning"/> 记录原因后回退内嵌资源。
        /// </summary>
        /// <typeparam name="T">配置模型类型（引用类型）</typeparam>
        /// <param name="embeddedResourceName">内嵌资源逻辑名（如 <c>Files.input.json</c>）</param>
        /// <param name="overrideFileName">外部覆盖文件名（如 <c>input.json</c>）</param>
        /// <param name="cancellationToken">取消令牌（<see cref="System.OperationCanceledException"/> 原样向上传播）</param>
        /// <returns>
        /// 加载结果；两种来源均不可用时 <see cref="ConfigLoadResult{T}.Success"/> 为 <c>false</c>，
        /// 失败原因见 <see cref="ConfigLoadResult{T}.Error"/>。本方法不抛出业务异常（仅传播取消与致命异常）。
        /// </returns>
        Task<ConfigLoadResult<T>> LoadAsync<T>(
            string embeddedResourceName,
            string overrideFileName,
            CancellationToken cancellationToken = default)
            where T : class;
    }
}