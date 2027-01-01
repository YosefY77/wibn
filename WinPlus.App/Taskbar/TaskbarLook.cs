using System.Windows;
using System.Windows.Media;

namespace WinPlus
{
    /// <summary>Sizes and colors of the two taskbar styles (device-independent pixels).</summary>
    internal sealed class TaskbarLook
    {
        public bool Mac;
        public double Thickness;     // the part of the screen a main taskbar keeps
        public double BarHeight;     // the visible bar (Mac: the dock, inside the kept part)
        public double Gap;           // Mac: space between the dock and the screen's edge
        public double Icon;          // icon size
        public double Slot;          // room per app button
        public double ExtraThickness;// an extra (empty) taskbar
        public double Corner;
        public Brush Background = Brushes.Black, Border = Brushes.Transparent, Hover = Brushes.Transparent,
                     Active = Brushes.Transparent, Text = Brushes.White, Muted = Brushes.Gray, Accent = AccentColor.Brush,
                     Attention = Brushes.Orange;

        /// <summary>The look for the current setting.</summary>
        public static TaskbarLook Current()
        {
            bool mac = TaskbarSettings.Style == 1;
            var look = mac
                ? new TaskbarLook
                {
                    // The same height and icon size as the Windows style, floating a little above the screen's edge.
                    Mac = true, Thickness = 46, BarHeight = 42, Gap = 4, Icon = 24, Slot = 40, ExtraThickness = 36, Corner = 12,
                    Background = Brush(0xD9, 0x26, 0x26, 0x28), Border = Brush(0x33, 0xFF, 0xFF, 0xFF),
                }
                : new TaskbarLook
                {
                    Mac = false, Thickness = 42, BarHeight = 42, Gap = 0, Icon = 24, Slot = 40, ExtraThickness = 36, Corner = 0,
                    Background = Brush(0xF2, 0x1F, 0x1F, 0x21), Border = Brush(0x26, 0xFF, 0xFF, 0xFF),
                };
            // The size chosen on the page: the bar and its icons together.
            var (bar, icon, slot, extra) = TaskbarSettings.Size switch
            {
                0 => (36.0, 20.0, 34.0, 32.0),   // small
                2 => (50.0, 30.0, 48.0, 42.0),   // large
                _ => (42.0, 24.0, 40.0, 36.0),   // medium
            };
            look.BarHeight = bar;
            look.Icon = icon;
            look.Slot = slot;
            look.ExtraThickness = extra;
            look.Thickness = bar + look.Gap;
            if (mac) look.Corner = bar * 0.29;
            look.Hover = Brush(0x1A, 0xFF, 0xFF, 0xFF);
            look.Active = Brush(0x2B, 0xFF, 0xFF, 0xFF);
            look.Text = Brush(0xFF, 0xF5, 0xF5, 0xF7);
            look.Muted = Brush(0x99, 0xEB, 0xEB, 0xF5);
            look.Accent = AccentColor.Brush;   // the app's color
            look.Attention = Brush(0xFF, 0xFF, 0xB3, 0x40);
            return look;
        }

        /// <summary>
        /// The space between the screen's edges and the widest a Mac-style dock can be dragged; the desktop
        /// widgets keep the same space from the screen's edges and the taskbar, so all line up.
        /// </summary>
        public const double EdgeMargin = 8;

        /// <summary>How much the icons may grow (1 = not at all).</summary>
        public static double MaxGrow => TaskbarSettings.MagnifyOn ? 1 + TaskbarSettings.Magnify / 100.0 : 1;

        /// <summary>See-through room above (or below) a main taskbar for icons that grow.</summary>
        public double Headroom => MaxGrow > 1 ? Icon * (MaxGrow - 1) + 6 : 0;

        private static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
