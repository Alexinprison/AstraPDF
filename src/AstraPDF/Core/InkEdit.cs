using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace AstraPDF.Core
{
    // Revisions share an immutable list of strokes and erasures. Physical page numbers
    // remain stable across deferred page deletions. Other kinds of edit start a new base.
    internal sealed class InkEdit
    {
        internal readonly InkEdit Previous;
        internal readonly int Page;
        internal readonly Point[] Stroke;
        internal readonly ReviewStyle Style;
        internal readonly int[] Removed;
        internal readonly DateTime Created = DateTime.UtcNow;

        internal InkEdit(InkEdit previous, int page, IEnumerable<Point> stroke, ReviewStyle style)
        {
            Previous = previous;
            Page = page;
            Stroke = stroke.ToArray();
            if (Stroke.Length == 0) throw new ArgumentException(nameof(stroke));
            if (Stroke.Length == 1) Stroke = new[] { Stroke[0], Stroke[0] + new Vector(0.01, 0) };
            Style = style;
        }

        internal InkEdit(InkEdit previous, int page, IEnumerable<ReviewItem> items)
        {
            Previous = previous;
            Page = page;
            Removed = items.Where(r => r.Kind == (int)ReviewTool.Ink && !r.Locked)
                .Select(r => r.Index).Distinct().OrderByDescending(i => i).ToArray();
            if (Removed.Length == 0) throw new ArgumentException(nameof(items));
        }

        internal void Apply(PdfPage page)
        {
            if (Removed == null) page.AddInk(Stroke, Style, Created);
            else foreach (int index in Removed)
                page.ChangeReview(new ReviewItem { Kind = (int)ReviewTool.Ink, Index = index }, "", true);
        }

        internal IEnumerable<IGrouping<int, InkEdit>> ByPage()
        {
            var stack = new Stack<InkEdit>();
            for (var edit = this; edit != null; edit = edit.Previous) stack.Push(edit);
            return stack.GroupBy(e => e.Page);
        }

        internal void Replay(PdfFile file)
        {
            foreach (var batch in ByPage())
                using (var page = file.OpenPage(batch.Key))
                    foreach (var edit in batch) edit.Apply(page);
        }
    }
}
