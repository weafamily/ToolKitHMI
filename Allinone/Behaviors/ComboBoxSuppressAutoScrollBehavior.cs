using System.Windows;
using System.Windows.Controls;

namespace Allinone.Behaviors
{
    /// <summary>
    /// 禁止 ComboBoxItem 因高亮/选中而被自动“滚入视图”（RequestBringIntoView），
    /// 避免下拉项位于可视区底部边缘（受 MaxHeight 裁切）时滚动条轻微下移，
    /// 导致鼠标点击选中的实际项与指向的目标项错位。
    /// <para>用法：在 ComboBox 的 ItemContainerStyle 中对 ComboBoxItem 设 SuppressAutoScroll="True"。</para>
    /// </summary>
    public static class ComboBoxSuppressAutoScrollBehavior
    {
        public static readonly DependencyProperty SuppressAutoScrollProperty =
            DependencyProperty.RegisterAttached(
                "SuppressAutoScroll",
                typeof(bool),
                typeof(ComboBoxSuppressAutoScrollBehavior),
                new PropertyMetadata(false, OnSuppressAutoScrollChanged));

        public static bool GetSuppressAutoScroll(DependencyObject obj) =>
            (bool)obj.GetValue(SuppressAutoScrollProperty);

        public static void SetSuppressAutoScroll(DependencyObject obj, bool value) =>
            obj.SetValue(SuppressAutoScrollProperty, value);

        private static void OnSuppressAutoScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ComboBoxItem item)
            {
                return;
            }

            if ((bool)e.NewValue)
            {
                item.RequestBringIntoView += OnItemRequestBringIntoView;
            }
            else
            {
                item.RequestBringIntoView -= OnItemRequestBringIntoView;
            }
        }

        private static void OnItemRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
        {
            // 阻止下拉项自动滚动进视图，消除滚动条跳动与点击错位
            e.Handled = true;
        }
    }
}
