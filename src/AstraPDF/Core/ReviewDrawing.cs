using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using static AstraPDF.Core.Native;
using static AstraPDF.Lang;

namespace AstraPDF.Core
{
    // Positive values match PDFium's annotation subtypes. Arrow is a Line with an ending.
    internal enum ReviewTool
    {
        Eraser = -2, Arrow = -1, Note = 1, TextBox = 3, Line = 4, Rectangle = 5, Ellipse = 6,
        Highlight = 9, Underline = 10, Squiggly = 11, Strikeout = 12, Ink = 15
    }

    internal readonly struct ReviewStyle
    {
        internal readonly Color Color;
        internal readonly double Width;

        internal ReviewStyle(Color color, double width = 1.6)
        {
            if (!(width >= 0.1 && width <= 72)) throw new ArgumentOutOfRangeException(nameof(width));
            Color = color;
            Width = width;
        }

        internal static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        internal static string XY(Point p) => N(p.X) + " " + N(p.Y);
        internal string Rgb => N(Color.R / 255.0) + " " + N(Color.G / 255.0) + " " + N(Color.B / 255.0);
        internal string Stroke => $"q {Rgb} RG {N(Width)} w 1 J 1 j ";
        internal void SetColor(IntPtr annot, uint opacity = 255)
        {
            Require(FPDFAnnot_SetColor(annot, 0, Color.R, Color.G, Color.B, opacity),
                T("Could not set the annotation color.", "无法设置批注颜色。"));
        }
        internal void SetStroke(IntPtr annot, string path)
        {
            SetColor(annot);
            Require(FPDFAnnot_SetBorder(annot, 0, 0, (float)Width), T("Could not set the stroke width.", "无法设置线宽。"));
            // Keep a vector appearance as well as editable geometry. Some readers otherwise
            // substitute a 1-point black line, or omit the annotation altogether.
            Require(FPDFAnnot_SetAP(annot, 0, Stroke + path + " S Q"),
                T("Could not draw the annotation.", "无法绘制批注。"));
        }

        internal static Point[] LinePoints(Point a, Point b, bool arrow, double width, double scale = 1)
        {
            var direction = a - b;
            if (!arrow || direction.Length == 0) return new[] { a, b };
            double size = Math.Min(direction.Length * 0.45, (7 + width * 2) * scale);
            direction.Normalize();
            var center = b + direction * size;
            var side = new Vector(-direction.Y, direction.X) * (size * 0.48);
            return new[] { a, b, center + side, b, center - side };
        }
    }

    internal sealed partial class PdfPage
    {
        internal static PdfBox StrokeBounds(IList<Point> points, double width)
        {
            double padding = width / 2 + 0.5;
            return new PdfBox(points.Min(p => p.X) - padding, points.Max(p => p.Y) + padding,
                points.Max(p => p.X) + padding, points.Min(p => p.Y) - padding);
        }

        internal static string PathCommands(IList<Point> points)
        {
            var path = new StringBuilder(ReviewStyle.XY(points[0])).Append(" m");
            for (int i = 1; i < points.Count; ++i)
                path.Append(' ').Append(ReviewStyle.XY(points[i])).Append(" l");
            return path.ToString();
        }

        public void AddInk(IList<Point> points) => AddInk(points, new ReviewStyle(Color.FromRgb(22, 105, 142)));

        internal void AddInk(IList<Point> points, ReviewStyle style, DateTime? created = null)
        {
            if (points.Count == 0) throw new ArgumentException(nameof(points));
            // A tap writes a dot, including in readers that discard one-point paths.
            if (points.Count == 1) points = new[] { points[0], points[0] + new Vector(0.01, 0) };
            AddReview(15, StrokeBounds(points, style.Width), "", annot =>
            {
                var stroke = points.Select(p => new PdfPoint(p)).ToArray();
                if (FPDFAnnot_AddInkStroke(annot, stroke, (UIntPtr)stroke.Length) < 0)
                    throw new InvalidOperationException(T("Could not save the ink stroke.", "无法写入笔迹。"));
                style.SetStroke(annot, PathCommands(points));
            }, created);
        }

        internal void AddShape(ReviewTool tool, Point a, Point b, ReviewStyle style)
        {
            EnsureReviewAllowed();
            if (tool == ReviewTool.Line || tool == ReviewTool.Arrow)
            {
                bool arrow = tool == ReviewTool.Arrow;
                var points = ReviewStyle.LinePoints(a, b, arrow, style.Width);
                // PDFium can read and edit /Line but cannot create it.
                using (var pdf = new PdfStreams(file.NativeBytes(), file.Password))
                {
                    string linePath = $"{ReviewStyle.XY(a)} m {ReviewStyle.XY(b)} l";
                    if (points.Length == 5)
                        linePath += $" {ReviewStyle.XY(points[2])} m {ReviewStyle.XY(b)} l {ReviewStyle.XY(points[4])} l";
                    pdf.AddLine(physicalIndex, a, b, arrow, style, StrokeBounds(points, style.Width), linePath);
                    file.UseEditedBytes(pdf.Write());
                }
                return;
            }
            if (tool != ReviewTool.Rectangle && tool != ReviewTool.Ellipse) throw new ArgumentException(nameof(tool));
            var rect = new Rect(a, b);
            string path = tool == ReviewTool.Ellipse ? EllipsePath(rect) :
                $"{ReviewStyle.XY(rect.TopLeft)} {ReviewStyle.N(rect.Width)} {ReviewStyle.N(rect.Height)} re";
            AddReview((int)tool, StrokeBounds(new[] { a, b }, style.Width), "", annot => style.SetStroke(annot, path));
        }

        private static string EllipsePath(Rect r)
        {
            double x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
            // Four cubic arcs, with control points tangent to the ellipse at each extremum.
            double dx = 0.55228475 * r.Width / 2, dy = 0.55228475 * r.Height / 2;
            string P(double px, double py) => ReviewStyle.N(px) + " " + ReviewStyle.N(py);
            return $"{P(r.Left, y)} m {P(r.Left, y + dy)} {P(x - dx, r.Bottom)} {P(x, r.Bottom)} c " +
                $"{P(x + dx, r.Bottom)} {P(r.Right, y + dy)} {P(r.Right, y)} c " +
                $"{P(r.Right, y - dy)} {P(x + dx, r.Top)} {P(x, r.Top)} c " +
                $"{P(x - dx, r.Top)} {P(r.Left, y - dy)} {P(r.Left, y)} c h";
        }
    }
}
