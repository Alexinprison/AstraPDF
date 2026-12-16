using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed class ReviewItem
    {
        public int Index, Kind;
        public bool Locked;
        public PdfBox Box;
        public string Content { get; set; }
        public string Label => KindLabel(Kind);

        // The subtype stays stable in the document while its display name follows the UI language.
        internal static string KindLabel(int kind)
        {
            switch (kind)
            {
                case 1: return Lang.T("Note", "便笺");
                case 3: return Lang.T("Text box", "文本框");
                case 4: return Lang.T("Line", "线条");
                case 5: return Lang.T("Rectangle", "矩形");
                case 6: return Lang.T("Ellipse", "椭圆");
                case 7: return Lang.T("Polygon", "多边形");
                case 8: return Lang.T("Polyline", "折线");
                case 9: return Lang.T("Highlight", "高亮");
                case 10: return Lang.T("Underline", "下划线");
                case 11: return Lang.T("Squiggly underline", "波浪线");
                case 12: return Lang.T("Strikethrough", "删除线");
                case 13: return Lang.T("Stamp", "图章");
                case 14: return Lang.T("Caret", "插入标记");
                case 15: return Lang.T("Ink", "手写");
                default: return null;
            }
        }
    }

    internal sealed partial class PdfPage
    {
        public List<ReviewItem> Reviews()
        {
            var items = new List<ReviewItem>();
            int count = FPDFPage_GetAnnotCount(Handle);
            for (int i = 0; i < count; i++)
            {
                IntPtr annot = FPDFPage_GetAnnot(Handle, i);
                if (annot == IntPtr.Zero) continue;
                try
                {
                    int kind = FPDFAnnot_GetSubtype(annot);
                    if (ReviewItem.KindLabel(kind) == null) continue;
                    FPDFAnnot_GetRect(annot, out var box);
                    items.Add(new ReviewItem { Index = i, Kind = kind, Box = box,
                        Locked = (FPDFAnnot_GetFlags(annot) & (64 | 128 | 512)) != 0,
                        Content = ReadWide((buf, len) => FPDFAnnot_GetStringValue(annot, "Contents", buf, len)) });
                }
                finally { FPDFPage_CloseAnnot(annot); }
            }
            return items;
        }

        private void EnsureReviewAllowed()
        {
            if (!file.CanReview) throw new InvalidOperationException(Lang.T("This PDF restricts annotations.", "此 PDF 的权限限制了批注。"));
        }

        private static void WriteNote(IntPtr annot, string value)
        {
            Require(FPDFAnnot_SetStringValue(annot, "Contents", value), Lang.T("Could not save the annotation text.", "无法写入批注内容。"));
            string time = DateTime.UtcNow.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
            Require(FPDFAnnot_SetStringValue(annot, "M", time), Lang.T("Could not update the annotation timestamp.", "无法更新批注时间。"));
        }

        private void AddReview(int kind, PdfBox box, string content, Action<IntPtr> configure)
        {
            EnsureReviewAllowed();
            file.MarkNativeEdit();
            IntPtr annot = Require(FPDFPage_CreateAnnot(Handle, kind), Lang.T("Could not create the annotation.", "无法创建批注。"));
            try
            {
                Require(FPDFAnnot_SetRect(annot, ref box), Lang.T("Could not position the annotation.", "无法设置批注位置。"));
                Require(FPDFAnnot_SetFlags(annot, 4), Lang.T("Could not set the annotation properties.", "无法设置批注属性。"));
                WriteNote(annot, content);
                configure(annot);
            }
            finally { FPDFPage_CloseAnnot(annot); }
        }

        public void Highlight(TextRange selection)
        {
            var boxes = Boxes(selection);
            if (boxes.Count == 0) throw new InvalidOperationException(Lang.T("Drag across the text to highlight it.", "请拖选要高亮的文字。"));
            var bounds = new PdfBox(boxes.Min(b => b.Left), boxes.Max(b => b.Top), boxes.Max(b => b.Right), boxes.Min(b => b.Bottom));
            AddReview(9, bounds, SelectedText(selection), annot =>
            {
                Require(FPDFAnnot_SetColor(annot, 0, 255, 218, 62, 170), Lang.T("Could not set the highlight color.", "无法设置高亮颜色。"));
                foreach (var b in boxes)
                {
                    // PDF text markup uses top-left, top-right, bottom-left, bottom-right.
                    var quad = new PdfQuad { X1 = b.Left, Y1 = b.Top, X2 = b.Right, Y2 = b.Top,
                        X3 = b.Left, Y3 = b.Bottom, X4 = b.Right, Y4 = b.Bottom };
                    Require(FPDFAnnot_AppendAttachmentPoints(annot, ref quad), Lang.T("Could not highlight the selection.", "无法标注选区。"));
                }
            });
        }

        public void AddNote(Point point, string content)
        {
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException(Lang.T("Enter some text for the note.", "请输入便笺内容。"));
            AddReview(1, new PdfBox(point.X, point.Y, point.X + 18, point.Y - 18), content,
                annot => Require(FPDFAnnot_SetColor(annot, 0, 24, 151, 125, 255), Lang.T("Could not set the note color.", "无法设置便笺颜色。")));
        }

        public void AddInk(IList<Point> points)
        {
            if (points.Count < 2) throw new ArgumentException(Lang.T("Drag to draw an ink stroke.", "笔迹至少需要两个点。"));
            var bounds = new PdfBox(points.Min(p => p.X) - 2, points.Max(p => p.Y) + 2,
                points.Max(p => p.X) + 2, points.Min(p => p.Y) - 2);
            AddReview(15, bounds, "", annot =>
            {
                Require(FPDFAnnot_SetColor(annot, 0, 22, 105, 142, 255), Lang.T("Could not set the ink color.", "无法设置笔迹颜色。"));
                Require(FPDFAnnot_SetBorder(annot, 0, 0, 1.6f), Lang.T("Could not set the pen width.", "无法设置笔宽。"));
                var stroke = points.Select(p => new PdfPoint(p)).ToArray();
                if (FPDFAnnot_AddInkStroke(annot, stroke, (UIntPtr)stroke.Length) < 0) throw new InvalidOperationException(Lang.T("Could not save the ink stroke.", "无法写入笔迹。"));
            });
        }

        public void ChangeReview(ReviewItem item, string content, bool delete)
        {
            EnsureReviewAllowed();
            file.MarkNativeEdit();
            if (item.Locked) throw new InvalidOperationException(Lang.T("This annotation is locked.", "此批注已锁定。"));
            if (delete) { Require(FPDFPage_RemoveAnnot(Handle, item.Index), Lang.T("Could not delete the annotation.", "无法删除批注。")); return; }
            IntPtr annot = Require(FPDFPage_GetAnnot(Handle, item.Index), Lang.T("The annotation could not be found.", "未找到批注。"));
            try { WriteNote(annot, content); }
            finally { FPDFPage_CloseAnnot(annot); }
        }
    }
}
