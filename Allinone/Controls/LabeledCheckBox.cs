using System.Windows;
using System.Windows.Controls;

namespace Allinone.Controls
{
    /// <summary>
    /// 带文本标签的 CheckBox：标签作为 <see cref="ContentControl.Content"/>，
    /// 方框与标签由同一模板排版，避免“独立 TextBlock + CheckBox”带来的
    /// 光学偏移、禁用态不同步、标签不可点击和无障碍关联缺失。
    ///
    /// 仅使用 <see cref="Dock.Left"/> / <see cref="Dock.Right"/> 表示方框位于标签的哪一侧；
    /// 标签文本由模板统一样式渲染，禁用时随控件一起淡化。
    /// </summary>
    public class LabeledCheckBox : CheckBox
    {
        public static readonly DependencyProperty BoxPositionProperty = DependencyProperty.Register(
            nameof(BoxPosition),
            typeof(Dock),
            typeof(LabeledCheckBox),
            new FrameworkPropertyMetadata(Dock.Left, FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>
        /// 勾选框相对标签的位置。默认 <see cref="Dock.Left"/>（方框在左、标签在右）；
        /// 设为 <see cref="Dock.Right"/> 时标签在左、方框在右。
        /// </summary>
        public Dock BoxPosition
        {
            get => (Dock)GetValue(BoxPositionProperty);
            set => SetValue(BoxPositionProperty, value);
        }
    }
}
