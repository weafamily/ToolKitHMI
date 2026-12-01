using System;
using System.Collections.Generic;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// 已加载的 DBC 数据库（不可变）。
    /// <para>
    /// 以（ID, 是否扩展帧）为键索引帧定义；扩展帧 ID 在 DBC 中可能带 bit31 标记，
    /// 解析阶段已统一规范化，查询侧只需按报文自身的扩展标志匹配。
    /// </para>
    /// </summary>
    public sealed class DbcDatabase
    {
        private readonly Dictionary<(uint Id, bool IsExtended), DbcFrame> _frames;

        /// <summary>数据库名（通常为 DBC 文件名）。</summary>
        public string Name { get; }

        /// <summary>帧定义数量。</summary>
        public int FrameCount => _frames.Count;

        /// <summary>全部帧定义（顺序不保证与文件一致）。</summary>
        public IReadOnlyCollection<DbcFrame> Frames => _frames.Values;

        /// <summary>数据库级属性（BA_ "属性名" 值;）：属性名 → 原始值文本。</summary>
        public IReadOnlyDictionary<string, string> Attributes { get; }

        /// <summary>数据库级注释（CM_ "文本";），无注释时为 null。</summary>
        public string? Description { get; }

        internal DbcDatabase(
            string name,
            Dictionary<(uint Id, bool IsExtended), DbcFrame> frames,
            IReadOnlyDictionary<string, string>? attributes = null,
            string? description = null)
        {
            Name = name ?? string.Empty;
            _frames = frames ?? throw new ArgumentNullException(nameof(frames));
            Attributes = attributes ?? new Dictionary<string, string>(0);
            Description = string.IsNullOrEmpty(description) ? null : description;
        }

        /// <summary>
        /// 按报文 ID 与扩展标志查找帧定义。
        /// <para>
        /// 精确匹配失败时做一次宽松回退：允许 DBC 声明与驱动上报的扩展标志不一致
        /// （部分 DBC 对低 ID 扩展帧未加 bit31 标记）。
        /// </para>
        /// </summary>
        public DbcFrame? FindFrame(uint id, bool isExtended)
        {
            if (_frames.TryGetValue((id, isExtended), out var frame))
                return frame;

            if (!isExtended && _frames.TryGetValue((id, true), out frame))
                return frame;

            if (isExtended && id <= 0x7FF && _frames.TryGetValue((id, false), out frame))
                return frame;

            return null;
        }

        /// <summary>尝试按报文查找并解码。</summary>
        public bool TryDecode(CanMessage message, out DbcFrame frame, out IReadOnlyList<DecodedSignal> signals)
        {
            frame = null!;
            signals = Array.Empty<DecodedSignal>();

            if (message == null)
                return false;

            var found = FindFrame(message.Id, message.IsExtended);
            if (found == null)
                return false;

            frame = found;
            signals = found.Decode(message);
            return signals.Count > 0;
        }
    }
}
