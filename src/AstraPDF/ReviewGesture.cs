using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        // A gesture owns only a transient preview until mouse-up. Capture loss, Esc and
        // changing tabs can discard it without touching the PDF or its undo stack.
        private sealed class ReviewGesture
        {
            public readonly Canvas Preview = new Canvas { IsHitTestVisible = false };
            public readonly ReviewTool Tool;
            public readonly ReviewStyle Style;
            public readonly List<Point> Stroke = new List<Point>();
            public readonly HashSet<ReviewItem> Erased = new HashSet<ReviewItem>();
            private readonly List<InkPath> candidates;
            private readonly Shape outline;
            private readonly Point start;
            private readonly double scale;
            internal Point End { get; private set; }

            public ReviewGesture(DocumentView owner, Point pdf)
            {
                Tool = owner.tool;
                Style = owner.CurrentStyle;
                scale = owner.scale;
                Stroke.Add(pdf);
                End = pdf;
                start = owner.ToOverlay(pdf);
                if (Tool == ReviewTool.Eraser)
                {
                    candidates = owner.page.ErasableInk();
                    outline = new Ellipse { Width = Style.Width * 2, Height = Style.Width * 2,
                        Fill = new SolidColorBrush(Color.FromArgb(156, 255, 255, 255)), Stroke = Brushes.DimGray };
                }
                else
                {
                    if (Tool == ReviewTool.Rectangle) outline = new Rectangle();
                    else if (Tool == ReviewTool.Ellipse) outline = new Ellipse();
                    else outline = new Polyline { Points = new PointCollection { start, start } };
                    outline.Stroke = new SolidColorBrush(Style.Color);
                    outline.StrokeThickness = Math.Max(0.5, Style.Width * scale);
                    outline.StrokeStartLineCap = outline.StrokeEndLineCap = PenLineCap.Round;
                    outline.StrokeLineJoin = PenLineJoin.Round;
                }
                Preview.Children.Add(outline);
                Update(owner, pdf);
            }

            public void Update(DocumentView owner, Point pdf, bool finishing = false)
            {
                var previous = End;
                End = pdf;
                var view = owner.ToOverlay(pdf);
                switch (Tool)
                {
                    case ReviewTool.Ink:
                        var delta = (Stroke[Stroke.Count - 1] - pdf).Length;
                        if (delta == 0 || (!finishing && delta * scale < 0.6)) return;
                        Stroke.Add(pdf);
                        ((Polyline)outline).Points.Add(view);
                        break;
                    case ReviewTool.Line:
                    case ReviewTool.Arrow:
                        ((Polyline)outline).Points = new PointCollection(ReviewStyle.LinePoints(start, view,
                            Tool == ReviewTool.Arrow, Style.Width, scale));
                        break;
                    case ReviewTool.Eraser:
                        Canvas.SetLeft(outline, view.X - Style.Width);
                        Canvas.SetTop(outline, view.Y - Style.Width);
                        foreach (var path in candidates)
                        {
                            if (Erased.Contains(path.Item) || !path.Touches(previous, pdf, Style.Width / scale)) continue;
                            Erased.Add(path.Item);
                            foreach (var hit in candidates.Where(p => p.Item == path.Item))
                                Preview.Children.Insert(0, new Polyline
                                {
                                    Points = new PointCollection(hit.Points.Select(owner.ToOverlay)),
                                    Stroke = Brushes.OrangeRed, Opacity = 0.68, StrokeThickness = hit.Width * scale + 3,
                                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                                    StrokeLineJoin = PenLineJoin.Round
                                });
                        }
                        break;
                    default:
                        var box = new Rect(start, view);
                        double half = outline.StrokeThickness / 2;
                        Canvas.SetLeft(outline, box.Left - half);
                        Canvas.SetTop(outline, box.Top - half);
                        outline.Width = box.Width + 2 * half;
                        outline.Height = box.Height + 2 * half;
                        break;
                }
            }

            internal void Commit(DocumentView owner)
            {
                if (Tool == ReviewTool.Ink)
                    owner.CommitInk(this);
                else if (Tool == ReviewTool.Eraser)
                {
                    if (Erased.Count != 0) owner.CommitInk(this);
                    else owner.Status.Text = T("No unlocked ink under the eraser.", "橡皮擦没有碰到可擦除的笔迹。");
                }
                else
                {
                    var delta = End - Stroke[0];
                    if ((Tool == ReviewTool.Line || Tool == ReviewTool.Arrow
                        ? delta.Length : Math.Min(Math.Abs(delta.X), Math.Abs(delta.Y))) * scale < 2) return;
                    owner.ChangePage("绘制图形", p => p.AddShape(Tool, Stroke[0], End, Style));
                }
            }
        }

        private void CommitInk(ReviewGesture gesture)
        {
            Guard(() =>
            {
                int index = session.PageIndex;
                int physical = session.Document.PhysicalPageIndex(index);
                try
                {
                    if (gesture.Tool == ReviewTool.Ink) session.DrawInk(index, gesture.Stroke, gesture.Style);
                    else session.EraseInk(index, gesture.Erased);
                }
                finally
                {
                    // Other page images, sizes and the viewport remain valid.
                    if (readingTiles.TryGetValue(physical, out var tile)) ((Image)tile.Child).Source = null;
                    thumbnailCache.Remove(physical);
                    ReleasePage();
                    RefreshDocument(true);
                }
                Status.Text = string.Format(T("{0} · Ctrl+Z to undo", "已{0} · Ctrl+Z 撤销"), OperationName(session.UndoLabel));
            });
        }

        private Point ToOverlay(Point pdf)
        {
            var normalized = page.ToView(pdf.X, pdf.Y);
            return new Point(normalized.X * PageSurface.Width, normalized.Y * PageSurface.Height);
        }

        private void ApplyMarkup()
        {
            string label = tool == ReviewTool.Underline ? "添加下划线" : tool == ReviewTool.Strikeout ? "添加删除线" :
                tool == ReviewTool.Squiggly ? "添加波浪线" : "高亮文字";
            var range = selection;
            ChangePage(label, p => p.MarkText(tool, range, CurrentStyle));
        }
    }
}
