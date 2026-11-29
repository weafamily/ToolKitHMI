namespace Allinone.Services.Can.Trace
{
    /// <summary>Trace 录制文件格式。</summary>
    public enum CanTraceFormat
    {
        /// <summary>CSV（带表头，含方向/解码信号，便于 Excel 分析）。</summary>
        Csv = 0,

        /// <summary>candump -L 兼容文本（可被 canplayer 回放）。</summary>
        Candump = 1,

        /// <summary>Vector ASCII 日志（CANoe/CANalyzer 可读的文本格式）。</summary>
        Asc = 2,

        /// <summary>Vector Binary Logging Format（二进制，CANoe/CANalyzer 原生格式）。</summary>
        Blf = 3,
    }
}
