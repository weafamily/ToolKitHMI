using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ToolKitHMI.Controls
{
    /// <summary>
    /// 支持最大行数限制的多行文本显示控件：≤N 行完整换行显示，超出时第 N 行末尾以省略号提示截断。
    ///
    /// 背景：WPF TextBlock 无 MaxLines 属性（UWP/WinUI 专属），TextTrimming 只对宽度
    /// 溢出生效——高度受限（固定 RowHeight）场景下原生只能 ClipToBounds 硬裁剪、不产生
    /// 省略号；且 TextBlock.MeasureOverride 是密封的，无法在测量阶段拦截。
    /// 本控件改用两个时机重算显示文本：
    ///   1) FullText/MaxLines 依赖属性变更回调（行虚拟化回收复用容器换绑数据）
    ///   2) OnRenderSizeChanged 宽度变化（窗口缩放/列拖拽改变换行位置）
    /// 截断算法：用 FormattedText 测量换行后总高度，超过 N 行时二分查找附加 "…"
    /// 后仍不超过 N 行的最长前缀。
    ///
    /// 纯 UI 控件（AGENTS 13.4/13.5）：完整源文本经 <see cref="FullText"/> 绑定，显示
    /// 文本由控件内部管理；不含任何业务逻辑。测量单位为 DIP（pixelsPerDip=1），与 WPF
    /// 布局一致。截断结果幂等（重算得到相同文本不再赋值），不产生布局循环。
    /// </summary>
    public class MaxLinesTextBlock : TextBlock
    {
        /// <summary>省略号字符（单宽，追加在截断前缀末尾）。</summary>
        private const char Ellipsis = '…';

        /// <summary>高度比较容差（DIP），抵消 FormattedText 行高舍入误差。</summary>
        private const double HeightTolerance = 0.5;

        public static readonly DependencyProperty FullTextProperty = DependencyProperty.Register(
            nameof(FullText),
            typeof(string),
            typeof(MaxLinesTextBlock),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.AffectsMeasure,
                OnFullTextChanged));

        public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.Register(
            nameof(MaxLines),
            typeof(int),
            typeof(MaxLinesTextBlock),
            new FrameworkPropertyMetadata(
                0,
                FrameworkPropertyMetadataOptions.AffectsMeasure,
                OnMaxLinesChanged));

        /// <summary>完整源文本（绑定数据；显示文本由控件截断后写入 Text）。</summary>
        public string FullText
        {
            get => (string)GetValue(FullTextProperty);
            set => SetValue(FullTextProperty, value);
        }

        /// <summary>最大显示行数；≤0 表示不限制（退化为普通 TextBlock 直显 FullText）。</summary>
        public int MaxLines
        {
            get => (int)GetValue(MaxLinesProperty);
            set => SetValue(MaxLinesProperty, value);
        }

        /// <summary>宽度变化时换行位置随之改变，按新宽度重算截断。</summary>
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            if (sizeInfo.WidthChanged)
                UpdateDisplayText();
        }

        private static void OnFullTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((MaxLinesTextBlock)d).UpdateDisplayText();

        private static void OnMaxLinesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((MaxLinesTextBlock)d).UpdateDisplayText();

        /// <summary>
        /// 按当前 ActualWidth 计算显示文本。宽度尚未确定（首布局前 ActualWidth=0）时
        /// 先直显全文——此时控件尚未渲染；首次布局完成后 OnRenderSizeChanged 触发重算。
        /// </summary>
        private void UpdateDisplayText()
        {
            string full = FullText ?? string.Empty;

            if (MaxLines <= 0 || full.Length == 0)
            {
                SetDisplayText(full);
                return;
            }

            double maxTextWidth = ActualWidth - Padding.Left - Padding.Right;
            if (double.IsNaN(maxTextWidth) || maxTextWidth <= 0)
            {
                SetDisplayText(full);
                return;
            }

            double singleLineHeight = MeasureTextHeight("X", maxTextWidth);
            double maxHeight = singleLineHeight * MaxLines + HeightTolerance;

            if (MeasureTextHeight(full, maxTextWidth) <= maxHeight)
            {
                SetDisplayText(full);
                return;
            }

            SetDisplayText(TruncateToFit(full, maxTextWidth, maxHeight));
        }

        /// <summary>二分查找附加省略号后总高度不超过 maxHeight 的最长前缀，返回截断结果。</summary>
        private string TruncateToFit(string full, double maxTextWidth, double maxHeight)
        {
            int lo = 0, hi = full.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (MeasureTextHeight(full.Substring(0, mid) + Ellipsis, maxTextWidth) <= maxHeight)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return full.Substring(0, lo) + Ellipsis;
        }

        private void SetDisplayText(string value)
        {
            if (!string.Equals(Text, value, StringComparison.Ordinal))
                Text = value;
        }

        private double MeasureTextHeight(string text, double maxTextWidth)
        {
            var formatted = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                FontSize,
                Foreground,
                pixelsPerDip: 1);

            formatted.MaxTextWidth = maxTextWidth;
            return formatted.Height;
        }
    }
}
