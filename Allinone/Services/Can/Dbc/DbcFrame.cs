using System;
using System.Collections.Generic;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// DBC 帧定义（不可变）。
    /// <para>
    /// 负责按信号列表解码一帧，并处理多路复用：
    /// 先解出选择器（M），再只解码与选择器值匹配的 mX 信号；
    /// 若信号声明了 SG_MUL_VAL_ 扩展复用，则按引用选择器的取值范围判定有效性。
    /// </para>
    /// </summary>
    public sealed class DbcFrame
    {
        private readonly DbcSignal? _multiplexer;

        /// <summary>CAN ID（标准帧 11 位 / 扩展帧 29 位）。</summary>
        public uint Id { get; }

        /// <summary>是否扩展帧（29 位 ID）。</summary>
        public bool IsExtended { get; }

        /// <summary>帧名。</summary>
        public string Name { get; }

        /// <summary>DBC 声明的数据长度（字节）。</summary>
        public int Dlc { get; }

        /// <summary>发送节点（原始文本）。</summary>
        public string Transmitter { get; }

        /// <summary>信号定义（按 DBC 文件顺序）。</summary>
        public IReadOnlyList<DbcSignal> Signals { get; }

        /// <summary>帧注释（CM_ BO_），无注释时为 null。</summary>
        public string? Comment { get; }

        /// <summary>帧属性（BA_ "属性名" BO_ ...）：属性名 → 原始值文本。</summary>
        public IReadOnlyDictionary<string, string> Attributes { get; }

        private static readonly IReadOnlyDictionary<string, string> EmptyAttributes =
            new Dictionary<string, string>(0);

        /// <summary>创建帧定义。</summary>
        public DbcFrame(
            uint id,
            bool isExtended,
            string name,
            int dlc,
            string transmitter,
            IReadOnlyList<DbcSignal> signals,
            string? comment = null,
            IReadOnlyDictionary<string, string>? attributes = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("帧名不能为空", nameof(name));
            if (dlc < 0 || dlc > 64)
                throw new ArgumentOutOfRangeException(nameof(dlc), "帧长度须在 0~64 之间");

            Id = id;
            IsExtended = isExtended;
            Name = name;
            Dlc = dlc;
            Transmitter = transmitter ?? string.Empty;
            Signals = signals ?? Array.Empty<DbcSignal>();
            Comment = string.IsNullOrEmpty(comment) ? null : comment;
            Attributes = attributes ?? EmptyAttributes;

            foreach (var signal in Signals)
            {
                if (signal.IsMultiplexer)
                {
                    _multiplexer = signal;
                    break;
                }
            }
        }

        /// <summary>
        /// 解码一帧。数据长度不足的信号会被跳过（不抛异常）。
        /// </summary>
        /// <param name="message">收到的报文</param>
        /// <returns>解码出的信号列表；无可用信号时返回空列表</returns>
        public IReadOnlyList<DecodedSignal> Decode(CanMessage message)
        {
            if (message == null || message.Data.Length == 0 || Signals.Count == 0)
                return Array.Empty<DecodedSignal>();

            ReadOnlySpan<byte> data = message.Data.Span;

            // 先解出所有选择器（含嵌套复用的 mX M），供扩展多路复用（SG_MUL_VAL_）按名查找。
            Dictionary<string, double>? multiplexerValues = null;
            foreach (var candidate in Signals)
            {
                if (!candidate.IsMultiplexer || !candidate.TryDecode(data, out double raw))
                    continue;

                (multiplexerValues ??= new Dictionary<string, double>(StringComparer.Ordinal))[candidate.Name] = raw;
            }

            int? multiplexerValue = null;
            if (_multiplexer != null
                && multiplexerValues != null
                && multiplexerValues.TryGetValue(_multiplexer.Name, out double rawMuxValue)
                && rawMuxValue >= int.MinValue && rawMuxValue <= int.MaxValue)
            {
                multiplexerValue = (int)rawMuxValue;
            }

            var decoded = new List<DecodedSignal>(Signals.Count);
            foreach (var signal in Signals)
            {
                // 多路复用信号：只有选择器条件满足时才解码；选择器本身始终解码
                if (!signal.IsMultiplexer
                    && !IsSignalActive(signal, multiplexerValue, multiplexerValues))
                {
                    continue;
                }

                if (!signal.TryDecode(data, out double rawValue))
                    continue;

                double physicalValue = signal.ToPhysicalValue(rawValue);
                signal.TryGetValueText(rawValue, out string valueText);

                decoded.Add(new DecodedSignal(
                    Name,
                    signal.Name,
                    rawValue,
                    physicalValue,
                    signal.Unit,
                    string.IsNullOrEmpty(valueText) ? null : valueText));
            }

            return decoded;
        }

        /// <summary>
        /// 判定信号在当前选择器值下是否有效：
        /// SG_MUL_VAL_ 范围优先；否则按 DBC 的 mX 单值匹配；两者都没有则始终有效。
        /// </summary>
        private static bool IsSignalActive(
            DbcSignal signal,
            int? multiplexerValue,
            IReadOnlyDictionary<string, double>? multiplexerValues)
        {
            if (signal.HasExtendedMultiplexing)
            {
                if (multiplexerValues == null
                    || !multiplexerValues.TryGetValue(signal.MultiplexerSignalName!, out double raw))
                {
                    return false;
                }

                if (raw != Math.Truncate(raw) || raw < long.MinValue || raw > long.MaxValue)
                    return false;

                long value = (long)raw;
                foreach (var range in signal.MultiplexerRanges)
                {
                    if (range.Contains(value))
                        return true;
                }

                return false;
            }

            if (signal.MultiplexerValue.HasValue)
                return multiplexerValue.HasValue && multiplexerValue.Value == signal.MultiplexerValue.Value;

            return true;
        }
    }
}
