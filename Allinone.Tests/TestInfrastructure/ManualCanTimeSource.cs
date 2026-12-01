using Allinone.Services.Can.Common;

namespace Allinone.Tests.TestInfrastructure
{
    /// <summary>
    /// 可手工推进的假时钟：用于验证时间戳映射、Trace 精度等与真实时间无关的逻辑。
    /// </summary>
    public sealed class ManualCanTimeSource : ICanTimeSource
    {
        public long MonotonicUs { get; set; }

        public long WallClockUs { get; set; }

        public void Advance(long microseconds)
        {
            MonotonicUs += microseconds;
            WallClockUs += microseconds;
        }
    }
}
