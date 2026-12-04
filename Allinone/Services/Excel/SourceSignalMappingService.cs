using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Allinone.Services;
using Allinone.Services.Excel.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// 源文件（.c / .h）信号映射服务实现。
    /// <para>将 CDD 拆分得到的信号集合，与用户提供的 .c / .h 文件（或包含它们的文件夹）逐项比对，
    /// 判定每个信号名是否作为「整标识符」出现在源码中。</para>
    /// </summary>
    public sealed class SourceSignalMappingService : ISourceSignalMappingService
    {
        private readonly ILogService _log;

        /// <summary>
        /// 单批次构建匹配正则时的信号名数量上限。
        /// <para>所有信号名以 <c>|</c> 连接成一个「带边界」的選擇分支，单次扫描即可完成全部匹配；
        /// 分批是为避免单个正则过长。</para>
        /// </summary>
        private const int RegexBatchSize = 200;

        /// <summary>
        /// 构建信号名匹配正则（分批）。
        /// <para>边界约定：<c>(?&lt;![A-Za-z0-9])</c> / <c>(?![A-Za-z0-9])</c> —— 前后不得紧邻字母或数字，
        /// 但<b>允许紧邻下划线</b>，从而命中 AUTOSAR RTE 风格的嵌入式写法
        /// （如 <c>Rte_Read_VtINP_EPRM_DoorLockSts_struct</c> 中的信号名）；
        /// 同时仍能排除子串误命中（源码 <c>DoorLock</c> 不会命中信号名 <c>Door</c>）。</para>
        /// </summary>
        private static List<Regex> BuildMatchers(IEnumerable<string> signalNames)
        {
            var matchers = new List<Regex>();
            var batch = new List<string>(RegexBatchSize);

            foreach (var name in signalNames)
            {
                batch.Add(Regex.Escape(name));
                if (batch.Count < RegexBatchSize) continue;

                matchers.Add(CompileBatch(batch));
                batch.Clear();
            }

            if (batch.Count > 0)
                matchers.Add(CompileBatch(batch));

            return matchers;
        }

        private static Regex CompileBatch(List<string> escapedNames)
        {
            return new Regex(
                @"(?<![A-Za-z0-9])(?:" + string.Join("|", escapedNames) + @")(?![A-Za-z0-9])");
        }

        public SourceSignalMappingService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <inheritdoc/>
        public async Task<SourceMappingResult> AsyncScan(CddSignalSplitResult splitResult, IReadOnlyList<string> sourcePaths, CancellationToken token = default)
        {
            if (splitResult == null) throw new ArgumentNullException(nameof(splitResult));
            if (sourcePaths == null) throw new ArgumentNullException(nameof(sourcePaths));

            return await Task.Run(() => ScanSync(splitResult, sourcePaths, token), token);
        }

        private SourceMappingResult ScanSync(CddSignalSplitResult splitResult, IReadOnlyList<string> sourcePaths, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            var files = ExpandSourceFiles(sourcePaths, token);
            if (files.Count == 0)
            {
                _log.Warn("[源文件映射] 未展开到任何 .c / .h 文件，映射结果为全未映射");
                return BuildResult(splitResult,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<string, int>(StringComparer.Ordinal));
            }

            var signalNames = splitResult.Signals
                .Select(s => s.SignalName)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var matchers = BuildMatchers(signalNames);
            var firstHit = new Dictionary<string, string>(StringComparer.Ordinal);
            var hitCount = new Dictionary<string, int>(StringComparer.Ordinal);

            int fileIndex = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                fileIndex++;

                string text;
                try
                {
                    text = ReadFileTextSafe(file);
                }
                catch (Exception ex)
                {
                    _log.Error(ex, $"[源文件映射] 读取文件失败，跳过: {file}");
                    continue;
                }

                // 命中文件去重：同一文件内多次出现只计为 1 个命中文件
                var seenInFile = new HashSet<string>(StringComparer.Ordinal);
                foreach (var matcher in matchers)
                {
                    foreach (Match m in matcher.Matches(text))
                        seenInFile.Add(m.Value);
                }

                foreach (var name in seenInFile)
                {
                    if (!firstHit.ContainsKey(name)) firstHit[name] = file;
                    hitCount[name] = hitCount.GetValueOrDefault(name, 0) + 1;
                }

                _log.Info($"[源文件映射] 已扫描 {fileIndex}/{files.Count} 个文件: {Path.GetFileName(file)}");
            }

            _log.Info($"[源文件映射] 完成，共扫描 {files.Count} 个文件，命中信号 {hitCount.Count}/{signalNames.Count} 个");
            return BuildResult(splitResult, firstHit, hitCount);
        }

        private static SourceMappingResult BuildResult(
            CddSignalSplitResult splitResult,
            Dictionary<string, string> firstHit,
            Dictionary<string, int> hitCount)
        {
            var records = new List<SourceMappingRecord>(splitResult.Signals.Count);

            foreach (var sig in splitResult.Signals)
            {
                // hitCount 以「命中文件数」为统计口径（同一文件内多次出现只计 1）
                bool mapped = !string.IsNullOrEmpty(sig.SignalName) && hitCount.ContainsKey(sig.SignalName);
                records.Add(new SourceMappingRecord
                {
                    CddModule = sig.CddModule,
                    SignalType = sig.SignalType,
                    SignalName = sig.SignalName,
                    DataType = sig.DataType,
                    Description = sig.Description,
                    IsMapped = mapped,
                    FirstMatchedFile = mapped ? firstHit.GetValueOrDefault(sig.SignalName, string.Empty) : string.Empty,
                    MatchCount = mapped ? hitCount.GetValueOrDefault(sig.SignalName, 0) : 0
                });
            }

            return new SourceMappingResult(records);
        }

        /// <summary>将文件 / 文件夹路径集合展开为去重的 .c / .h 文件列表（文件夹递归）。</summary>
        private List<string> ExpandSourceFiles(IReadOnlyList<string> sourcePaths, CancellationToken token)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in sourcePaths)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(path)) continue;

                try
                {
                    if (Directory.Exists(path))
                    {
                        foreach (var f in Directory.EnumerateFiles(path, "*.c", SearchOption.AllDirectories))
                            result.Add(f);
                        foreach (var f in Directory.EnumerateFiles(path, "*.h", SearchOption.AllDirectories))
                            result.Add(f);
                        _log.Info($"[源文件映射] 展开文件夹: {path}");
                    }
                    else if (File.Exists(path))
                    {
                        var ext = Path.GetExtension(path);
                        if (string.Equals(ext, ".c", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(ext, ".h", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add(path);
                        }
                        else
                        {
                            _log.Warn($"[源文件映射] 跳过非 .c/.h 文件: {path}");
                        }
                    }
                    else
                    {
                        _log.Warn($"[源文件映射] 路径不存在，跳过: {path}");
                    }
                }
                catch (Exception ex)
                {
                    _log.Error(ex, $"[源文件映射] 展开路径失败，跳过: {path}");
                }
            }

            return result.ToList();
        }

        /// <summary>
        /// 读取源文件文本：优先 UTF-8；若解码出现 Unicode 替换字符（说明非 UTF-8）则尝试回退 GBK。
        /// <para>TestResources 的 .c / .h 为 GBK 编码。注意 .NET 8 默认未注册 CodePages provider，
        /// <c>Encoding.GetEncoding("gbk")</c> 可能抛 <see cref="ArgumentException"/> / <see cref="NotSupportedException"/>；
        /// 此时静默降级为 UTF-8——信号名为 ASCII 标识符，在 GBK 下与 UTF-8 解码结果一致，不影响匹配。</para>
        /// </summary>
        private static string ReadFileTextSafe(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var utf8 = Encoding.UTF8.GetString(bytes);
            if (utf8.IndexOf('\uFFFD') < 0)
                return utf8;

            try
            {
                return Encoding.GetEncoding("gbk").GetString(bytes);
            }
            catch (ArgumentException)
            {
                // GBK 编码提供器未注册：降级 UTF-8（ASCII 标识符不受影响）
                return utf8;
            }
            catch (NotSupportedException)
            {
                return utf8;
            }
        }
    }
}
