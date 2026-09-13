using System;
using System.Globalization;
using Prism.Mvvm;
using Allinone.Services.HwaIoGen;

namespace Allinone.Models.Can
{
    /// <summary>
    /// 帧映射手动修正单元格（帧序号 + 可编辑 CAN ID 文本）。
    /// 由 ViewModel 在刷新预览行时构造；
    /// Text 变更时自行解析并经 <see cref="Edited"/> 回调通知 VM 更新覆盖表。
    /// </summary>
    public class CanIdFrameCell : BindableBase
    {
        private string _text;
        private bool _isManual;
        private bool _hasValidationIssue;

        /// <summary>文本解析结果；非法格式或超出 [0x000, 0x7FF] 时为 null。</summary>
        public int? ParsedValue { get; private set; }

        /// <summary>
        /// 构造单元格。
        /// </summary>
        /// <param name="frameIndex">帧序号（0 起）</param>
        /// <param name="computedValue">按基址+方向计算的默认 CAN ID</param>
        /// <param name="manualValue">手动修正值；null 表示未修正（显示计算值）</param>
        /// <param name="edited">文本编辑回调（VM 用于维护覆盖表与校验状态）</param>
        public CanIdFrameCell(int frameIndex, int computedValue, int? manualValue, Action<CanIdFrameCell>? edited)
        {
            FrameIndex = frameIndex;
            ComputedValue = computedValue;
            int initial = manualValue ?? computedValue;
            _text = string.Format(CultureInfo.InvariantCulture, "0x{0:X3}", initial);
            _isManual = manualValue.HasValue && manualValue.Value != computedValue;
            ParsedValue = initial;
            Edited = edited;
        }

        /// <summary>帧序号（0 起，与生成器帧号一致）</summary>
        public int FrameIndex { get; }

        /// <summary>按基址+方向计算的默认 CAN ID（未修正时的回退值）</summary>
        public int ComputedValue { get; }

        /// <summary>编辑回调（弱引用语义：仅会话内由 VM 注入，不参与序列化）</summary>
        private Action<CanIdFrameCell>? Edited { get; }

        /// <summary>帧标签前缀（如 "帧00="），与可编辑 ID 文本组合为一个原子单元格。</summary>
        public string FrameLabel => string.Format(CultureInfo.InvariantCulture, "帧{0:D2}=", FrameIndex);

        /// <summary>可编辑的 CAN ID 文本（如 "0x5FF"）；支持 0x/&amp;h 前缀或纯十六进制。</summary>
        public string Text
        {
            get => _text;
            set
            {
                if (SetProperty(ref _text, value))
                    OnTextChanged();
            }
        }

        /// <summary>当前文本是否为合法 CAN ID（十六进制可解析且在 [0x000, 0x7FF]）。
        /// 文本变更时经 <see cref="OnTextChanged"/> 触发变更通知，供 VM 校验链
        /// （CanIdErrorText / 帧ID校验报告）消费；UI 红色错误反馈由 CanIdFrameIdValidationBehavior
        /// 以同一校验口径独立驱动（与触发器解耦，二者同源于 HwaCanIdConfig）。</summary>
        public bool IsValid =>
            HwaCanIdConfig.TryParseCanIdHex(Text, out int v) &&
            v >= HwaCanIdConfig.MinCanId && v <= HwaCanIdConfig.MaxCanId;

        /// <summary>是否手动修正（解析值 ≠ 计算值时为 true，UI 高亮显示）。</summary>
        public bool IsManual
        {
            get => _isManual;
            private set => SetProperty(ref _isManual, value);
        }

        /// <summary>帧 ID 校验发现该帧与其他帧重复分配同一 CAN ID（合法但冲突），UI 橙色高亮提醒。
        /// 由 ViewModel 校验链路设置/重置，编辑文本后随校验失效一并清除。</summary>
        public bool HasValidationIssue
        {
            get => _hasValidationIssue;
            internal set => SetProperty(ref _hasValidationIssue, value);
        }

        private void OnTextChanged()
        {
            if (HwaCanIdConfig.TryParseCanIdHex(Text, out int value) &&
                value >= HwaCanIdConfig.MinCanId && value <= HwaCanIdConfig.MaxCanId)
            {
                ParsedValue = value;
                IsManual = value != ComputedValue;
            }
            else
            {
                ParsedValue = null;
            }
            // IsValid 为 Text 的计算属性：通知 UI 错误反馈触发器（红色底线/红字）重估
            RaisePropertyChanged(nameof(IsValid));
            Edited?.Invoke(this);
        }
    }
}
