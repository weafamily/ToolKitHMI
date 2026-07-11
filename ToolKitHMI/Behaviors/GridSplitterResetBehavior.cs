using System.Windows;
using System.Windows.Controls;

namespace ToolKitHMI.Behaviors
{
    public static class GridSplitterResetBehavior
    {
        public static readonly DependencyProperty ResetTriggerProperty =
            DependencyProperty.RegisterAttached("ResetTrigger", typeof(bool), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(false, OnResetTriggerChanged));

        public static readonly DependencyProperty LeftColumnIndexProperty =
            DependencyProperty.RegisterAttached("LeftColumnIndex", typeof(int), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(0));

        public static readonly DependencyProperty MiddleColumnIndexProperty =
            DependencyProperty.RegisterAttached("MiddleColumnIndex", typeof(int), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(2));

        public static readonly DependencyProperty RightColumnIndexProperty =
            DependencyProperty.RegisterAttached("RightColumnIndex", typeof(int), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(4));

        public static readonly DependencyProperty LeftColumnHiddenStarWidthProperty =
            DependencyProperty.RegisterAttached("LeftColumnHiddenStarWidth", typeof(double), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(25.0));

        public static readonly DependencyProperty MiddleColumnHiddenStarWidthProperty =
            DependencyProperty.RegisterAttached("MiddleColumnHiddenStarWidth", typeof(double), typeof(GridSplitterResetBehavior),
                new PropertyMetadata(75.0));

        public static bool GetResetTrigger(DependencyObject obj)
        {
            return (bool)obj.GetValue(ResetTriggerProperty);
        }

        public static void SetResetTrigger(DependencyObject obj, bool value)
        {
            obj.SetValue(ResetTriggerProperty, value);
        }

        public static int GetLeftColumnIndex(DependencyObject obj)
        {
            return (int)obj.GetValue(LeftColumnIndexProperty);
        }

        public static void SetLeftColumnIndex(DependencyObject obj, int value)
        {
            obj.SetValue(LeftColumnIndexProperty, value);
        }

        public static int GetMiddleColumnIndex(DependencyObject obj)
        {
            return (int)obj.GetValue(MiddleColumnIndexProperty);
        }

        public static void SetMiddleColumnIndex(DependencyObject obj, int value)
        {
            obj.SetValue(MiddleColumnIndexProperty, value);
        }

        public static int GetRightColumnIndex(DependencyObject obj)
        {
            return (int)obj.GetValue(RightColumnIndexProperty);
        }

        public static void SetRightColumnIndex(DependencyObject obj, int value)
        {
            obj.SetValue(RightColumnIndexProperty, value);
        }

        public static double GetLeftColumnHiddenStarWidth(DependencyObject obj)
        {
            return (double)obj.GetValue(LeftColumnHiddenStarWidthProperty);
        }

        public static void SetLeftColumnHiddenStarWidth(DependencyObject obj, double value)
        {
            obj.SetValue(LeftColumnHiddenStarWidthProperty, value);
        }

        public static double GetMiddleColumnHiddenStarWidth(DependencyObject obj)
        {
            return (double)obj.GetValue(MiddleColumnHiddenStarWidthProperty);
        }

        public static void SetMiddleColumnHiddenStarWidth(DependencyObject obj, double value)
        {
            obj.SetValue(MiddleColumnHiddenStarWidthProperty, value);
        }

        private static void OnResetTriggerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Grid grid)) return;

            bool newValue = (bool)e.NewValue;
            int leftColumnIndex = GetLeftColumnIndex(grid);
            int middleColumnIndex = GetMiddleColumnIndex(grid);
            int rightColumnIndex = GetRightColumnIndex(grid);
            double leftHiddenStarWidth = GetLeftColumnHiddenStarWidth(grid);
            double middleHiddenStarWidth = GetMiddleColumnHiddenStarWidth(grid);

            if (!newValue)
            {
                if (leftColumnIndex >= 0 && leftColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[leftColumnIndex].Width = new GridLength(leftHiddenStarWidth, GridUnitType.Star);
                }

                if (middleColumnIndex >= 0 && middleColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[middleColumnIndex].Width = new GridLength(middleHiddenStarWidth, GridUnitType.Star);
                }

                if (rightColumnIndex >= 0 && rightColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[rightColumnIndex].Width = new GridLength(0);
                }
            }
            else
            {
                if (leftColumnIndex >= 0 && leftColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[leftColumnIndex].ClearValue(ColumnDefinition.WidthProperty);
                }

                if (middleColumnIndex >= 0 && middleColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[middleColumnIndex].ClearValue(ColumnDefinition.WidthProperty);
                }

                if (rightColumnIndex >= 0 && rightColumnIndex < grid.ColumnDefinitions.Count)
                {
                    grid.ColumnDefinitions[rightColumnIndex].ClearValue(ColumnDefinition.WidthProperty);
                }
            }
        }
    }
}