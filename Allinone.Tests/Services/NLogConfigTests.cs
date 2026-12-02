using System.IO;
using System.Linq;
using System.Xml.Linq;
using Allinone.Services.Logging;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P1-7：日志配置回归。
    /// 1) 默认只写 Info 及以上——逐帧/转发心跳等 Debug 日志不落盘，热路径不被日志拖慢；
    /// 2) 文件目标必须有大小滚动上限——长时间运行不会产生无限增长的单文件日志。
    /// </summary>
    public class NLogConfigTests
    {
        private static readonly XNamespace Ns = "http://www.nlog-project.org/schemas/NLog.xsd";

        private static XDocument LoadEmbeddedConfig()
        {
            var assembly = typeof(LogService).Assembly;
            using var stream = assembly.GetManifestResourceStream("NLog.config");
            stream.Should().NotBeNull("NLog.config 必须以 LogicalName=NLog.config 内嵌到主程序集");
            using var reader = new StreamReader(stream!);
            return XDocument.Parse(reader.ReadToEnd());
        }

        [Fact]
        public void EmbeddedConfig_DefaultsToInfoLevel()
        {
            var doc = LoadEmbeddedConfig();
            var rule = doc.Descendants(Ns + "logger").Should().ContainSingle().Subject;

            rule.Attribute("minlevel")?.Value.Should().Be("Info",
                "默认级别高于 Debug，逐帧诊断日志才不会落盘并挤占异步队列");
        }

        [Fact]
        public void EmbeddedConfig_FileTargetHasRollingLimit()
        {
            var doc = LoadEmbeddedConfig();
            var file = doc.Descendants(Ns + "target")
                .Single(t => (string?)t.Attribute("name") == "file");

            ((long?)file.Attribute("archiveAboveSize")).Should().BePositive("必须有单文件大小上限");
            ((int?)file.Attribute("maxArchiveFiles")).Should().BePositive("必须限制保留的归档文件数");
        }

        [Fact]
        public void NullLogService_DoesNotEnableDebug()
            => new NullLogService().IsDebugEnabled.Should().BeFalse(
                "空对象不输出日志，调用方据此跳过插值");
    }
}
