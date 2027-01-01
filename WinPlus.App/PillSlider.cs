using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>
    /// A slider: a soft rounded track, the filled part in the accent color, and a plain white round thumb with a
    /// soft shadow that grows a little under the mouse and while dragged. For sound it can show the sound
    /// itself moving: <see cref="Level"/> lights the filled part as far as the sound reaches. 0–100. Drag, click
    /// anywhere, or the wheel.
    /// </summary>
    internal sealed class PillSlider : FrameworkElement
    {
        private readonly Brush _track, _fill, _thumb;
        private static readonly Brush Shadow = Freeze(new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)));
        private double _level;

        /// <summary>How loud the sound is now (0..1): the filled part lights up that far (set it as the sound plays).</summary>
        public double Level
        {
            get => _level;
            set
            {
                double v = Math.Clamp(value, 0, 1);
                if (Math.Abs(v - _level) < 0.01) return;
                _level = v;
                InvalidateVisual();
            }
        }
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

        /// <summary>The round thumb's radius (10 by default; smaller ones for small places, like a widget).</summary>
        public double ThumbRadius { get; set; } = 10;
        private double Edge => ThumbRadius;   // room for the thumb at each end

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, cy = ActualHeight / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));   // the whole of it takes clicks
            if (w < 2 * Edge) return;
            double x0 = Edge, x1 = w - Edge, x = x0 + (x1 - x0) * _value / 100;
            double k = ThumbRadius / 10, t = Math.Max(4, 6 * k);
            dc.DrawRoundedRectangle(_track, null, new Rect(x0 - t / 2, cy - t / 2, x1 - x0 + t, t), t / 2, t / 2);
            if (IsEnabled && x > x0 - t / 2)
            {
                // The filled part a little dimmed, and the sound playing in it at full brightness as far as it reaches.
                dc.PushOpacity(0.6);
                dc.DrawRoundedRectangle(_fill, null, new Rect(x0 - t / 2, cy - t / 2, x - x0 + t, t), t / 2, t / 2);
                dc.Pop();
                if (_level > 0.01) dc.DrawRoundedRectangle(_fill, null, new Rect(x0 - t / 2, cy - t / 2, (x - x0) * _level + t, t), t / 2, t / 2);
            }
            if (!IsEnabled) return;
            double r = ThumbRadius * (_dragging ? 0.95 : IsMouseOver ? 0.9 : 0.78);
            dc.DrawEllipse(Shadow, null, new Point(x, cy + 0.8), r + 1.2, r + 1.2);   // a soft shadow under it
            dc.DrawEllipse(_thumb, null, new Point(x, cy), r, r);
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
