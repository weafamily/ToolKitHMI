using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Excel.Common;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// SourceSignalMappingService 测试：验证文件夹递归展开、整标识符匹配（避免子串误命中），
    /// 以及无源文件时的全未映射兜底。
    /// </summary>
    public class SourceSignalMappingServiceTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly List<string> _tempDirs = new();

        [Fact]
        public async Task ScanAsync_FolderContainingSourceFiles_MarksReferencedSignalAsMapped()
        {
            var dir = CreateTempDir();
            WriteSource(dir, "sample.c", "void Runnable(void){ Rte_Read_VtINP_EPRM_DoorLockSts_struct(&val); }");
            var svc = new SourceSignalMappingService(_logMock.Object);

            var split = BuildSplitResult(
                ("VtINP_EPRM_DoorLockSts_struct", SignalType.Input),
                ("VtOUT_NotReferenced_struct", SignalType.Output));

            var result = await svc.ScanAsync(split, new[] { dir });

            // 正向：出现在源码中的信号被映射，未出现的不映射
            result.MappedCount.Should().Be(1);
            result.UnmappedCount.Should().Be(1);

            var mapped = result.Records.Find(r => r.SignalName == "VtINP_EPRM_DoorLockSts_struct");
            mapped.Should().NotBeNull();
            mapped!.IsMapped.Should().BeTrue();
            mapped.MatchCount.Should().BeGreaterThan(0);
            Path.GetFileName(mapped.FirstMatchedFile).Should().Be("sample.c");

            var unmapped = result.Records.Find(r => r.SignalName == "VtOUT_NotReferenced_struct");
            unmapped!.IsMapped.Should().BeFalse();
            unmapped.FirstMatchedFile.Should().BeEmpty();
        }

        [Fact]
        public async Task ScanAsync_SourceHasLongerIdentifier_DoesNotFalseMatchSubstring()
        {
            var dir = CreateTempDir();
            WriteSource(dir, "sample.h", "extern int DoorLock;");
            var svc = new SourceSignalMappingService(_logMock.Object);

            // 反向：源码标识符为 DoorLock，信号名 Door 只是其子串 → 不得误判为映射
            var split = BuildSplitResult(
                ("Door", SignalType.Input),
                ("DoorLock", SignalType.Output));

            var result = await svc.ScanAsync(split, new[] { dir });

            result.Records.Find(r => r.SignalName == "Door")!.IsMapped.Should().BeFalse();
            result.Records.Find(r => r.SignalName == "DoorLock")!.IsMapped.Should().BeTrue();
        }

        [Fact]
        public async Task ScanAsync_NoSourceFiles_ReturnsAllUnmapped()
        {
            var svc = new SourceSignalMappingService(_logMock.Object);
            var split = BuildSplitResult(("VtINP_Whatever_struct", SignalType.Input));

            // 空集合：不抛异常，结果为全未映射
            var result = await svc.ScanAsync(split, Array.Empty<string>());

            result.Records.Should().HaveCount(1);
            result.MappedCount.Should().Be(0);
            result.UnmappedCount.Should().Be(1);
        }

        private static CddSignalSplitResult BuildSplitResult(params (string Name, SignalType Type)[] signals)
        {
            var records = new List<CddSignalRecord>();
            foreach (var (name, type) in signals)
            {
                records.Add(new CddSignalRecord
                {
                    SignalType = type,
                    CddModule = "CDD_E2",
                    SignalName = name,
                    DataType = "UINT8",
                    Description = name
                });
            }

            return new CddSignalSplitResult(records);
        }

        private string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), $"cdd_map_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            _tempDirs.Add(dir);
            return dir;
        }

        /// <summary>以 UTF-8（无 BOM）写入源文件，符合全仓编码约定。</summary>
        private static void WriteSource(string dir, string fileName, string content)
        {
            File.WriteAllText(Path.Combine(dir, fileName), content, new UTF8Encoding(false));
        }

        public void Dispose()
        {
            foreach (var d in _tempDirs)
            {
                try
                {
                    if (Directory.Exists(d)) Directory.Delete(d, recursive: true);
                }
                catch (IOException)
                {
                    // 临时目录清理失败不影响测试结果
                }
            }

            GC.SuppressFinalize(this);
        }
    }
}
