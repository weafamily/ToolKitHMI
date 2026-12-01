using System;
using System.Collections.Generic;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// DBC 帧定义（不可变）。
    /// <para>
    /// 负责按信号列表解码一帧，并处理多路复用：
    /// 先解出选择器（M），再只解码与选择器值匹配的 mX 信号。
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

        /// <summary>创建帧定义。</summary>
        public DbcFrame(
            uint id,
            bool isExtended,
            string name,
            int dlc,
            string transmitter,
            IReadOnlyList<DbcSignal> signals)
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

            int? multiplexerValue = null;
            if (_multiplexer != null
                && _multiplexer.TryDecode(message.Data.Span, out double rawMuxValue)
                && rawMuxValue >= int.MinValue && rawMuxValue <= int.MaxValue)
            {
                multiplexerValue = (int)rawMuxValue;
            }

            var decoded = new List<DecodedSignal>(Signals.Count);
            foreach (var signal in Signals)
            {
                // 多路复用信号：只有选择器值匹配时才解码；选择器本身始终解码
                if (!signal.IsMultiplexer
                    && signal.MultiplexerValue.HasValue
                    && (!multiplexerValue.HasValue || multiplexerValue.Value != signal.MultiplexerValue.Value))
                {
                    continue;
                }

                if (!signal.TryDecode(message.Data.Span, out double rawValue))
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
    }
}
