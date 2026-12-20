using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private readonly Dictionary<int, List<PdfLink>> pageLinks = new Dictionary<int, List<PdfLink>>();
        private PdfLink hoveredLink, pressedLink;
        private Point linkStart;
        private bool CanFollowLinks => page != null && (immersive || ReadMode.IsChecked == true);

        private PdfLink LinkAt(MouseEventArgs e)
        {
            if (!CanFollowLinks || readingBounds == null) return null;
            Point point = e.GetPosition(ReadingStrip);
            int index = continuousReading ? PageAtHeight(point.Y) : layoutStart;
            if (!continuousReading && readingBounds.Length == 2 && point.X >= readingBounds[1].Left) index++;
            if (!BoundsOf(index).Contains(point)) return null;
            int physical = session.Document.PhysicalPageIndex(index);
            if (!readingTiles.TryGetValue(physical, out var tile)) return null;
            UIElement surface = index == session.PageIndex ? PageSurface : tile.Child;
            Point local = e.GetPosition(surface);
            Size size = surface.RenderSize;
            if (size.Width <= 0 || size.Height <= 0 || !new Rect(size).Contains(local)) return null;

            if (!pageLinks.TryGetValue(physical, out var links))
            {
                // Only inspect pages under the pointer. Hovering over a neighbor must
                // not select it, reload it on every mouse move or keep its handle open.
                try
                {
                    if (index == session.PageIndex) links = page.ReadLinks();
                    else using (var neighbor = session.Document.OpenPage(index)) links = neighbor.ReadLinks();
                }
                catch (InvalidOperationException) { links = new List<PdfLink>(); }
                pageLinks.Add(physical, links);
            }
            Point normalized = new Point(local.X / size.Width, local.Y / size.Height);
            foreach (var link in links)
                if (link.Bounds.Contains(normalized)) return link;
            return null;
        }

        private void ShowLinkHint(PdfLink link)
        {
            if (link == hoveredLink) return;
            hoveredLink = link;
            Overlay.Cursor = ReadingStrip.Cursor = link == null ? Cursors.Arrow : Cursors.Hand;
            LinkHint.Visibility = link == null || commandHint != null ? Visibility.Collapsed : Visibility.Visible;
            if (link == null) return;
            int? number = link.Destination?.VisibleNumber(session.Document.VisiblePages);
            LinkHint.Text = link.Address?.AbsoluteUri ?? (number.HasValue
                ? string.Format(T("Go to page {0} · Alt+← to return", "跳至第 {0} 页 · Alt+← 返回"), number)
                : UnavailableLink(link));
        }

        private static string UnavailableLink(PdfLink link) => link.Unsupported
            ? T("Only web links and links within this PDF can be opened.", "仅支持网页链接和当前 PDF 内的跳转。")
            : T("The linked page is unavailable in this document.", "此链接在当前文档中没有可跳转的页面。");

        private void BeginLink(MouseButtonEventArgs e)
        {
            pressedLink = LinkAt(e);
            linkStart = e.GetPosition(Scroller);
            ShowLinkHint(null);
        }

        private bool StillClickingLink(MouseEventArgs e)
        {
            if (pressedLink == null) return false;
            Vector travel = e.GetPosition(Scroller) - linkStart;
            if (Math.Abs(travel.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(travel.Y) < SystemParameters.MinimumVerticalDragDistance) return true;
            pressedLink = null;
            return false;
        }

        private PdfLink FinishLink(MouseButtonEventArgs e)
        {
            var hit = StillClickingLink(e) && LinkAt(e) == pressedLink ? pressedLink : null;
            pressedLink = null;
            return hit;
        }

        private void FollowLink(PdfLink link)
        {
            if (link.Address != null)
            {
                string address = link.Address.AbsoluteUri;
                if (MessageBox.Show(Host, T("Open this link in your browser?", "使用浏览器打开此链接？") + "\n\n" + address,
                    T("Open web link", "打开网页链接"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) == MessageBoxResult.Yes)
                    Guard(() => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }));
                return;
            }
            JumpToDestination(link.Destination, UnavailableLink(link));
        }

        private struct ReadingPosition
        {
            internal int PageId;
            internal Point Offset;
        }

        private readonly List<ReadingPosition> back = new List<ReadingPosition>();
        private readonly List<ReadingPosition> forward = new List<ReadingPosition>();

        private ReadingPosition CurrentPosition()
        {
            int id = session.PageId(session.PageIndex);
            if (!InLayout(session.PageIndex)) return new ReadingPosition { PageId = id };
            Rect bounds = BoundsOf(session.PageIndex);
            return new ReadingPosition
            {
                PageId = id,
                Offset = new Point((Scroller.HorizontalOffset - StripInset - bounds.Left) / bounds.Width,
                                   (Scroller.VerticalOffset - StripTopInset - bounds.Top) / bounds.Height)
            };
        }

        private void JumpToDestination(PdfDestination target, string unavailable)
        {
            int? number = target?.VisibleNumber(session.Document.VisiblePages);
            if (!number.HasValue) { Status.Text = unavailable; return; }
            JumpToLocation(number.Value - 1, target);
        }

        private void JumpToLocation(int index, PdfDestination target = null, Point? offset = null)
        {
            Guard(() =>
            {
                var origin = CurrentPosition();
                ShowLocation(index, target, offset);
                RememberJump(origin);
            });
        }

        private void RememberJump(ReadingPosition origin)
        {
            // Repeating a jump or finding another visible match should not
            // fill history with stops at exactly the same reading position.
            var current = CurrentPosition();
            if (current.PageId == origin.PageId && (current.Offset - origin.Offset).Length < 0.0001) return;
            if (back.Count >= 100) back.RemoveAt(0);
            back.Add(origin);
            forward.Clear();
        }

        private void NavigateHistory(bool previous)
        {
            var from = previous ? back : forward;
            var to = previous ? forward : back;
            if (from.Count == 0 || page == null || panButton.HasValue || Overlay.IsMouseCaptured) return;
            Guard(() =>
            {
                int cursor = from.Count - 1;
                int index = session.IndexOfPageId(from[cursor].PageId);
                while (index < 0 && cursor > 0) index = session.IndexOfPageId(from[--cursor].PageId);
                if (index < 0)
                {
                    Status.Text = T("This page is unavailable in this revision.", "当前文档版本中没有此页。");
                    return;
                }
                var origin = CurrentPosition();
                ShowLocation(index, null, from[cursor].Offset);
                from.RemoveRange(cursor, from.Count - cursor);
                to.Add(origin);
            });
        }

        private void ShowLocation(int index, PdfDestination target, Point? offset)
        {
            ShowLinkHint(null);
            if (session.PageIndex != index || !InLayout(index)) ShowPage(index);
            else
            {
                Status.Text = "";
                GoToReadingPage();
            }
            if (!InLayout(index)) return;
            Rect bounds = BoundsOf(index);
            double left, top;
            if (offset.HasValue)
            {
                left = StripInset + bounds.Left + offset.Value.X * bounds.Width;
                top = StripTopInset + bounds.Top + offset.Value.Y * bounds.Height;
            }
            else
            {
                if (target == null || (!target.Left.HasValue && !target.Top.HasValue)) return;
                Point start = page.FromView(new Point(0, 0));
                Point position = page.ToView(target.Left ?? start.X, target.Top ?? start.Y);
                left = bounds.Left + Math.Min(1, Math.Max(0, position.X)) * bounds.Width - ReadingMargin;
                top = bounds.Top + Math.Min(1, Math.Max(0, position.Y)) * bounds.Height - ReadingMargin;
            }
            positioningReading = true;
            try
            {
                Scroller.ScrollToHorizontalOffset(left);
                Scroller.ScrollToVerticalOffset(top);
                Scroller.UpdateLayout();
                UpdateReadingTiles();
            }
            finally { positioningReading = false; }
        }
    }
}
