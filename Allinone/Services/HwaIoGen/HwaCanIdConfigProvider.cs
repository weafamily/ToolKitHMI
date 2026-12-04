using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成 CAN ID 配置供应器默认实现。
    /// 三优先级加载：
    ///   1) 应用运行目录 Files/hwa_canid_config.json（ExternalFile，可用户手动编辑）
    ///   2) 程序集内嵌资源 Files.hwa_canid_config.json（EmbeddedResource，由 csproj EmbeddedResource 嵌入）
    ///   3) <see cref="HwaCanIdConfig.Default"/> 硬编码（FallbackHardcode，任何解析失败都回退到这里）
    /// </summary>
    public sealed class HwaCanIdConfigProvider : IHwaCanIdConfigProvider
    {
        private const string ResourceName = "Files.hwa_canid_config.json";
        private const string JsonSubPath = "Files\\hwa_canid_config.json";

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        private readonly ILogService? _log;

        public HwaCanIdConfigProvider() { }

        public HwaCanIdConfigProvider(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <inheritdoc/>
        public async Task<HwaCanIdConfigLoadResult> AsyncLoad(CancellationToken cancellationToken = default)
        {
            // 优先级 1：外部 EXE 目录 Files/hwa_canid_config.json
            var externalPath = GetExternalFilePath();
            if (File.Exists(externalPath))
            {
                try
                {
                    string json = await File.ReadAllTextAsync(externalPath, Encoding.UTF8, cancellationToken)
                        .ConfigureAwait(false);
                    var cfg = ParseJson(json);
                    if (cfg != null && cfg.Validate() == null)
                    {
                        LogInfo($"CAN ID 配置：加载外部文件 {externalPath}");
                        return new HwaCanIdConfigLoadResult
                        {
                            Config = cfg,
                            Source = HwaCanIdConfigSource.ExternalFile,
                            SourceDisplay = externalPath,
                        };
                    }
                    LogWarn($"CAN ID 配置：外部文件校验失败，回退到内嵌资源 — {externalPath}，原因：{cfg?.Validate() ?? "JSON 为空或 null"}");
                }
                catch (Exception ex)
                {
                    LogWarn($"CAN ID 配置：读取外部文件异常，回退到内嵌资源 — {externalPath}，{ex.Message}");
                }
            }

            // 优先级 2：内嵌资源 Files.hwa_canid_config.json
            try
            {
                string? json = EmbeddedResourceHelper.ReadResourceAsString(ResourceName);
                if (!string.IsNullOrEmpty(json))
                {
                    var cfg = ParseJson(json);
                    if (cfg != null && cfg.Validate() == null)
                    {
                        LogInfo($"CAN ID 配置：加载内嵌资源 {ResourceName}");
                        return new HwaCanIdConfigLoadResult
                        {
                            Config = cfg,
                            Source = HwaCanIdConfigSource.EmbeddedResource,
                            SourceDisplay = $"内嵌资源 {ResourceName}",
                        };
                    }
                    LogWarn($"CAN ID 配置：内嵌资源校验失败，回退硬编码默认 — 原因：{cfg?.Validate() ?? "JSON 为空或 null"}");
                }
            }
            catch (Exception ex)
            {
                LogWarn($"CAN ID 配置：读取内嵌资源异常，回退硬编码默认 — {ex.Message}");
            }

            // 优先级 3：兜底硬编码
            LogInfo("CAN ID 配置：使用硬编码默认兜底");
            return new HwaCanIdConfigLoadResult
            {
                Config = HwaCanIdConfig.Default,
                Source = HwaCanIdConfigSource.FallbackHardcode,
                SourceDisplay = "硬编码默认（HwaCanIdConfig.Default）",
            };
        }

        private static string GetExternalFilePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, JsonSubPath);
        }

        private static HwaCanIdConfig? ParseJson(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<HwaCanIdConfig>(json, ReadOptions);
            }
            catch (JsonException)
            {
                // JSON 格式非法/字段类型不符 → 返回 null，由调用方回退到下一优先级配置源并记录 Warn
                return null;
            }
        }

        private void LogInfo(string message)
        {
            try { _log?.Info(message); } catch (Exception) { /* 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4） */ }
        }

        private void LogWarn(string message)
        {
            try { _log?.Warn(message); } catch (Exception) { /* 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4） */ }
        }
    }
}
