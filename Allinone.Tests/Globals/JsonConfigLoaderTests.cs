using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Allinone.Globals;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>
    /// JsonConfigLoader 测试（AGENTS 12.4：新增公共方法必须有正/反用例）。
    /// <para>
    /// <see cref="IJsonConfigLoader.LoadAsync{T}"/>（仅内嵌资源）：命中、资源缺失、资源内容非法、
    /// 读取异常降级、致命异常重抛、取消传播、非 UTF-8 编码告警。
    /// </para>
    /// <para>
    /// <see cref="IJsonConfigLoader.LoadFromFileAsync{T}"/>（调用方指定文件 → 内嵌回退）：
    /// 文件命中、文件缺失回退、文件内容非法回退、文件读取失败回退、路径空白回退、双失败、
    /// 取消传播、非 UTF-8 编码告警。
    /// </para>
    /// </summary>
    public class JsonConfigLoaderTests
    {
        private const string EmbeddedName = "Files.sample.json";

        /// <summary>测试用临时目录（每用例独立，避免并行相互污染）。</summary>
        private sealed class TempDirectory : IDisposable
        {
            /// <summary>临时目录绝对路径</summary>
            public string Path { get; }

            public TempDirectory()
            {
                Path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "AllinoneJsonCfg_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }

            /// <summary>以 UTF-8 写入文件，返回绝对路径。</summary>
            public string WriteFile(string fileName, string content)
                => WriteFileRaw(fileName, Encoding.UTF8.GetBytes(content));

            /// <summary>以原始字节写入文件（模拟 GBK/ANSI 保存的配置），返回绝对路径。</summary>
            public string WriteFileRaw(string fileName, byte[] bytes)
            {
                var path = System.IO.Path.Combine(Path, fileName);
                File.WriteAllBytes(path, bytes);
                return path;
            }

            public void Dispose()
            {
                // 临时目录清理失败不影响断言结果（句柄未释放等场景）
                try { Directory.Delete(Path, true); }
                catch (IOException) { }
            }
        }

        /// <summary>测试用配置模型（嵌套类型，随宿主文件，AGENTS 1.3 例外）。</summary>
        private sealed class SampleConfig
        {
            public string? Name { get; set; }
            public List<int> Items { get; set; } = new();
        }

        private static JsonConfigLoader CreateLoader(Func<string, string?>? embeddedReader)
            => new(embeddedReader);

        // ──────────── LoadAsync：仅内嵌资源 ────────────

        [Fact]
        public async Task LoadAsync_EmbeddedResourceHit_ReturnsEmbeddedValue()
        {
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\",\"Items\":[1,2]}");

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.Value.Items.Should().BeEquivalentTo(new[] { 1, 2 });
            result.SourceDisplay.Should().Be($"内嵌资源 {EmbeddedName}");
            result.Warning.Should().BeNull("默认来源无外部回退，不存在软失败");
            result.EncodingWarning.Should().BeNull();
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadAsync_RequestedEmbeddedResourceName_IsPassedThrough()
        {
            string? requestedResource = null;
            var loader = CreateLoader(name =>
            {
                requestedResource = name;
                return "{\"Name\":\"embedded\"}";
            });

            await loader.LoadAsync<SampleConfig>(EmbeddedName);

            requestedResource.Should().Be(EmbeddedName);
        }

        [Fact]
        public async Task LoadAsync_EmbeddedResourceMissing_ReturnsFailureWithError()
        {
            var loader = CreateLoader(_ => null);

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName);

            result.Success.Should().BeFalse();
            result.Value.Should().BeNull();
            result.SourceDisplay.Should().BeEmpty();
            result.Error.Should().Contain(EmbeddedName, "失败原因需指明不可用的内嵌资源");
        }

        [Fact]
        public async Task LoadAsync_EmbeddedResourceInvalidJson_ReturnsFailureWithParseError()
        {
            var loader = CreateLoader(_ => "{ 非法 JSON");

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName);

            result.Success.Should().BeFalse();
            result.Error.Should().Contain("解析失败");
        }

        [Fact]
        public async Task LoadAsync_EmbeddedReaderThrowsNonFatal_ReturnsFailureWithoutThrowing()
        {
            var loader = CreateLoader(_ => throw new IOException("资源流损坏"));

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName);

            result.Success.Should().BeFalse();
            result.Error.Should().Contain("读取失败");
        }

        [Fact]
        public async Task LoadAsync_EmbeddedReaderThrowsFatal_Rethrows()
        {
            var loader = CreateLoader(_ => throw new OutOfMemoryException());

            var act = async () => await loader.LoadAsync<SampleConfig>(EmbeddedName);

            await act.Should().ThrowAsync<OutOfMemoryException>("致命异常不得被吞没（AGENTS 5.2）");
        }

        [Fact]
        public async Task LoadAsync_NonUtf8EmbeddedContent_ReportsEncodingWarningAndKeepsLoading()
        {
            // GBK 字节 "没贴片"（0xC3BB 0xCCF9 0xC6AC）：按 UTF-8 解码得到 û + 替换字符 + Ƭ。
            // 替身须模拟真实读取路径（以 UTF-8 解码资源流）——若改用 Latin1 解码，字符串中不含
            // U+FFFD，编码告警便无从测起。
            var gbkBytes = new byte[] { 0xC3, 0xBB, 0xCC, 0xF9, 0xC6, 0xAC };
            var json = "{\"Name\":\"" + Encoding.UTF8.GetString(gbkBytes) + "\"}";
            var loader = CreateLoader(_ => json);

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName);

            result.Success.Should().BeTrue("编码异常不阻断加载");
            result.Value!.Name.Should().Contain("\uFFFD", "非 UTF-8 中文按 UTF-8 解码必产生替换字符");
            result.EncodingWarning.Should().Contain("不是有效的 UTF-8");
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadAsync_CancelledToken_PropagatesOperationCanceledException()
        {
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var act = async () => await loader.LoadAsync<SampleConfig>(EmbeddedName, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>("取消必须向上传播，不得降级为加载失败（AGENTS 3.4）");
        }

        // ──────────── LoadFromFileAsync：外部文件 → 内嵌回退 ────────────

        [Fact]
        public async Task LoadFromFileAsync_FileHit_ReturnsFileValueWithAbsolutePath()
        {
            using var dir = new TempDirectory();
            var expectedPath = dir.WriteFile("sample.json", "{\"Name\":\"external\",\"Items\":[1,2]}");
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");

            var result = await loader.LoadFromFileAsync<SampleConfig>(expectedPath, EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("external");
            result.Value.Items.Should().BeEquivalentTo(new[] { 1, 2 });
            result.SourceDisplay.Should().Be(expectedPath, "外部文件命中时来源为绝对路径");
            result.Warning.Should().BeNull("外部命中即无回退");
            result.EncodingWarning.Should().BeNull();
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadFromFileAsync_FileMissing_FallsBackToEmbeddedWithWarning()
        {
            using var dir = new TempDirectory();
            var missingPath = System.IO.Path.Combine(dir.Path, "not_exist.json");
            string? requestedResource = null;
            var loader = CreateLoader(name =>
            {
                requestedResource = name;
                return "{\"Name\":\"embedded\"}";
            });

            var result = await loader.LoadFromFileAsync<SampleConfig>(missingPath, EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.SourceDisplay.Should().Be($"内嵌资源 {EmbeddedName}");
            result.Warning.Should().Contain(missingPath, "回退原因必须可追溯（含被拒文件路径）");
            result.Error.Should().BeNull();
            requestedResource.Should().Be(EmbeddedName);
        }

        [Fact]
        public async Task LoadFromFileAsync_FileInvalidJson_FallsBackToEmbeddedWithWarning()
        {
            using var dir = new TempDirectory();
            var path = dir.WriteFile("sample.json", "{ 非法 JSON");
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");

            var result = await loader.LoadFromFileAsync<SampleConfig>(path, EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.Warning.Should().Contain("解析失败", "外部文件被拒绝的原因必须可追溯");
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadFromFileAsync_PathIsDirectory_FallsBackToEmbeddedWithWarning()
        {
            using var dir = new TempDirectory();
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");

            // 目录路径不可作为文件读取（非致命异常）——必须降级为回退内嵌资源
            var result = await loader.LoadFromFileAsync<SampleConfig>(dir.Path, EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.Warning.Should().Contain("读取失败");
        }

        [Fact]
        public async Task LoadFromFileAsync_BlankPath_FallsBackToEmbeddedWithWarning()
        {
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");

            var result = await loader.LoadFromFileAsync<SampleConfig>("   ", EmbeddedName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.Warning.Should().NotBeNullOrEmpty("空白路径属调用方错误，回退原因必须可追溯");
        }

        [Fact]
        public async Task LoadFromFileAsync_BothSourcesUnavailable_ReturnsFailureWithBothReasons()
        {
            using var dir = new TempDirectory();
            var missingPath = System.IO.Path.Combine(dir.Path, "not_exist.json");
            var loader = CreateLoader(_ => null);

            var result = await loader.LoadFromFileAsync<SampleConfig>(missingPath, EmbeddedName);

            result.Success.Should().BeFalse();
            result.Value.Should().BeNull();
            result.SourceDisplay.Should().BeEmpty();
            result.Warning.Should().Contain(missingPath);
            result.Error.Should().Contain(missingPath, "硬失败原因须含外部来源原因");
            result.Error.Should().Contain(EmbeddedName, "硬失败原因须含内嵌来源原因");
        }

        [Fact]
        public async Task LoadFromFileAsync_NonUtf8File_ReportsEncodingWarningAndKeepsLoading()
        {
            using var dir = new TempDirectory();
            // GBK 字节 "没贴片"（0xC3BB 0xCCF9 0xC6AC）：按 UTF-8 解码得到 û + U+FFFD + Ƭ
            var gbkBytes = new byte[] { 0xC3, 0xBB, 0xCC, 0xF9, 0xC6, 0xAC };
            var json = "{\"Name\":\"" + Encoding.Latin1.GetString(gbkBytes) + "\"}";
            var path = dir.WriteFileRaw("sample.json", Encoding.Latin1.GetBytes(json));
            var loader = CreateLoader(_ => null);

            var result = await loader.LoadFromFileAsync<SampleConfig>(path, EmbeddedName);

            result.Success.Should().BeTrue("编码异常不阻断加载");
            result.Value!.Name.Should().Contain("\uFFFD", "非 UTF-8 中文按 UTF-8 解码必产生替换字符");
            result.EncodingWarning.Should().Contain("不是有效的 UTF-8");
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadFromFileAsync_CancelledToken_PropagatesOperationCanceledException()
        {
            using var dir = new TempDirectory();
            var path = dir.WriteFile("sample.json", "{\"Name\":\"external\"}");
            var loader = CreateLoader(_ => "{\"Name\":\"embedded\"}");
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var act = async () => await loader.LoadFromFileAsync<SampleConfig>(path, EmbeddedName, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>("取消必须向上传播，不得降级为加载失败（AGENTS 3.4）");
        }
    }
}