using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using static AstraPDF.Core.Native;
using static AstraPDF.Core.ReviewStyle;
using static AstraPDF.Lang;

namespace AstraPDF.Core
{
    internal sealed partial class PdfPage
    {
        // Store only the information needed to regenerate our own FreeText appearance.
        // A third-party text box can have arbitrary fonts, rich text or callout geometry.
        private const string TextStyleKey = "AstraPDFText";

        private static bool ReadTextStyle(IntPtr annot, out ReviewStyle style, out int rotation)
        {
            style = default;
            rotation = 0;
            string[] fields = ReadWide((buf, len) => FPDFAnnot_GetStringValue(annot, TextStyleKey, buf, len)).Split(' ');
            if (fields.Length != 5 || !int.TryParse(fields[0], out rotation) || rotation < 0 || rotation > 3 ||
                !byte.TryParse(fields[1], out byte red) || !byte.TryParse(fields[2], out byte green) ||
                !byte.TryParse(fields[3], out byte blue) ||
                !double.TryParse(fields[4], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double size) ||
                !(size >= 6 && size <= 72)) return false;
            style = new ReviewStyle(Color.FromRgb(red, green, blue), size);
            return true;
        }

        private static Point TextOrigin(PdfBox box, int rotation) =>
            new Point(rotation < 2 ? box.Left : box.Right, rotation == 0 || rotation == 3 ? box.Top : box.Bottom);

        internal void AddTextBox(Point point, string content, ReviewStyle style)
        {
            int rotation = FPDFPage_GetRotation(Handle);
            var box = TextBoxLayout(point, content, style, rotation, out string appearance);
            AddReview(3, box, content, annot =>
            {
                var c = style.Color;
                string key = $"{rotation} {c.R} {c.G} {c.B} {N(style.Width)}";
                var error = T("Could not create the text box.", "无法创建文本框。");
                Require(FPDFAnnot_SetStringValue(annot, TextStyleKey, key), error);
                Require(FPDFAnnot_SetStringValue(annot, "DA", $"/Helv {N(style.Width)} Tf {style.Rgb} rg"), error);
                Require(FPDFAnnot_SetBorder(annot, 0, 0, 0), error);
                Require(FPDFAnnot_SetAP(annot, 0, appearance), error);
            });
        }

        private void UpdateTextBox(IntPtr annot, string content)
        {
            var error = T("Could not edit the text box.", "无法编辑文本框。");
            if (!ReadTextStyle(annot, out var style, out int rotation)) throw new InvalidOperationException(error);
            Require(FPDFAnnot_GetRect(annot, out var oldBox), error);
            var box = TextBoxLayout(TextOrigin(oldBox, rotation), content, style, rotation, out string appearance);
            Require(FPDFAnnot_SetRect(annot, ref box), error);
            Require(FPDFAnnot_SetAP(annot, 0, appearance), error);
        }

        private PdfBox TextBoxLayout(Point point, string content, ReviewStyle style, int rotation, out string appearance)
        {
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException(T("Enter text for the text box.", "请输入文本框内容。"));
            var first = FromView(new Point(0, 0));
            var last = FromView(new Point(1, 1));
            var page = new PdfBox(first.X, first.Y, last.X, last.Y);
            bool sideways = rotation % 2 != 0;
            double width = (sideways ? page.Top - page.Bottom : page.Right - page.Left);
            double height = (sideways ? page.Right - page.Left : page.Top - page.Bottom);
            double available = width - Math.Abs((sideways ? point.Y - TextOrigin(page, rotation).Y : point.X - TextOrigin(page, rotation).X));
            var text = new FormattedText(content, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI, Microsoft YaHei UI"), style.Width, Brushes.Black, 1.0)
            {
                MaxTextWidth = Math.Max(1, Math.Min(width, Math.Max(available, 6 * style.Width)) - 4),
                Trimming = TextTrimming.None
            };
            double w = Math.Ceiling(text.Width) + 4, h = Math.Ceiling(text.Height) + 4;
            if (w > width || h > height)
                throw new ArgumentException(T("The text does not fit on this page. Try a smaller size or a shorter message.",
                    "页面放不下这些文字。请减小字号或缩短内容。"));
            double dx = sideways ? h : w, dy = sideways ? w : h;
            double x = Math.Max(page.Left, Math.Min(page.Right - dx, point.X - (rotation >= 2 ? dx : 0)));
            double y = Math.Max(page.Bottom, Math.Min(page.Top - dy, point.Y - (rotation == 0 || rotation == 3 ? dy : 0)));
            var box = new PdfBox(x, y + dy, x + dx, y);
            string matrix = new[] { "1 0 0 -1", "0 1 1 0", "-1 0 0 1", "0 -1 -1 0" }[rotation];
            // Preserve Unicode /Contents and draw glyph outlines in the annotation's own
            // appearance. The reader does not need the author's Windows fonts to view it.
            var path = new StringBuilder($"q {style.Rgb} rg {matrix} {XY(TextOrigin(box, rotation))} cm ");
            var glyphs = text.BuildGeometry(new Point(2, 2)).GetFlattenedPathGeometry(0.08, ToleranceType.Absolute);
            foreach (var figure in glyphs.Figures)
            {
                path.Append(XY(figure.StartPoint)).Append(" m ");
                foreach (var segment in figure.Segments)
                {
                    if (segment is LineSegment line) path.Append(XY(line.Point)).Append(" l ");
                    else if (segment is PolyLineSegment poly)
                        foreach (var p in poly.Points) path.Append(XY(p)).Append(" l ");
                }
                path.Append("h ");
            }
            appearance = path.Append(glyphs.FillRule == FillRule.EvenOdd ? "f* Q" : "f Q").ToString();
            return box;
        }
    }
}
