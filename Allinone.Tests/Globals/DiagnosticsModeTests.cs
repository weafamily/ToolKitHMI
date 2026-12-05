using System;
using Allinone.Globals;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>Release 诊断日志开关解析测试。</summary>
    public sealed class DiagnosticsModeTests
    {
        [Theory]
        [InlineData("--diagnostics")]
        [InlineData("--DIAGNOSTICS")]
        public void IsEnabled_CommandLineFlag_ReturnsTrue(string arg)
            => DiagnosticsMode.IsEnabled(new[] { "Allinone.exe", arg }, null).Should().BeTrue();

        [Theory]
        [InlineData("1")]
        [InlineData("true")]
        [InlineData("TRUE")]
        [InlineData("yes")]
        [InlineData("on")]
        public void IsEnabled_EnvironmentValue_ReturnsTrue(string value)
            => DiagnosticsMode.IsEnabled(Array.Empty<string>(), value).Should().BeTrue();

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("0")]
        [InlineData("false")]
        [InlineData("off")]
        public void IsEnabled_NoDiagnosticsSignal_ReturnsFalse(string? value)
            => DiagnosticsMode.IsEnabled(Array.Empty<string>(), value).Should().BeFalse();

        [Fact]
        public void IsEnabled_NullArgs_ReturnsFalse()
            => DiagnosticsMode.IsEnabled(null, null).Should().BeFalse();
    }
}
