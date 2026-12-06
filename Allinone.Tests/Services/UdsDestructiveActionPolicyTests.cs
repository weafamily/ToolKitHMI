using FluentAssertions;
using Allinone.Services.Uds.Common;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 破坏性操作策略测试 — 确认 SID 覆盖范围与风险文案/请求预览。
    /// </summary>
    public class UdsDestructiveActionPolicyTests
    {
        [Theory]
        [InlineData(0x11)]
        [InlineData(0x14)]
        [InlineData(0x28)]
        [InlineData(0x2E)]
        [InlineData(0x31)]
        [InlineData(0x85)]
        [InlineData(0x34)]
        [InlineData(0x35)]
        [InlineData(0x36)]
        [InlineData(0x37)]
        [InlineData(0x87)]
        public void RequiresConfirmation_DestructiveServices_ReturnsTrue(byte sid)
        {
            UdsDestructiveActionPolicy.RequiresConfirmation(sid).Should().BeTrue();
        }

        [Theory]
        [InlineData(0x10)]
        [InlineData(0x19)]
        [InlineData(0x22)]
        [InlineData(0x23)]
        [InlineData(0x27)]
        [InlineData(0x2F)]
        [InlineData(0x3E)]
        public void RequiresConfirmation_ReadOnlyOrSessionServices_ReturnsFalse(byte sid)
        {
            UdsDestructiveActionPolicy.RequiresConfirmation(sid).Should().BeFalse();
        }

        [Fact]
        public void Describe_ClearAllDtc_MarksIrreversible()
        {
            var action = UdsDestructiveActionPolicy.Describe(
                0x14, null, null, new byte[] { 0xFF, 0xFF, 0xFF });

            action.IsIrreversible.Should().BeTrue();
            action.Warning.Should().Contain("所有 DTC");
            action.RequestPreview.Should().Be("14 FF FF FF");
        }

        [Fact]
        public void Describe_CommunicationControlDisable_WarnsAboutCommunication()
        {
            var action = UdsDestructiveActionPolicy.Describe(
                0x28, 0x01, null, new byte[] { 0x01 });

            action.Warning.Should().Contain("禁用");
            action.RequestPreview.Should().Be("28 01 01");
        }

        [Fact]
        public void Describe_WriteDataByIdentifier_IncludesDidAndPayloadInPreview()
        {
            var action = UdsDestructiveActionPolicy.Describe(
                0x2E, null, new byte[] { 0xF1, 0x90 }, new byte[] { 0xAA });

            action.RequestPreview.Should().Be("2E F1 90 AA");
            action.IsIrreversible.Should().BeTrue();
        }

        [Fact]
        public void Describe_RequestDownload_MarksIrreversibleAndIncludesPayloadPreview()
        {
            var action = UdsDestructiveActionPolicy.Describe(
                0x34, null, null, new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 });

            action.IsIrreversible.Should().BeTrue();
            action.Warning.Should().Contain("写入内存");
            action.RequestPreview.Should().Be("34 00 24 12 34 56 78 00 10");
        }

        [Fact]
        public void Describe_LinkControl_IncludesSubFunctionInPreview()
        {
            var action = UdsDestructiveActionPolicy.Describe(0x87, 0x03, null, null);

            action.Warning.Should().Contain("链路模式");
            action.RequestPreview.Should().Be("87 03");
        }

        [Fact]
        public void Describe_Batch_AppendsItemCount()
        {
            var action = UdsDestructiveActionPolicy.Describe(
                0x2E, null, null, null, batchItemCount: 12);

            action.Warning.Should().Contain("12 条请求");
        }
    }
}
