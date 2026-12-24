using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed class InkPath
    {
        internal readonly ReviewItem Item;
        internal readonly Point[] Points;
        internal readonly double Width;
        private readonly Rect bounds;

        internal InkPath(ReviewItem item, PdfPoint[] points, double width)
        {
            Item = item;
            Points = Array.ConvertAll(points, p => new Point(p.X, p.Y));
            Width = width;
            bounds = new Rect(Points[0], Points[0]);
            foreach (var p in Points) bounds.Union(p);
        }

        private static double DistanceSquared(Point p, Point a, Point b)
        {
            var ab = b - a;
            if (ab.LengthSquared == 0) return (p - a).LengthSquared;
            double t = Math.Max(0, Math.Min(1, Vector.Multiply(p - a, ab) / ab.LengthSquared));
            return (p - (a + t * ab)).LengthSquared;
        }

        internal bool Touches(Point a, Point b, double radius)
        {
            // Sweep along the full pointer movement, so a fast drag cannot skip a thin stroke.
            radius += Width / 2;
            var sweep = new Rect(a, b);
            sweep.Inflate(radius, radius);
            if (!sweep.IntersectsWith(bounds)) return false;
            double tolerance = radius * radius;
            if (DistanceSquared(Points[0], a, b) <= tolerance) return true;
            for (int i = 1; i < Points.Length; i++)
            {
                var c = Points[i - 1];
                var d = Points[i];
                if (!sweep.IntersectsWith(new Rect(c, d))) continue;
                if (DistanceSquared(d, a, b) <= tolerance || DistanceSquared(a, c, d) <= tolerance ||
                    DistanceSquared(b, c, d) <= tolerance) return true;
                if (Vector.CrossProduct(b - a, c - a) * Vector.CrossProduct(b - a, d - a) < 0 &&
                    Vector.CrossProduct(d - c, a - c) * Vector.CrossProduct(d - c, b - c) < 0) return true;
            }
            return false;
        }
    }

    internal sealed partial class PdfPage
    {
        internal List<InkPath> ErasableInk()
        {
            var paths = new List<InkPath>();
            foreach (var item in Reviews().Where(r => r.Kind == (int)ReviewTool.Ink && !r.Locked))
            {
                var annot = FPDFPage_GetAnnot(Handle, item.Index);
                if (annot == IntPtr.Zero) continue;
                try
                {
                    if ((FPDFAnnot_GetFlags(annot) & (1 | 2 | 32)) != 0) continue;
                    FPDFAnnot_GetBorder(annot, out _, out _, out float width);
                    if (!(width > 0 && width <= 100)) width = 1;
                    uint count = FPDFAnnot_GetInkListCount(annot);
                    for (uint i = 0; i < count; i++)
                    {
                        uint n = FPDFAnnot_GetInkListPath(annot, i, null, 0);
                        if (n == 0 || n > 1000000) continue;
                        var points = new PdfPoint[n];
                        if (FPDFAnnot_GetInkListPath(annot, i, points, n) == n)
                            paths.Add(new InkPath(item, points, width));
                    }
                }
                finally { FPDFPage_CloseAnnot(annot); }
            }
            return paths;
        }
    }
}
