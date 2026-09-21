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
    /// 外部覆盖文件固定查找 <c>{BaseDirectory}\Files\{overrideFileName}</c>——与 HWA JSON 生成器
    /// （<c>HwaJsonGenerationViewModel</c>）的输出目录一致，保证"生成 → 页面读取"闭环；
    /// 内嵌资源经 <see cref="EmbeddedResourceHelper.ReadResourceAsString"/> 读取。
    /// </para>
    /// <para>
    /// 本类无状态、不写日志、不持有 IDisposable 资源，可安全注册为 Singleton。
    /// </para>
    /// </summary>
    public sealed class JsonConfigLoader : IJsonConfigLoader
    {
        /// <summary>外部覆盖文件相对运行目录的子目录名</summary>
        private const string ExternalSubDirectory = "Files";

        /// <summary>UTF-8 解码器遇到非法字节序列时产出的替换字符（U+FFFD），用于乱码检出</summary>
        private const char ReplacementChar = '\uFFFD';

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = null,
        };

        private readonly Func<string, string?> _embeddedResourceReader;
        private readonly string _baseDirectory;

        /// <summary>构造默认加载器：外部文件基准目录取应用运行目录。</summary>
        public JsonConfigLoader()
            : this(null, null)
        {
        }

        /// <summary>
        /// 构造加载器（供测试注入替身）。
        /// </summary>
        /// <param name="embeddedResourceReader">内嵌资源读取委托；null 时使用
        /// <see cref="EmbeddedResourceHelper.ReadResourceAsString"/>（测试可注入内存字典模拟）</param>
        /// <param name="baseDirectory">外部文件搜索基准目录；null/空白时使用
        /// <see cref="AppDomain.BaseDirectory"/>（测试可注入临时目录，避免污染测试输出目录）</param>
        public JsonConfigLoader(Func<string, string?>? embeddedResourceReader, string? baseDirectory)
        {
            _embeddedResourceReader = embeddedResourceReader ?? EmbeddedResourceHelper.ReadResourceAsString;
            _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
                ? AppDomain.CurrentDomain.BaseDirectory
                : baseDirectory;
        }

        /// <inheritdoc/>
        public async Task<ConfigLoadResult<T>> LoadAsync<T>(
            string embeddedResourceName,
            string overrideFileName,
            CancellationToken cancellationToken = default)
            where T : class
        {
            string? externalFailure = null;

            // ── 优先级 1：运行目录 Files\{overrideFileName} ──
            var externalPath = ResolveExternalPath(overrideFileName);
            if (externalPath != null)
            {
                try
                {
                    var externalJson = await File.ReadAllTextAsync(externalPath, Encoding.UTF8, cancellationToken)
                        .ConfigureAwait(false);

                    var externalValue = TryDeserialize<T>(externalJson, out var parseError);
                    if (externalValue != null)
                    {
                        return new ConfigLoadResult<T>
                        {
                            Success = true,
                            Value = externalValue,
                            SourceDisplay = externalPath,
                            EncodingWarning = BuildEncodingWarning(externalJson, externalPath),
                        };
                    }

                    externalFailure = $"{externalPath}：解析失败（{parseError ?? "内容为空或 null"}）";
                }
                catch (OperationCanceledException)
                {
                    throw; // 取消必须向上传播，不得降级为加载失败（AGENTS 3.4）
                }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞（AGENTS 5.2）
                    externalFailure = $"{externalPath}：读取失败（{ex.Message}）";
                }
            }

            // ── 优先级 2：内嵌资源（外部文件缺失或不可用时兜底） ──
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
        /// 解析外部覆盖文件的绝对路径。
        /// 仅查找运行目录下 <c>Files</c> 子目录（与 HWA JSON 生成器写出位置一致），
        /// 未命中返回 null，由内嵌资源兜底。
        /// </summary>
        /// <param name="overrideFileName">外部覆盖文件名（如 input.json）</param>
        private string? ResolveExternalPath(string overrideFileName)
        {
            if (string.IsNullOrWhiteSpace(overrideFileName)) return null;

            var path = Path.Combine(_baseDirectory, ExternalSubDirectory, overrideFileName);
            return File.Exists(path) ? path : null;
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