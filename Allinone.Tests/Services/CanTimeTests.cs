using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 时间工具契约：墙钟时间必须是微秒精度，不能按毫秒取整。
    /// 驱动（Kvaser 10µs / TOSUN 1µs）与 BLF（10µs）都依赖该精度。
    /// </summary>
    public class CanTimeTests
    {
        [Theory]
        [InlineData(0, 0)]              // 纪元
        [InlineData(10, 1)]             // 1µs = 10 × 100ns
        [InlineData(15, 1)]             // 1.5µs 截断为 1µs
        [InlineData(19, 1)]
        [InlineData(20, 2)]
        [InlineData(10_000, 1_000)]     // 1ms
        public void ToUnixMicroseconds_IsMicrosecondExact(long ticksOffset, long expectedMicros)
        {
            var value = DateTimeOffset.UnixEpoch.AddTicks(ticksOffset);

            CanTime.ToUnixMicroseconds(value).Should().Be(expectedMicros);
        }

        [Fact]
        public void ToUnixMicroseconds_PreservesSubMillisecondOfRealTimestamp()
        {
            // 2024-01-01T00:00:00.000150Z：旧实现会得到整毫秒，丢 150µs。
            var value = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1_500);

            long micros = CanTime.ToUnixMicroseconds(value);

            micros.Should().Be(1_704_067_200_000_000L + 150);
        }

        [Fact]
        public void NowUnixMicroseconds_IsCloseToUtcNow()
        {
            long before = CanTime.ToUnixMicroseconds(DateTimeOffset.UtcNow);
            long actual = CanTime.NowUnixMicroseconds();
            long after = CanTime.ToUnixMicroseconds(DateTimeOffset.UtcNow);

            actual.Should().BeGreaterThanOrEqualTo(before - 1);
            actual.Should().BeLessThanOrEqualTo(after + 1);
        }

        [Fact]
        public void NowUnixMicroseconds_DoesNotCollapseToMillisecondGrid()
        {
            // Windows FILETIME 的分辨率优于 1ms；只要有一次采样的微秒余数非 0，
            // 就证明没有退化为 ToUnixTimeMilliseconds()*1000。
            bool sawSubMillisecond = false;
            for (int i = 0; i < 512 && !sawSubMillisecond; i++)
            {
                sawSubMillisecond = CanTime.NowUnixMicroseconds() % 1000 != 0;
            }

            sawSubMillisecond.Should().BeTrue();
        }
    }
}
