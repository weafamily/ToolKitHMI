using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Excel;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// RteTypeParserService 并发回归测试（P0-11 修复）。
    /// 服务为 Singleton——旧实现的可变实例字段 _typedefs 在并发解析时相互覆写，
    /// 导致 typedef 别名链解析错乱（BaseType 误判为 StructType）。
    /// 修复后 typedef 字典为解析局部状态，并发解析互不串扰。
    /// </summary>
    public class RteTypeParserServiceTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly RteTypeParserService _service;
        private readonly string _fileA;
        private readonly string _fileB;

        public RteTypeParserServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "Allinone_RteType_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _service = new RteTypeParserService(new Mock<ILogService>(MockBehavior.Loose).Object);

            // 文件 A：StructA 的字段类型 AliasA 能经 typedef 链解析到 uint8 → 应为 BaseType
            _fileA = WriteTemp("type_a.h", @"
typedef uint8 AliasA;
typedef struct
{
    UInt8 Cnt;
    AliasA Value;
} StructA;
");

            // 文件 B：StructB 的字段类型 AliasB 能经 typedef 链解析到 uint16 → 应为 BaseType
            // AliasB 与 AliasA 不同名——旧实现并发解析时字典被互相重置，导致 IsBaseType 找不到别名
            _fileB = WriteTemp("type_b.h", @"
typedef uint16 AliasB;
typedef struct
{
    UInt8 Cnt;
    AliasB Value;
} StructB;
");
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private string WriteTemp(string name, string content)
        {
            var path = Path.Combine(_tempDir, name);
            File.WriteAllText(path, content);
            return path;
        }

        [Fact]
        public async Task ConcurrentParse_DifferentFiles_ResultsNotCrossContaminated()
        {
            // 同一 Singleton 实例并发解析两个不同文件（模拟多页面/多线程场景）
            for (int i = 0; i < 10; i++)
            {
                var results = await Task.WhenAll(
                    _service.ParseRteTypeAsync(_fileA),
                    _service.ParseRteTypeAsync(_fileB));

                var resultA = results[0];
                var resultB = results[1];

                // StructA 必须按文件 A 的 typedef 链判定为 BaseType（不被文件 B 的字典重置干扰）
                resultA["StructA"].Category.Should().Be(RteStructCategory.BaseType,
                    "文件 A 的 AliasA→uint8 链必须生效（第 {i} 轮）");
                // StructB 必须按文件 B 的 typedef 链判定为 BaseType
                resultB["StructB"].Category.Should().Be(RteStructCategory.BaseType,
                    "文件 B 的 AliasB→uint16 链必须生效（第 {i} 轮）");
            }
        }

        [Fact]
        public async Task Parse_MissingFile_ReturnsEmpty()
        {
            var result = await _service.ParseRteTypeAsync(Path.Combine(_tempDir, "missing.h"));
            result.Should().BeEmpty();
        }

        [Fact]
        public async Task Parse_SingleFile_TypedefChainResolves()
        {
            var result = await _service.ParseRteTypeAsync(_fileA);
            result.Should().ContainKey("StructA");
            result["StructA"].Category.Should().Be(RteStructCategory.BaseType);
            result["StructA"].HasCnt.Should().BeTrue();
            result["StructA"].DataFields.Should().ContainSingle(f => f.Name == "Value");
        }
    }
}
