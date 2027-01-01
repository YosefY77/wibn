using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace WinPlus
{
    /// <summary>
    /// The option cards of a page, side by side (UniformGrid did this before). Two things differ, both for a
    /// narrow window: it puts fewer cards in a row when a card would get narrower than <see cref="MinColumnWidth"/>
    /// (down to one a row), so texts don't squeeze into tall thin columns; and each row is as tall as its own
    /// tallest card, not as the tallest card of the whole page (UniformGrid made every row that tall, so short
    /// cards stood in big empty boxes). Hidden cards take no place.
    /// </summary>
    public sealed class OptionGrid : Panel
    {
        public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
            nameof(Columns), typeof(int), typeof(OptionGrid),
            new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
            nameof(MinColumnWidth), typeof(double), typeof(OptionGrid),
            new FrameworkPropertyMetadata(380.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>The most cards in a row (with room).</summary>
        public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

        /// <summary>The narrowest a card may be before the row takes one card less.</summary>
        public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }

        private int ColumnsFor(double width)
        {
            int most = Math.Max(1, Columns);
            if (double.IsInfinity(width) || width <= 0) return most;
            return Math.Clamp((int)(width / Math.Max(1, MinColumnWidth)), 1, most);
        }

        private List<UIElement> Shown()
        {
            var list = new List<UIElement>();
            foreach (UIElement child in InternalChildren)
                if (child != null && child.Visibility != Visibility.Collapsed) list.Add(child);
            return list;
        }

        protected override Size MeasureOverride(Size available)
        {
            var shown = Shown();
            foreach (UIElement child in InternalChildren)
                if (child != null && child.Visibility == Visibility.Collapsed) child.Measure(new Size(0, 0));
            int cols = ColumnsFor(available.Width);
            double colWidth = double.IsInfinity(available.Width) ? double.PositiveInfinity : available.Width / cols;
            double height = 0;
            double widest = 0;
            for (int i = 0; i < shown.Count; i += cols)
            {
                double tallest = 0;
                for (int j = i; j < Math.Min(i + cols, shown.Count); j++)
                {
                    shown[j].Measure(new Size(colWidth, double.PositiveInfinity));
                    tallest = Math.Max(tallest, shown[j].DesiredSize.Height);
                    widest = Math.Max(widest, shown[j].DesiredSize.Width);
                }
                height += tallest;
            }
            double width = double.IsInfinity(available.Width) ? widest * Math.Min(cols, Math.Max(1, shown.Count)) : available.Width;
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var shown = Shown();
            int cols = ColumnsFor(final.Width);
            double colWidth = final.Width / cols;
            double y = 0;
            for (int i = 0; i < shown.Count; i += cols)
            {
                double tallest = 0;   // measured for this width (a new width measures again first)
                for (int j = i; j < Math.Min(i + cols, shown.Count); j++)
                    tallest = Math.Max(tallest, shown[j].DesiredSize.Height);
                for (int j = i; j < Math.Min(i + cols, shown.Count); j++)
                    shown[j].Arrange(new Rect((j - i) * colWidth, y, colWidth, tallest));
                y += tallest;
            }
            return new Size(final.Width, y);
        }
    }
}
