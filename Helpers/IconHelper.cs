using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MK.Revit.RoomTagHalftone.Helpers
{
    /// <summary>
    /// Generates crisp vector-rendered ribbon icons for MK Room Tag Halftone matching the MK Tools suite aesthetic.
    /// </summary>
    public static class IconHelper
    {
        public static BitmapSource CreateRoomTagHalftoneIcon(int size)
        {
            return Render(size, (dc, s) =>
            {
                DrawBaseCard(dc, s, Color.FromRgb(59, 130, 246));

                // Outer room tag rectangle (halftone gray-cyan look)
                var tagFill = new SolidColorBrush(Color.FromArgb(65, 148, 163, 184));
                var tagPen = new Pen(new SolidColorBrush(Color.FromRgb(148, 163, 184)), s * 0.075);
                var tagRect = new Rect(s * 0.20, s * 0.24, s * 0.60, s * 0.52);
                dc.DrawRoundedRectangle(tagFill, tagPen, tagRect, s * 0.08, s * 0.08);

                // Room name bar (top line inside tag)
                var lineBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                dc.DrawRoundedRectangle(lineBrush, null, new Rect(s * 0.30, s * 0.37, s * 0.40, s * 0.075), s * 0.03, s * 0.03);

                // Room number box (bottom centered pill, halftone accent)
                var numPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), s * 0.055);
                dc.DrawRoundedRectangle(null, numPen, new Rect(s * 0.34, s * 0.52, s * 0.32, s * 0.14), s * 0.03, s * 0.03);

                // Halftone corner badge (3x2 dotted pattern hint)
                var dotBrush = new SolidColorBrush(Color.FromRgb(250, 204, 21));
                dc.DrawEllipse(dotBrush, null, new Point(s * 0.76, s * 0.24), s * 0.085, s * 0.085);
            });
        }

        public static BitmapSource CreateFilterDuplicatesIcon(int size)
        {
            return Render(size, (dc, s) =>
            {
                DrawBaseCard(dc, s, Color.FromRgb(16, 185, 129));

                // Background faded duplicate tag (behind)
                var fadedPen = new Pen(new SolidColorBrush(Color.FromArgb(110, 148, 163, 184)), s * 0.06);
                dc.DrawRoundedRectangle(null, fadedPen, new Rect(s * 0.28, s * 0.20, s * 0.50, s * 0.42), s * 0.06, s * 0.06);

                // Foreground single kept Architectural tag (front, crisp cyan)
                var frontFill = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                var frontPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), s * 0.075);
                dc.DrawRoundedRectangle(frontFill, frontPen, new Rect(s * 0.18, s * 0.34, s * 0.52, s * 0.44), s * 0.07, s * 0.07);

                // Single "1" / check bar inside foreground tag
                var accentBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                dc.DrawRoundedRectangle(accentBrush, null, new Rect(s * 0.30, s * 0.51, s * 0.28, s * 0.09), s * 0.03, s * 0.03);
            });
        }

        public static BitmapSource CreateHalftoneOnlyIcon(int size)
        {
            return Render(size, (dc, s) =>
            {
                DrawBaseCard(dc, s, Color.FromRgb(100, 116, 139));

                // 3x3 halftone dot matrix
                double[] coords = { 0.30, 0.50, 0.70 };
                var lightBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));
                var midBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                var accentBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));

                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        double rad = s * (0.045 + (2 - c) * 0.014);
                        Brush b = (r + c) % 2 == 0 ? lightBrush : midBrush;
                        if (r == 1 && c == 1) b = accentBrush;
                        dc.DrawEllipse(b, null, new Point(s * coords[c], s * coords[r]), rad, rad);
                    }
                }
            });
        }

        public static BitmapSource CreateResetHalftoneIcon(int size)
        {
            return Render(size, (dc, s) =>
            {
                DrawBaseCard(dc, s, Color.FromRgb(245, 158, 11));

                // Full-contrast tag box
                var boxPen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), s * 0.08);
                dc.DrawRoundedRectangle(null, boxPen, new Rect(s * 0.22, s * 0.28, s * 0.56, s * 0.44), s * 0.07, s * 0.07);

                // Reset horizontal bar in warm amber
                var barBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                dc.DrawRoundedRectangle(barBrush, null, new Rect(s * 0.34, s * 0.46, s * 0.32, s * 0.09), s * 0.03, s * 0.03);
            });
        }

        public static BitmapSource CreateAutoToggleIcon(int size, bool enabled)
        {
            return Render(size, (dc, s) =>
            {
                Color border = enabled ? Color.FromRgb(16, 185, 129) : Color.FromRgb(100, 116, 139);
                DrawBaseCard(dc, s, border);

                // Toggle pill track
                Color trackColor = enabled ? Color.FromRgb(16, 185, 129) : Color.FromRgb(71, 85, 105);
                var trackBrush = new SolidColorBrush(trackColor);
                dc.DrawRoundedRectangle(trackBrush, null, new Rect(s * 0.18, s * 0.34, s * 0.64, s * 0.32), s * 0.16, s * 0.16);

                // Toggle thumb
                double cx = enabled ? s * 0.65 : s * 0.35;
                dc.DrawEllipse(Brushes.White, null, new Point(cx, s * 0.50), s * 0.115, s * 0.115);
            });
        }

        private static void DrawBaseCard(DrawingContext dc, double s, Color borderColor)
        {
            double pad = s * 0.08;
            double radius = s * 0.2;
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(23, 37, 64),
                Color.FromRgb(15, 23, 42),
                45);
            var borderPen = new Pen(new SolidColorBrush(borderColor), s * 0.055);
            dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(pad, pad, s - 2 * pad, s - 2 * pad), radius, radius);
        }

        private static BitmapSource Render(int size, System.Action<DrawingContext, double> draw)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                draw(dc, size);
            }

            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }
    }
}
