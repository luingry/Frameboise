using System;
using System.Globalization;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace Frameboise.Core
{
    public enum ToolKind
    {
        Select = 0,
        Pencil = 1,
        Rectangle = 2,
        Ellipse = 3,
        Arrow = 4,
        Step = 5,
        Text = 6,
        Blur = 7,
        Crop = 8,
        Line = 9,
    }

    public static class ToolKinds
    {
        /// <summary>In the order they are shown. Their numbers are for the settings file, where new ones go last.</summary>
        public static readonly ToolKind[] All =
        {
            ToolKind.Select, ToolKind.Pencil, ToolKind.Rectangle, ToolKind.Ellipse, ToolKind.Line,
            ToolKind.Arrow, ToolKind.Step, ToolKind.Text, ToolKind.Blur, ToolKind.Crop,
        };
    }

    public enum LineStyle
    {
        Solid = 0,
        Dashed = 1,
        Dotted = 2,
    }

    public enum ArrowStyle
    {
        /// <summary>The one with personality: a trail that starts at a point and ends in a rounded head.</summary>
        Frameboise = 0,
        Classic = 1,
        Dashed = 2,
        Dotted = 3,
    }

    /// <summary>
    /// How an element looks. Immutable: every change is a copy, so elements and undo states can share it.
    /// One type for every tool, because the toolbar, the wheel and the settings treat them all the same way;
    /// each tool reads only the fields it has.
    /// </summary>
    [DataContract]
    public sealed class ToolStyle
    {
        /// <summary>Content color of a new annotation (user content, not interface).</summary>
        public const string DefaultColor = "#FFFF3B30";

        /// <summary>Largest corner radius of a rectangle, in image pixels.</summary>
        public const double MaxRadius = 100;

        private ToolStyle()
        {
        }

        /// <summary>Outline or main color as #AARRGGBB; null is none (rectangle and ellipse only).</summary>
        [DataMember] public string Color { get; private set; }

        /// <summary>Background of a rectangle or ellipse; null is none.</summary>
        [DataMember] public string Fill { get; private set; }

        /// <summary>What the wheel controls: line thickness, step diameter, text size or blur intensity, in image pixels.</summary>
        [DataMember] public double Size { get; private set; }

        [DataMember] public LineStyle Line { get; private set; }

        /// <summary>Corner radius of a rectangle, in image pixels; 0 is square.</summary>
        [DataMember] public double Radius { get; private set; }

        [DataMember] public ArrowStyle Arrow { get; private set; }

        [DataMember] public string FontFamily { get; private set; }

        [DataMember] public bool Bold { get; private set; }

        [DataMember] public bool Italic { get; private set; }

        [DataMember] public bool Underline { get; private set; }

        [DataMember] public bool Strikethrough { get; private set; }

        public static ToolStyle DefaultFor(ToolKind tool)
        {
            var style = new ToolStyle { Color = DefaultColor, FontFamily = "Segoe UI" };
            switch (tool)
            {
                case ToolKind.Arrow:
                    style.Size = 9;
                    break;
                case ToolKind.Step:
                    style.Size = 40;
                    break;
                case ToolKind.Text:
                    style.Size = 28;
                    style.Bold = true;
                    break;
                case ToolKind.Blur:
                    style.Size = 14;
                    break;
                default:
                    style.Size = 4;
                    break;
            }
            return style;
        }

        /// <summary>Wheel range of a tool, in image pixels (plan, 4.3).</summary>
        public static void Range(ToolKind tool, out double min, out double max)
        {
            switch (tool)
            {
                case ToolKind.Arrow:
                    min = 2;
                    max = 40;
                    break;
                case ToolKind.Step:
                    min = 20;
                    max = 120;
                    break;
                case ToolKind.Text:
                    min = 8;
                    max = 200;
                    break;
                case ToolKind.Blur:
                    min = 4;
                    max = 60;
                    break;
                default:
                    min = 1;
                    max = 40;
                    break;
            }
        }

        /// <summary>Tools whose size the wheel and the slider control.</summary>
        public static bool HasSize(ToolKind tool) => tool != ToolKind.Select && tool != ToolKind.Crop;

        /// <summary>One wheel notch moves small sizes by 1 and large ones by about 6%, so both ends are easy to reach.</summary>
        public static double Step(ToolKind tool, double size, double notches)
        {
            Range(tool, out double min, out double max);
            double unit = Math.Max(1, Math.Round(size * 0.06));
            return Math.Max(min, Math.Min(max, size + unit * notches));
        }

        public ToolStyle WithColor(string color) => Change(s => s.Color = color);

        public ToolStyle WithFill(string fill) => Change(s => s.Fill = fill);

        public ToolStyle WithSize(double size) => Change(s => s.Size = size);

        public ToolStyle WithLine(LineStyle line) => Change(s => s.Line = line);

        public ToolStyle WithRadius(double radius) => Change(s => s.Radius = radius);

        public ToolStyle WithArrow(ArrowStyle arrow) => Change(s => s.Arrow = arrow);

        public ToolStyle WithFont(string family) => Change(s => s.FontFamily = family);

        public ToolStyle WithBold(bool on) => Change(s => s.Bold = on);

        public ToolStyle WithItalic(bool on) => Change(s => s.Italic = on);

        public ToolStyle WithUnderline(bool on) => Change(s => s.Underline = on);

        public ToolStyle WithStrikethrough(bool on) => Change(s => s.Strikethrough = on);

        /// <summary>Repairs values read from disk.</summary>
        public ToolStyle Normalized(ToolKind tool)
        {
            ToolStyle fallback = DefaultFor(tool);
            Range(tool, out double min, out double max);
            bool canBeNone = tool == ToolKind.Rectangle || tool == ToolKind.Ellipse;
            return Change(s =>
            {
                s.Color = TryParse(s.Color, out _) ? s.Color : canBeNone && s.Color == null && s.Fill != null ? null : fallback.Color;
                s.Fill = TryParse(s.Fill, out _) ? s.Fill : null;
                s.Size = double.IsNaN(s.Size) || s.Size <= 0 ? fallback.Size : Math.Max(min, Math.Min(max, s.Size));
                s.Line = Enum.IsDefined(typeof(LineStyle), s.Line) ? s.Line : LineStyle.Solid;
                s.Radius = double.IsNaN(s.Radius) ? 0 : Math.Max(0, Math.Min(MaxRadius, s.Radius));
                s.Arrow = Enum.IsDefined(typeof(ArrowStyle), s.Arrow) ? s.Arrow : ArrowStyle.Frameboise;
                s.FontFamily = string.IsNullOrWhiteSpace(s.FontFamily) ? fallback.FontFamily : s.FontFamily;
            });
        }

        private ToolStyle Change(Action<ToolStyle> change)
        {
            var copy = (ToolStyle)MemberwiseClone();
            change(copy);
            return copy;
        }

        public static string ToHex(Color color) =>
            string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", color.A, color.R, color.G, color.B);

        /// <summary>Accepts RGB, RRGGBB and AARRGGBB, with or without the #.</summary>
        public static bool TryParse(string text, out Color color)
        {
            color = default(Color);
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            string hex = text.Trim().TrimStart('#');
            if (hex.Length == 3)
            {
                hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            }
            if (hex.Length == 6)
            {
                hex = "FF" + hex;
            }
            if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            {
                return false;
            }
            color = System.Windows.Media.Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
            return true;
        }
    }
}
