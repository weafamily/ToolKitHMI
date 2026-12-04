using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// <see cref="IJsonConfigLoader"/> 默认实现。
    /// <para>
    /// <see cref="LoadAsync{T}"/> 仅读取程序集内嵌资源（页面默认来源，无外部文件回退）；
    /// <see cref="LoadFromFileAsync{T}"/> 读取页面右键菜单选定的外部文件，读取/解析失败则回退内嵌资源。
    /// 内嵌资源经 <see cref="EmbeddedResourceHelper.ReadResourceAsString"/> 读取。
    /// </para>
    /// <para>
    /// 本类无状态、不写日志、不持有 IDisposable 资源，可安全注册为 Singleton。
    /// </para>
    /// </summary>
    public sealed class JsonConfigLoader : IJsonConfigLoader
    {
        /// <summary>UTF-8 解码器遇到非法字节序列时产出的替换字符（U+FFFD），用于乱码检出</summary>
        private const char ReplacementChar = '\uFFFD';

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = null,
        };

        private readonly Func<string, string?> _embeddedResourceReader;

        /// <summary>
        /// 构造加载器。
        /// </summary>
        /// <param name="embeddedResourceReader">内嵌资源读取委托；null 时使用
        /// <see cref="EmbeddedResourceHelper.ReadResourceAsString"/>（测试可注入内存字典模拟）</param>
        public JsonConfigLoader(Func<string, string?>? embeddedResourceReader = null)
        {
            _embeddedResourceReader = embeddedResourceReader ?? EmbeddedResourceHelper.ReadResourceAsString;
        }

        /// <inheritdoc/>
        public Task<ConfigLoadResult<T>> AsyncLoad<T>(
            string embeddedResourceName,
            CancellationToken cancellationToken = default)
            where T : class
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 内嵌资源读取（清单流）与反序列化均为同步操作，交线程池执行：
            // ① 维持"配置加载不阻塞 UI 线程"的既有契约（大配置反序列化可达数十毫秒）；
            // ② 维持本方法"总是异步完成"——调用方的 await 续体仍异步投递回 UI 线程，
            //    这是 OnNavigatedTo 导航竞态守卫（ActivationScope / 取消令牌）成立的前提。
            return Task.Run(
                () => LoadEmbedded<T>(embeddedResourceName, externalFailure: null),
                cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<ConfigLoadResult<T>> AsyncLoadFromFile<T>(
            string filePath,
            string embeddedResourceName,
            CancellationToken cancellationToken = default)
            where T : class
        {
            string? externalFailure = null;

            if (string.IsNullOrWhiteSpace(filePath))
            {
                externalFailure = "未指定外部配置文件路径";
            }
            else
            {
                // ── 优先级 1：调用方指定的外部文件 ──
                // 不做 File.Exists 预检：文件缺失由下方 catch 收敛为 externalFailure → 回退内嵌资源
                try
                {
                    var externalJson = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken)
                        .ConfigureAwait(false);

                    var externalValue = TryDeserialize<T>(externalJson, out var parseError);
                    if (externalValue != null)
                    {
                        return new ConfigLoadResult<T>
                        {
                            Success = true,
                            Value = externalValue,
                            SourceDisplay = filePath,
                            EncodingWarning = BuildEncodingWarning(externalJson, filePath),
                        };
                    }

                    externalFailure = $"{filePath}：解析失败（{parseError ?? "内容为空或 null"}）";
                }
                catch (OperationCanceledException)
                {
                    throw; // 取消必须向上传播，不得降级为加载失败（AGENTS 3.4）
                }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞（AGENTS 5.2）
                    externalFailure = $"{filePath}：读取失败（{ex.Message}）";
                }
            }

            // ── 优先级 2：内嵌资源（外部文件不可用时兜底） ──
            return LoadEmbedded<T>(embeddedResourceName, externalFailure);
        }

        /// <summary>
        /// 读取并反序列化内嵌资源。
        /// <paramref name="externalFailure"/> 为外部来源的失败原因（无外部来源或外部命中时为 null）：
        /// 内嵌命中时作为 <see cref="ConfigLoadResult{T}.Warning"/> 透出（软失败提示），
        /// 内嵌同样失败时与内嵌原因汇总为 <see cref="ConfigLoadResult{T}.Error"/>（硬失败）。
        /// </summary>
        /// <typeparam name="T">配置模型类型</typeparam>
        /// <param name="embeddedResourceName">内嵌资源逻辑名</param>
        /// <param name="externalFailure">外部来源失败原因（可为 null）</param>
        /// <returns>内嵌来源的加载结果</returns>
        private ConfigLoadResult<T> LoadEmbedded<T>(string embeddedResourceName, string? externalFailure)
            where T : class
        {
            string? embeddedFailure = null;
            try
            {
                var embeddedJson = _embeddedResourceReader(embeddedResourceName);
                if (!string.IsNullOrEmpty(embeddedJson))
                {
                    var embeddedValue = TryDeserialize<T>(embeddedJson, out var parseError);
                    if (embeddedValue != null)
                    {
                        return new ConfigLoadResult<T>
                        {
                            Success = true,
                            Value = embeddedValue,
                            SourceDisplay = $"内嵌资源 {embeddedResourceName}",
                            EncodingWarning = BuildEncodingWarning(embeddedJson, $"内嵌资源 {embeddedResourceName}"),
                            Warning = externalFailure,
                        };
                    }

                    embeddedFailure = $"内嵌资源 {embeddedResourceName}：解析失败（{parseError ?? "内容为空或 null"}）";
                }
                else
                {
                    embeddedFailure = $"内嵌资源 {embeddedResourceName} 不存在或为空";
                }
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞（AGENTS 5.2）
                embeddedFailure = $"内嵌资源 {embeddedResourceName}：读取失败（{ex.Message}）";
            }

            return new ConfigLoadResult<T>
            {
                Success = false,
                Warning = externalFailure,
                Error = externalFailure == null
                    ? embeddedFailure
                    : $"{externalFailure}；{embeddedFailure}",
            };
        }

        /// <summary>
        /// 反序列化 JSON。失败（语法错误、类型不匹配等）不抛出，经 <paramref name="error"/> 返回原因，
        /// 由调用方按"该来源不可用"处理并回退下一个来源。
        /// </summary>
        /// <typeparam name="T">配置模型类型</typeparam>
        /// <param name="json">JSON 文本</param>
        /// <param name="error">失败原因（成功时为 null）</param>
        /// <returns>反序列化结果；失败或内容为 null 时返回 null</returns>
        private static T? TryDeserialize<T>(string json, out string? error)
            where T : class
        {
            error = null;
            try
            {
                return JsonSerializer.Deserialize<T>(json, ReadOptions);
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞（AGENTS 5.2）
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// 检出非 UTF-8 内容并生成告警文本。
        /// <para>
        /// 配置文件要求 UTF-8（无 BOM）：中文一旦以 GBK/ANSI 保存，按 UTF-8 解码即产生 U+FFFD
        /// 替换字符（界面显示为 □）。此处检出后交由调用方 Warn 告警，避免乱码静默出现难以定位。
        /// </para>
        /// </summary>
        /// <param name="json">已读取的配置文本</param>
        /// <param name="sourceDisplay">来源描述（用于告警中指示具体文件）</param>
        /// <returns>命中替换字符时返回告警文本，否则 null</returns>
        private static string? BuildEncodingWarning(string json, string sourceDisplay)
        {
            if (json.IndexOf(ReplacementChar) < 0) return null;

            return $"配置文件不是有效的 UTF-8 编码，中文将显示为乱码，" +
                $"请另存为 UTF-8（无 BOM）: {sourceDisplay}";
        }
    }
}