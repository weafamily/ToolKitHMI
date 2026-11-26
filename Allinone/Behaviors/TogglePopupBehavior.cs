using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Xaml.Behaviors;

namespace Allinone.Behaviors
{
    /// <summary>
    /// ToggleButton + Popup 组合的展开/收起行为（多选下拉复用）。
    /// <para>
    /// 不使用 <c>Popup.StaysOpen=False</c>：该模式会在点到外部时先于按钮处理关闭 Popup，
    /// 并与 ToggleButton 的点击反转叠加，导致“选中复选框后再点下拉仍展开/第二次点击收不起来”。
    /// 这里改为 <c>StaysOpen=True</c>，由本行为统一裁决：
    /// 点击触发按钮 → 取反；点击浮层内部 → 保持展开；点击其它区域 → 关闭。
    /// 视图侧保持纯 XAML 绑定，无 code-behind（符合 MVVM）。
    /// </para>
    /// </summary>
    public sealed class TogglePopupBehavior : Behavior<ToggleButton>
    {
        public static readonly DependencyProperty PopupProperty = DependencyProperty.Register(
            nameof(Popup),
            typeof(Popup),
            typeof(TogglePopupBehavior),
            new PropertyMetadata(null, OnPopupChanged));

        /// <summary>与 ToggleButton 配对的下拉浮层。</summary>
        public Popup? Popup
        {
            get => (Popup?)GetValue(PopupProperty);
            set => SetValue(PopupProperty, value);
        }

        private Window? _hostWindow;

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Click += OnClick;

            if (Popup is { } popup)
            {
                popup.Opened += OnPopupOpened;
                popup.Closed += OnPopupClosed;
            }
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Click -= OnClick;

            if (Popup is { } popup)
            {
                popup.Opened -= OnPopupOpened;
                popup.Closed -= OnPopupClosed;
            }

            DetachHostWindow();
            base.OnDetaching();
        }

        private static void OnPopupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var behavior = (TogglePopupBehavior)d;

            if (e.OldValue is Popup oldPopup)
            {
                oldPopup.Opened -= behavior.OnPopupOpened;
                oldPopup.Closed -= behavior.OnPopupClosed;
            }

            if (e.NewValue is Popup newPopup)
            {
                newPopup.Opened += behavior.OnPopupOpened;
                newPopup.Closed += behavior.OnPopupClosed;
            }
        }

        private void OnClick(object sender, RoutedEventArgs e)
        {
            if (Popup is not { } popup)
                return;

            bool shouldOpen = !popup.IsOpen;
            popup.IsOpen = shouldOpen;
            AssociatedObject.IsChecked = shouldOpen;
        }

        private void OnPopupOpened(object? sender, EventArgs e)
        {
            AssociatedObject.IsChecked = true;

            // 浮层展开期间监听窗口级 PreviewMouseDown，实现“点击其它区域自动收起”
            _hostWindow = Window.GetWindow(AssociatedObject);
            if (_hostWindow != null)
                _hostWindow.PreviewMouseDown += OnHostWindowPreviewMouseDown;
        }

        private void OnPopupClosed(object? sender, EventArgs e)
        {
            AssociatedObject.IsChecked = false;
            DetachHostWindow();
        }

        private void DetachHostWindow()
        {
            if (_hostWindow == null)
                return;

            _hostWindow.PreviewMouseDown -= OnHostWindowPreviewMouseDown;
            _hostWindow = null;
        }

        private void OnHostWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (Popup is not { IsOpen: true } popup)
                return;

            var source = e.OriginalSource as DependencyObject;

            // 触发按钮：交给 Click 取反处理；
            // 浮层内容（含 CheckBox）：保持展开，允许连续多选；
            // 其它区域：收起。
            if (IsWithin(source, AssociatedObject) || IsWithin(source, popup.Child))
                return;

            popup.IsOpen = false;
        }

        /// <summary>判断 <paramref name="node"/> 是否位于 <paramref name="root"/> 的可视化子树内（含自身）。</summary>
        public static bool IsWithin(DependencyObject? node, DependencyObject? root)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, root))
                    return true;

                node = node is Visual ? VisualTreeHelper.GetParent(node) : null;
            }

            return false;
        }
    }
}
