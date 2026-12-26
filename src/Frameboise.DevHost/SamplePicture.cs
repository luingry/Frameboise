using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frameboise.DevHost
{
    /// <summary>An invented desktop to photograph: nothing real ends up in a snapshot or in the README.</summary>
    internal static class SamplePicture
    {
        private static readonly Typeface Regular = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        /// <summary>The app window's place in <see cref="Desktop"/>.</summary>
        public static readonly Rect Window = new Rect(300, 130, 1320, 800);

        public static BitmapSource Desktop() => Paint(1920, 1080, dc =>
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x2B, 0x3A, 0x55), Color.FromRgb(0xB8, 0x6B, 0x77), 40), null, new Rect(0, 0, 1920, 1080));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, 255, 220, 190)), null, new Point(1500, 200), 420, 420);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), null, new Point(260, 980), 520, 380);
            dc.PushTransform(new TranslateTransform(Window.X, Window.Y));
            App(dc);
            dc.Pop();
            dc.DrawRectangle(Hex("#EE1C2230"), null, new Rect(0, 1032, 1920, 48));
            for (int i = 0; i < 7; i++)
            {
                dc.DrawRoundedRectangle(Hex(new[] { "#4C8DFF", "#F4B740", "#5CC98A", "#E65A70", "#9B7BFF", "#49C5D6", "#C9D2E0" }[i]), null, new Rect(810 + i * 44, 1043, 26, 26), 7, 7);
            }
            Text(dc, "14:03", 1846, 1047, 14, "#FFFFFF", Regular);
        });

        /// <summary>The app window alone, as a click on it would take it.</summary>
        public static BitmapSource Picture() => Paint((int)Window.Width, (int)Window.Height, App);

        /// <summary>What a window of the sample could show after scrolling a long way.</summary>
        public static BitmapSource Tall(int pages) => Paint((int)Window.Width, (int)Window.Height * pages, dc =>
        {
            for (int i = 0; i < pages; i++)
            {
                dc.PushTransform(new TranslateTransform(0, Window.Height * i));
                App(dc);
                dc.Pop();
            }
        });

        private static void App(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(Hex("#F7F8FB"), null, new Rect(0, 0, 1320, 800), 10, 10);
            dc.DrawRoundedRectangle(Hex("#FFFFFF"), null, new Rect(0, 0, 232, 800), 10, 10);
            dc.DrawRectangle(Hex("#E8EBF2"), null, new Rect(232, 0, 1, 800));
            dc.DrawRoundedRectangle(Hex("#3B6CF6"), null, new Rect(24, 26, 30, 30), 8, 8);
            Text(dc, "Orchard", 66, 29, 17, "#1C2433", Bold);
            string[] items = { "Overview", "Orders", "Customers", "Reports", "Settings" };
            for (int i = 0; i < items.Length; i++)
            {
                if (i == 0)
                {
                    dc.DrawRoundedRectangle(Hex("#EAF0FF"), null, new Rect(14, 92, 204, 40), 8, 8);
                }
                dc.DrawRoundedRectangle(Hex(i == 0 ? "#3B6CF6" : "#B9C1D0"), null, new Rect(28, 104 + i * 46, 16, 16), 4, 4);
                Text(dc, items[i], 58, 101 + i * 46, 14.5, i == 0 ? "#2450C8" : "#56607A", i == 0 ? Bold : Regular);
            }
            Text(dc, "Overview", 268, 28, 26, "#1C2433", Bold);
            Text(dc, "This week", 268, 64, 14, "#7A8398", Regular);
            dc.DrawRoundedRectangle(Hex("#3B6CF6"), null, new Rect(1150, 32, 134, 40), 8, 8);
            Text(dc, "Export report", 1172, 41, 14.5, "#FFFFFF", Bold);

            string[,] cards = { { "Revenue", "$ 48,120", "+12.4%" }, { "Orders", "1,204", "+3.1%" }, { "Refunds", "18", "-6.0%" } };
            for (int i = 0; i < 3; i++)
            {
                double x = 268 + i * 346;
                Card(dc, new Rect(x, 108, 324, 118));
                Text(dc, cards[i, 0], x + 20, 124, 14, "#7A8398", Regular);
                Text(dc, cards[i, 1], x + 20, 148, 30, "#1C2433", Bold);
                Text(dc, cards[i, 2], x + 246, 160, 15, i == 2 ? "#D2485E" : "#1F9D61", Bold);
            }

            Card(dc, new Rect(268, 248, 670, 516));
            Text(dc, "Sales by day", 290, 266, 16, "#1C2433", Bold);
            double[] bars = { 170, 214, 190, 262, 318, 286, 356 };
            string[] days = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
            for (int i = 0; i < 4; i++)
            {
                dc.DrawRectangle(Hex("#EEF1F6"), null, new Rect(290, 330 + i * 96, 626, 1));
            }
            for (int i = 0; i < 7; i++)
            {
                dc.DrawRoundedRectangle(Hex(i == 6 ? "#3B6CF6" : "#A9C0FB"), null, new Rect(312 + i * 86, 716 - bars[i], 48, bars[i]), 6, 6);
                Text(dc, days[i], 322 + i * 86, 726, 13, "#7A8398", Regular);
            }

            Card(dc, new Rect(960, 248, 324, 516));
            Text(dc, "Latest orders", 982, 266, 16, "#1C2433", Bold);
            string[,] orders = { { "Ana Prado", "ana@example.com", "$ 182" }, { "Jonas Weber", "jonas@example.com", "$ 96" }, { "Mei Tanaka", "mei@example.com", "$ 240" }, { "Luca Rossi", "luca@example.com", "$ 75" }, { "Sara Holm", "sara@example.com", "$ 310" }, { "Omar Haddad", "omar@example.com", "$ 128" } };
            string[] tints = { "#F6C6CF", "#C9DBFF", "#CDEFD9", "#FBE3B5", "#E0D4FF", "#C6ECF1" };
            for (int i = 0; i < 6; i++)
            {
                double y = 310 + i * 74;
                dc.DrawEllipse(Hex(tints[i]), null, new Point(1004, y + 22), 20, 20);
                Text(dc, orders[i, 0], 1038, y + 1, 14.5, "#1C2433", Bold);
                Text(dc, orders[i, 1], 1038, y + 22, 13, "#7A8398", Regular);
                Text(dc, orders[i, 2], 1216, y + 10, 14.5, "#1C2433", Bold);
            }
        }

        private static void Card(DrawingContext dc, Rect r)
        {
            dc.DrawRoundedRectangle(Hex("#EDF0F5"), null, new Rect(r.X, r.Y + 2, r.Width, r.Height), 12, 12);
            dc.DrawRoundedRectangle(Hex("#FFFFFF"), null, r, 12, 12);
        }

        private static void Text(DrawingContext dc, string text, double x, double y, double size, string color, Typeface face) =>
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Hex(color), 1), new Point(x, y));

        private static Brush Hex(string color) => (Brush)new BrushConverter().ConvertFromInvariantString(color);

        private static BitmapSource Paint(int width, int height, Action<DrawingContext> draw)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                draw(dc);
            }
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            var copy = new WriteableBitmap(opaque);
            copy.Freeze();
            return copy;
        }
    }
}
