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
    /// 覆盖：外部文件命中、外部文件缺失回退内嵌、外部文件损坏回退内嵌、
    /// 两种来源均不可用、非 UTF-8 编码告警、非致命读取异常降级、致命异常重抛、取消传播。
    /// </summary>
    public class JsonConfigLoaderTests
    {
        private const string EmbeddedName = "Files.sample.json";
        private const string ExternalName = "sample.json";

        /// <summary>测试用临时运行目录（每用例独立，避免并行相互污染）。</summary>
        private sealed class TempBaseDirectory : IDisposable
        {
            /// <summary>临时目录绝对路径（模拟应用运行目录）</summary>
            public string Path { get; }

            public TempBaseDirectory()
            {
                Path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "AllinoneJsonCfg_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(System.IO.Path.Combine(Path, "Files"));
            }

            /// <summary>以 UTF-8 写入外部覆盖文件 Files\{fileName}，返回绝对路径。</summary>
            public string WriteExternalFile(string fileName, string content)
            {
                var path = System.IO.Path.Combine(Path, "Files", fileName);
                File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
                return path;
            }

            /// <summary>以原始字节写入外部覆盖文件（模拟 GBK/ANSI 保存的配置）。</summary>
            public void WriteExternalFileRaw(string fileName, byte[] bytes)
                => File.WriteAllBytes(System.IO.Path.Combine(Path, "Files", fileName), bytes);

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

        private static JsonConfigLoader CreateLoader(TempBaseDirectory dir, Func<string, string?>? embeddedReader)
            => new(embeddedReader, dir.Path);

        [Fact]
        public async Task LoadAsync_ExternalFileHit_ReturnsExternalValueWithAbsolutePath()
        {
            using var dir = new TempBaseDirectory();
            var expectedPath = dir.WriteExternalFile(ExternalName, "{\"Name\":\"external\",\"Items\":[1,2]}");
            var loader = CreateLoader(dir, _ => "{\"Name\":\"embedded\"}");

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("external");
            result.Value.Items.Should().BeEquivalentTo(new[] { 1, 2 });
            result.SourceDisplay.Should().Be(expectedPath, "外部文件命中时来源为绝对路径");
            result.Warning.Should().BeNull();
            result.EncodingWarning.Should().BeNull();
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadAsync_ExternalFileMissing_FallsBackToEmbeddedResource()
        {
            using var dir = new TempBaseDirectory();
            string? requestedResource = null;
            var loader = CreateLoader(dir, name =>
            {
                requestedResource = name;
                return "{\"Name\":\"embedded\"}";
            });

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.SourceDisplay.Should().Be($"内嵌资源 {EmbeddedName}");
            result.Warning.Should().BeNull("外部文件不存在属正常兜底路径，不算软失败");
            requestedResource.Should().Be(EmbeddedName);
        }

        [Fact]
        public async Task LoadAsync_ExternalFileInvalidJson_FallsBackToEmbeddedWithWarning()
        {
            using var dir = new TempBaseDirectory();
            dir.WriteExternalFile(ExternalName, "{ 非法 JSON");
            var loader = CreateLoader(dir, _ => "{\"Name\":\"embedded\"}");

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeTrue();
            result.Value!.Name.Should().Be("embedded");
            result.Warning.Should().Contain("解析失败", "外部文件被拒绝的原因必须可追溯");
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadAsync_BothSourcesUnavailable_ReturnsFailureWithError()
        {
            using var dir = new TempBaseDirectory();
            var loader = CreateLoader(dir, _ => null);

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeFalse();
            result.Value.Should().BeNull();
            result.SourceDisplay.Should().BeEmpty();
            result.Error.Should().Contain(EmbeddedName, "失败原因需指明不可用的内嵌资源");
        }

        [Fact]
        public async Task LoadAsync_NonUtf8ExternalFile_ReportsEncodingWarningAndKeepsLoading()
        {
            using var dir = new TempBaseDirectory();
            // GBK 字节 "没贴片"（0xC3BB 0xCCF9 0xC6AC）：按 UTF-8 解码得到 û + U+FFFD + Ƭ
            var gbkBytes = new byte[] { 0xC3, 0xBB, 0xCC, 0xF9, 0xC6, 0xAC };
            var json = "{\"Name\":\"" + Encoding.Latin1.GetString(gbkBytes) + "\"}";
            dir.WriteExternalFileRaw(ExternalName, Encoding.Latin1.GetBytes(json));
            var loader = CreateLoader(dir, _ => null);

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeTrue("编码异常不阻断加载");
            result.Value!.Name.Should().Contain("\uFFFD", "非 UTF-8 中文按 UTF-8 解码必产生替换字符");
            result.EncodingWarning.Should().Contain("不是有效的 UTF-8");
            result.Error.Should().BeNull();
        }

        [Fact]
        public async Task LoadAsync_EmbeddedReaderThrowsNonFatal_ReturnsFailureWithoutThrowing()
        {
            using var dir = new TempBaseDirectory();
            var loader = CreateLoader(dir, _ => throw new IOException("资源流损坏"));

            var result = await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            result.Success.Should().BeFalse();
            result.Error.Should().Contain("读取失败");
        }

        [Fact]
        public async Task LoadAsync_EmbeddedReaderThrowsFatal_Rethrows()
        {
            using var dir = new TempBaseDirectory();
            var loader = CreateLoader(dir, _ => throw new OutOfMemoryException());

            var act = async () => await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName);

            await act.Should().ThrowAsync<OutOfMemoryException>("致命异常不得被吞没（AGENTS 5.2）");
        }

        [Fact]
        public async Task LoadAsync_CancelledToken_PropagatesOperationCanceledException()
        {
            using var dir = new TempBaseDirectory();
            dir.WriteExternalFile(ExternalName, "{\"Name\":\"external\"}");
            var loader = CreateLoader(dir, _ => "{\"Name\":\"embedded\"}");
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var act = async () => await loader.LoadAsync<SampleConfig>(EmbeddedName, ExternalName, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>("取消必须向上传播，不得降级为加载失败（AGENTS 3.4）");
        }
    }
}