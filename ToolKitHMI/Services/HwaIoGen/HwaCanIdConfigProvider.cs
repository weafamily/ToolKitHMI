using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Globals;
using ToolKitHMI.Services;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成 CAN ID 配置供应器默认实现。
    /// 三优先级加载：
    ///   1) 应用运行目录 Files/hwa_canid_config.json（ExternalFile，可用户手动改或弹窗保存）
    ///   2) 程序集内嵌资源 Files.hwa_canid_config.json（EmbeddedResource，由 csproj EmbeddedResource 嵌入）
    ///   3) <see cref="HwaCanIdConfig.Default"/> 硬编码（FallbackHardcode，任何解析失败都回退到这里）
    /// SaveExternalAsync 始终写入优先级最高的外部路径，不修改内嵌资源。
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

        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null,
            Converters = { new JsonStringEnumConverter() },
        };

        private readonly ILogService? _log;

        public HwaCanIdConfigProvider() { }

        public HwaCanIdConfigProvider(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <inheritdoc/>
        public async Task<HwaCanIdConfigLoadResult> LoadAsync(CancellationToken cancellationToken = default)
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

        /// <inheritdoc/>
        public async Task<bool> SaveExternalAsync(HwaCanIdConfig config, CancellationToken cancellationToken = default)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            string? error = config.Validate();
            if (error != null)
            {
                LogWarn($"CAN ID 配置：保存被拒绝 — {error}");
                return false;
            }

            try
            {
                string externalPath = GetExternalFilePath();
                string? dir = Path.GetDirectoryName(externalPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(config, WriteOptions);
                // UTF-8 无 BOM（AGENTS 1.2）
                await using var fs = new FileStream(externalPath, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, useAsync: true);
                await using var writer = new StreamWriter(fs, new UTF8Encoding(false));
                await writer.WriteAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);

                LogInfo($"CAN ID 配置：已保存到外部文件 {externalPath}");
                return true;
            }
            catch (Exception ex)
            {
                LogError(ex, "CAN ID 配置：保存外部文件失败");
                return false;
            }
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
            catch
            {
                return null;
            }
        }

        private void LogInfo(string message)
        {
            try { _log?.Info(message); } catch { /* 日志失败不影响主流程（AGENTS 5.4） */ }
        }

        private void LogWarn(string message)
        {
            try { _log?.Warn(message); } catch { }
        }

        private void LogError(Exception ex, string message)
        {
            try { _log?.Error(ex, message); } catch { }
        }
    }
}
