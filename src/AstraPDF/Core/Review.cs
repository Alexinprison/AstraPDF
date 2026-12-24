using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using static AstraPDF.Core.ReviewStyle;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed class ReviewItem
    {
        public int Index, Kind;
        public bool Locked, CanEditText, IsArrow;
        public PdfBox Box;
        public string Content { get; set; }
        public string Label => IsArrow ? Lang.T("Arrow", "箭头") : KindLabel(Kind);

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
                        IsArrow = kind == 4 && ReadWide((buf, len) => FPDFAnnot_GetStringValue(annot, "Subj", buf, len)) == "Arrow",
                        CanEditText = kind != 3 || ReadTextStyle(annot, out _, out _),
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

        private static void WriteNote(IntPtr annot, string value, DateTime? created = null)
        {
            Require(FPDFAnnot_SetStringValue(annot, "Contents", value), Lang.T("Could not save the annotation text.", "无法写入批注内容。"));
            string time = (created ?? DateTime.UtcNow).ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
            Require(FPDFAnnot_SetStringValue(annot, "M", time), Lang.T("Could not update the annotation timestamp.", "无法更新批注时间。"));
        }

        private void AddReview(int kind, PdfBox box, string content, Action<IntPtr> configure, DateTime? created = null)
        {
            EnsureReviewAllowed();
            file.MarkNativeEdit();
            IntPtr annot = Require(FPDFPage_CreateAnnot(Handle, kind), Lang.T("Could not create the annotation.", "无法创建批注。"));
            try
            {
                Require(FPDFAnnot_SetRect(annot, ref box), Lang.T("Could not position the annotation.", "无法设置批注位置。"));
                Require(FPDFAnnot_SetFlags(annot, 4), Lang.T("Could not set the annotation properties.", "无法设置批注属性。"));
                WriteNote(annot, content, created);
                configure(annot);
            }
            finally { FPDFPage_CloseAnnot(annot); }
        }

        public void Highlight(TextRange selection) =>
            MarkText(ReviewTool.Highlight, selection, new ReviewStyle(Color.FromRgb(255, 218, 62)));

        internal void MarkText(ReviewTool tool, TextRange selection, ReviewStyle style)
        {
            if (tool < ReviewTool.Highlight || tool > ReviewTool.Strikeout) throw new ArgumentException(nameof(tool));
            var boxes = Boxes(selection);
            if (boxes.Count == 0) throw new InvalidOperationException(Lang.T("Drag across the text to mark it.", "请拖选要标记的文字。"));
            bool highlight = tool == ReviewTool.Highlight;
            double pad = highlight ? 0 : style.Width / 2 + 2;
            var bounds = new PdfBox(boxes.Min(b => b.Left) - pad, boxes.Max(b => b.Top) + pad,
                boxes.Max(b => b.Right) + pad, boxes.Min(b => b.Bottom) - pad);
            AddReview((int)tool, bounds, file.CanCopy ? SelectedText(selection) : "", annot =>
            {
                var path = new StringBuilder();
                foreach (var b in boxes)
                {
                    // PDF text markup uses top-left, top-right, bottom-left, bottom-right.
                    var quad = new PdfQuad { X1 = b.Left, Y1 = b.Top, X2 = b.Right, Y2 = b.Top,
                        X3 = b.Left, Y3 = b.Bottom, X4 = b.Right, Y4 = b.Bottom };
                    Require(FPDFAnnot_AppendAttachmentPoints(annot, ref quad), Lang.T("Could not highlight the selection.", "无法标注选区。"));
                    if (highlight) continue;
                    double y = tool == ReviewTool.Strikeout ? (b.Top + b.Bottom) / 2 : b.Bottom - 1;
                    path.Append($"{N(b.Left)} {N(y)} m ");
                    if (tool == ReviewTool.Squiggly)
                    {
                        int steps = (int)Math.Min(10000, Math.Ceiling((b.Right - b.Left) / Math.Max(1.5, style.Width)));
                        for (int i = 1; i < steps; ++i)
                            path.Append($"{N(b.Left + i * (b.Right - b.Left) / steps)} {N(y + (i % 2 == 1 ? 0.85 : -0.85))} l ");
                    }
                    path.Append($"{N(b.Right)} {N(y)} l ");
                }
                // Native highlight blending keeps the original text readable.
                if (highlight) style.SetColor(annot, 170);
                else style.SetStroke(annot, path.ToString());
            });
        }

        public void AddNote(Point point, string content) => AddNote(point, content, new ReviewStyle(Color.FromRgb(24, 151, 125)));

        internal void AddNote(Point point, string content, ReviewStyle style)
        {
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException(Lang.T("Enter some text for the note.", "请输入便笺内容。"));
            // Clamp the icon inside the visible page, including a click at the crop edge.
            var first = FromView(new Point(0, 0));
            var last = FromView(new Point(1, 1));
            var page = new PdfBox(first.X, first.Y, last.X, last.Y);
            double x = Math.Max(page.Left, Math.Min(point.X, page.Right - 18));
            double y = Math.Max(page.Bottom, Math.Min(point.Y - 18, page.Top - 18));
            AddReview(1, new PdfBox(x, y + 18, x + 18, y), content, annot =>
            {
                style.SetColor(annot);
                var c = style.Color;
                string contrast = (c.R * 299 + c.G * 587 + c.B * 114) > 155000 ? "0" : "1";
                string icon = $"q 1 0 0 1 {N(x)} {N(y)} cm {style.Rgb} rg 0.2 G 0.7 w 1 j " +
                    $"1 17 m 17 17 l 17 4 l 8 4 l 4 1 l 4 4 l 1 4 l h B {contrast} G 1.2 w 1 J " +
                    "4 13 m 14 13 l 4 10 m 14 10 l 4 7 m 10 7 l S Q";
                Require(FPDFAnnot_SetAP(annot, 0, icon), Lang.T("Could not draw the note.", "无法绘制便笺。"));
            });
        }

        public void ChangeReview(ReviewItem item, string content, bool delete)
        {
            EnsureReviewAllowed();
            IntPtr annot = Require(FPDFPage_GetAnnot(Handle, item.Index), Lang.T("The annotation could not be found.", "未找到批注。"));
            try
            {
                if (FPDFAnnot_GetSubtype(annot) != item.Kind)
                    throw new InvalidOperationException(Lang.T("The annotation could not be found.", "未找到批注。"));
                if (item.Locked || (FPDFAnnot_GetFlags(annot) & (64 | 128 | 512)) != 0)
                    throw new InvalidOperationException(Lang.T("This annotation is locked.", "此批注已锁定。"));
                file.MarkNativeEdit();
                if (!delete)
                {
                    if (item.Kind == 3) UpdateTextBox(annot, content);
                    WriteNote(annot, content);
                }
            }
            finally { FPDFPage_CloseAnnot(annot); }
            if (delete) Require(FPDFPage_RemoveAnnot(Handle, item.Index), Lang.T("Could not delete the annotation.", "无法删除批注。"));
        }
    }
}
