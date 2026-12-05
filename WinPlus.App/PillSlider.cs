using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// A slider like Windows 11's: a thin rounded track, the filled part in the accent color, and a round
    /// thumb with an accent dot that grows under the mouse. 0–100. Drag, click anywhere, or the wheel.
    /// </summary>
    internal sealed class PillSlider : FrameworkElement
    {
        private readonly Brush _track, _fill, _thumb;
        private static readonly Pen ThumbEdge = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 1));
        private double _value;
        private bool _dragging;

        /// <summary>The value changed (by code or by the user).</summary>
        public event Action? ValueChanged;
        /// <summary>The user moved it (not set from code).</summary>
        public event Action? Moved;

        public bool Dragging => _dragging;

        public double Value
        {
            get => _value;
            set
            {
                double v = Math.Clamp(value, 0, 100);
                if (v == _value) return;
                _value = v;
                InvalidateVisual();
                ValueChanged?.Invoke();
            }
        }

        public PillSlider(Brush track, Brush fill, Brush thumb)
        {
            _track = track; _fill = fill; _thumb = thumb;
            Height = 28;
            Cursor = Cursors.Hand;
            Focusable = false;
            IsEnabledChanged += (_, _) => InvalidateVisual();
            MouseEnter += (_, _) => InvalidateVisual();
            MouseLeave += (_, _) => InvalidateVisual();
        }

        private const double Edge = 10;   // room for the thumb at each end

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, cy = ActualHeight / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));   // the whole of it takes clicks
            if (w < 2 * Edge) return;
            double x0 = Edge, x1 = w - Edge, x = x0 + (x1 - x0) * _value / 100;
            dc.DrawRoundedRectangle(_track, null, new Rect(x0, cy - 2, x1 - x0, 4), 2, 2);
            if (IsEnabled && x > x0) dc.DrawRoundedRectangle(_fill, null, new Rect(x0, cy - 2, x - x0, 4), 2, 2);
            if (!IsEnabled) return;
            dc.DrawEllipse(_thumb, ThumbEdge, new Point(x, cy), 10, 10);
            double dot = _dragging ? 4 : IsMouseOver ? 6 : 5;
            dc.DrawEllipse(_fill, null, new Point(x, cy), dot, dot);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!IsEnabled) return;
            e.Handled = true;
            _dragging = CaptureMouse();
            SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            e.Handled = true;
            _dragging = false;
            ReleaseMouseCapture();
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            _dragging = false;
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!IsEnabled) return;
            e.Handled = true;
            Value = Math.Round(_value + (e.Delta > 0 ? 2 : -2));
            Moved?.Invoke();
        }

        private void SetFrom(double x)
        {
            double w = ActualWidth;
            if (w <= 2 * Edge) return;
            Value = Math.Round((x - Edge) / (w - 2 * Edge) * 100);
            Moved?.Invoke();
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
