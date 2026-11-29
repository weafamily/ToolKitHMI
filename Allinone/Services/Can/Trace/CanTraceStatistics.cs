using System;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// 一次录制会话的统计快照。
    /// </summary>
    /// <param name="RecordedCount">成功写入文件的帧数</param>
    /// <param name="DroppedCount">因队列满或停止竞态被丢弃的帧数</param>
    /// <param name="FilePath">录制文件路径</param>
    /// <param name="Format">录制格式</param>
    /// <param name="Error">写入过程中的异常（正常结束时为 null）</param>
    public sealed record CanTraceStatistics(
        long RecordedCount,
        long DroppedCount,
        string? FilePath,
        CanTraceFormat Format,
        Exception? Error = null)
    {
        /// <summary>是否存在写入异常。</summary>
        public bool HasError => Error != null;
    }
}
