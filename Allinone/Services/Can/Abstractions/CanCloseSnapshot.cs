using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions;

/// <summary>一次关闭的不可变快照。Elapsed 为本次尝试耗时，失败保留原始异常。</summary>
public sealed record CanCloseSnapshot(CanHardwareType Hardware, int Channel, long Generation,
    CanCloseStage Stage, TimeSpan Elapsed, Exception? Error = null);
