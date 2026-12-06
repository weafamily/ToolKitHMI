using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Allinone.Services.Uds.Abstractions;
using FluentAssertions;
using Xunit;
using Xunit.Sdk;

namespace Allinone.Tests.Services
{
    /// <summary>0x31 0x03 轮询逻辑的确定性测试（无需台架）。</summary>
    public sealed class RoutineResultPollerTests
    {
        [Fact]
        public async Task PollAsync_BusyNrcThenSuccess_RetriesUntilPositiveResponse()
        {
            var results = new Queue<UdsServiceResult>(new[]
            {
                UdsServiceResult.NrcError(0x31, 0x21),
                UdsServiceResult.NrcError(0x31, 0x22),
                UdsServiceResult.SuccessResult(0x31, "完成", "71 03 FF 00")
            });
            int calls = 0;

            await RoutineResultPoller.PollAsync(
                () =>
                {
                    calls++;
                    return Task.FromResult(results.Dequeue());
                },
                intervalMs: 1,
                timeoutMs: 2000);

            calls.Should().Be(3);
            results.Should().BeEmpty();
        }

        [Fact]
        public async Task PollAsync_NonBusyNrc_FailsImmediately()
        {
            int calls = 0;
            Func<Task> act = () => RoutineResultPoller.PollAsync(
                () =>
                {
                    calls++;
                    return Task.FromResult(UdsServiceResult.NrcError(0x31, 0x31));
                },
                intervalMs: 1,
                timeoutMs: 2000);

            await act.Should().ThrowAsync<XunitException>()
                .WithMessage("*0x31 0x03*0x31*");

            calls.Should().Be(1);
        }

        [Fact]
        public async Task PollAsync_AlwaysBusy_TimesOut()
        {
            int calls = 0;
            Func<Task> act = () => RoutineResultPoller.PollAsync(
                () =>
                {
                    calls++;
                    return Task.FromResult(UdsServiceResult.NrcError(0x31, 0x21));
                },
                intervalMs: 10,
                timeoutMs: 50);

            await act.Should().ThrowAsync<XunitException>()
                .WithMessage("*轮询超时*");

            calls.Should().BeGreaterThanOrEqualTo(2);
        }

        [Fact]
        public async Task PollAsync_InvalidArguments_Throws()
        {
            await FluentActions.Awaiting(() => RoutineResultPoller.PollAsync(
                    () => Task.FromResult(UdsServiceResult.NrcError(0x31, 0x21)),
                    intervalMs: 0,
                    timeoutMs: 100))
                .Should().ThrowAsync<ArgumentOutOfRangeException>();

            await FluentActions.Awaiting(() => RoutineResultPoller.PollAsync(
                    () => Task.FromResult(UdsServiceResult.NrcError(0x31, 0x21)),
                    intervalMs: 100,
                    timeoutMs: 10))
                .Should().ThrowAsync<ArgumentOutOfRangeException>();
        }
    }
}
