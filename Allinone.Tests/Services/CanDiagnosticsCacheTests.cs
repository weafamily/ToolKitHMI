using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Manager;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P1-1：Manager 诊断缓存（TTL + 单飞）。用 Mock 服务验证调用次数与并发合并，
    /// 不依赖真实驱动。
    /// </summary>
    public class CanDiagnosticsCacheTests
    {
        private readonly Mock<ICanService> _service = new(MockBehavior.Loose);
        private readonly Mock<ICanServiceFactory> _factory = new(MockBehavior.Loose);

        public CanDiagnosticsCacheTests()
        {
            // P2：诊断查询按能力位门控，缓存用例需要显式声明 BusUsage 才会转发驱动。
            _service.SetupGet(s => s.Capabilities).Returns(CanCapabilities.BusUsage);
            _factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(_service.Object);
        }

        [Fact]
        public async Task UnsupportedCapabilities_ReturnMinusOne_WithoutCallingDriver()
        {
            _service.SetupGet(s => s.Capabilities).Returns(CanCapabilities.ClassicCan);
            using var manager = new CanServiceManager(_factory.Object, null);

            (await manager.AsyncGetBusLoad(0)).Should().Be(-1d,
                "未声明 BusUsage 时必须返回 -1");
            (await manager.AsyncGetErrorFrameCount(0)).Should().Be(-1L,
                "未声明 ErrorFrameCount 时必须返回 -1");
            _service.Verify(s => s.AsyncGetBusLoad(0, It.IsAny<CancellationToken>()), Times.Never,
                "未声明能力位时不得查询驱动");
            _service.Verify(s => s.AsyncGetErrorFrameCount(0, It.IsAny<CancellationToken>()), Times.Never,
                "未声明能力位时不得查询驱动");
        }

        [Fact]
        public async Task ErrorFrameCount_DeclaredCapability_ForwardsToDriver()
        {
            _service.SetupGet(s => s.Capabilities).Returns(CanCapabilities.ErrorFrameCount);
            _service.Setup(s => s.AsyncGetErrorFrameCount(0, It.IsAny<CancellationToken>()))
                .ReturnsAsync(7L);
            using var manager = new CanServiceManager(_factory.Object, null);

            (await manager.AsyncGetErrorFrameCount(0)).Should().Be(7L);
        }

        [Fact]
        public async Task ConcurrentRequests_ShareSingleSample_AndResultIsCached()
        {
            var calls = 0;
            var gate = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            _service.Setup(s => s.AsyncGetBusLoad(0, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    Interlocked.Increment(ref calls);
                    return gate.Task;
                });

            using var manager = new CanServiceManager(
                _factory.Object, null, TimeSpan.FromSeconds(30));

            var first = manager.AsyncGetBusLoad(0);
            var second = manager.AsyncGetBusLoad(0);

            calls.Should().Be(1, "并发请求应共享同一次采样");

            gate.SetResult(42.5);
            (await first).Should().Be(42.5);
            (await second).Should().Be(42.5);

            (await manager.AsyncGetBusLoad(0)).Should().Be(42.5);
            calls.Should().Be(1, "TTL 内应直接返回缓存，不再调用驱动");
        }

        [Fact]
        public async Task TtlZero_AlwaysResamples()
        {
            var calls = 0;
            _service.Setup(s => s.AsyncGetBusLoad(0, It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromResult((double)Interlocked.Increment(ref calls)));

            using var manager = new CanServiceManager(
                _factory.Object, null, TimeSpan.Zero);

            (await manager.AsyncGetBusLoad(0)).Should().Be(1);
            (await manager.AsyncGetBusLoad(0)).Should().Be(2);
            calls.Should().Be(2);
        }

        [Fact]
        public async Task SampleFailure_IsNotCached_NextRequestRetries()
        {
            var fail = true;
            _service.Setup(s => s.AsyncGetBusLoad(0, It.IsAny<CancellationToken>()))
                .Returns(() => fail
                    ? Task.FromException<double>(new InvalidOperationException("boom"))
                    : Task.FromResult(66.0));

            using var manager = new CanServiceManager(
                _factory.Object, null, TimeSpan.FromSeconds(30));

            var act = async () => await manager.AsyncGetBusLoad(0);
            await act.Should().ThrowAsync<InvalidOperationException>();

            fail = false;
            (await manager.AsyncGetBusLoad(0)).Should().Be(66.0);
        }

        [Fact]
        public async Task CallerCancellation_DoesNotCancelSharedSample()
        {
            var calls = 0;
            var gate = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            _service.Setup(s => s.AsyncGetBusLoad(0, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    Interlocked.Increment(ref calls);
                    return gate.Task;
                });

            using var manager = new CanServiceManager(
                _factory.Object, null, TimeSpan.FromSeconds(30));

            var first = manager.AsyncGetBusLoad(0);
            using var cts = new CancellationTokenSource();
            var second = manager.AsyncGetBusLoad(0, cts.Token);

            cts.Cancel();
            var act = async () => await second;
            await act.Should().ThrowAsync<OperationCanceledException>();

            gate.SetResult(12.0);
            (await first).Should().Be(12.0);
            calls.Should().Be(1);
        }
    }
}
