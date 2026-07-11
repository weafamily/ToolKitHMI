using System.Windows;
using System.Windows.Controls;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    public class TextBoxCaretBindingBehavior : Behavior<TextBox>
    {
        public static readonly DependencyProperty CaretIndexProperty =
            DependencyProperty.Register("CaretIndex", typeof(int), typeof(TextBoxCaretBindingBehavior),
                new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    OnCaretIndexChanged));

        public int CaretIndex
        {
            get => (int)GetValue(CaretIndexProperty);
            set => SetValue(CaretIndexProperty, value);
        }

        private bool _isUpdatingFromView;

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.SelectionChanged += OnSelectionChanged;
            AssociatedObject.Loaded += OnLoaded;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.SelectionChanged -= OnSelectionChanged;
            AssociatedObject.Loaded -= OnLoaded;
            base.OnDetaching();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            CaretIndex = AssociatedObject.CaretIndex;
        }

        private void OnSelectionChanged(object sender, RoutedEventArgs e)
        {
            if (!_isUpdatingFromView)
            {
                _isUpdatingFromView = true;
                try
                {
                    CaretIndex = AssociatedObject.CaretIndex;
                }
                finally
                {
                    _isUpdatingFromView = false;
                }
            }
        }

        private static void OnCaretIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var behavior = (TextBoxCaretBindingBehavior)d;
            if (!behavior._isUpdatingFromView)
            {
                behavior._isUpdatingFromView = true;
                try
                {
                    behavior.AssociatedObject.CaretIndex = (int)e.NewValue;
                }
                finally
                {
                    behavior._isUpdatingFromView = false;
                }
            }
        }
    }
}
