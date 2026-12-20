using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AstraPDF.Core;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private enum PageLayout { Single, TwoPage, Continuous }
        private PageLayout layout = PageLayout.Continuous;
        private PageLayout previousPagedLayout = PageLayout.Single;
        private bool continuousReading => layout == PageLayout.Continuous;
        private double ReadingMargin => immersive ? 4 : Scroller.ActualWidth < 340 || Scroller.ActualHeight < 180 ? 8 : 20;
        private const double PageGap = 16, ScrollStep = 64;
        private bool positioningReading;
        private PdfFile readingDocument;
        private readonly Dictionary<int, Size> pageSizes = new Dictionary<int, Size>();
        private readonly Dictionary<int, Border> readingTiles = new Dictionary<int, Border>();
        private Rect[] readingBounds;
        private int layoutStart, activeReadingIndex = -1;
        private DpiScale readingDpi;
        private Point? readingZoomPointer;

        private void LayoutChanged(object sender, RoutedEventArgs e)
        {
            if (page == null) return;
            var requested = sender == TwoPageButton ? PageLayout.TwoPage :
                sender == ContinuousButton ? PageLayout.Continuous : PageLayout.Single;
            if (requested == layout) return;
            Guard(() => SetLayout(requested));
            Scroller.Focus();
        }

        private void SetLayout(PageLayout requested)
        {
            if (requested == layout) return;
            CancelPan();
            ResetWheelTravel();
            ClearPagePrefix();
            var previous = layout;
            if (!continuousReading) previousPagedLayout = previous;
            layout = requested;
            readingZoomPointer = null;
            try { RebuildReadingLayout(false); }
            catch
            {
                layout = previous;
                RebuildReadingLayout(false);
                throw;
            }
            finally
            {
                SinglePageButton.IsChecked = layout == PageLayout.Single;
                TwoPageButton.IsChecked = layout == PageLayout.TwoPage;
                ContinuousButton.IsChecked = continuousReading;
                UpdateModes();
            }
        }

        private void EnterReading()
        {
            SetLayout(PageLayout.Continuous);
            Scroller.Focus();
        }

        private void LeaveReading(bool focusThumbnail)
        {
            if (continuousReading) SetLayout(previousPagedLayout);
            if (!focusThumbnail || immersive) return;
            ShowThumbs.IsChecked = true;
            SetCurrentPage(session.PageIndex, true, true);
            ThumbList.UpdateLayout();
            if (ThumbList.ItemContainerGenerator.ContainerFromIndex(session.PageIndex) is ListBoxItem item) item.Focus();
            else ThumbList.Focus();
        }

        private Size ReadingPageSize(int index)
        {
            int physical = session.Document.PhysicalPageIndex(index);
            if (pageSizes.TryGetValue(physical, out var size)) return size;
            size = index == session.PageIndex ? new Size(page.Width, page.Height) : session.Document.PageSize(index);
            if (size.IsEmpty)
            {
                using (var other = session.Document.OpenPage(index)) size = new Size(other.Width, other.Height);
            }
            pageSizes.Add(physical, size);
            return size;
        }

        private static Size FrameSize(Size paper, double factor) =>
            new Size(Math.Max(1, paper.Width * factor) + 2, Math.Max(1, paper.Height * factor) + 2);

        // Paged layouts touch only the current page or pair. Continuous reading needs
        // every page's dimensions, but only visible pages acquire a bitmap.
        private Rect[] MeasurePages(out Size extent)
        {
            int count = session.Document.Count;
            double margin = ReadingMargin;
            if (layout == PageLayout.TwoPage && count > 1)
            {
                layoutStart = session.PageIndex / 2 * 2;
                Size first = ReadingPageSize(layoutStart);
                bool paired = layoutStart + 1 < count;
                Size second = paired ? ReadingPageSize(layoutStart + 1) : first;
                double factor = PageScale(first.Width + second.Width, Math.Max(first.Height, second.Height), PageGap + 2);
                Size a = FrameSize(first, factor), b = FrameSize(second, factor);
                double height = Math.Max(a.Height, b.Height);
                extent = new Size(2 * margin + a.Width + (paired ? PageGap + b.Width : 0), 2 * margin + height);
                var left = new Rect(new Point(margin, margin + (height - a.Height) / 2), a);
                if (!paired) return new[] { left };
                var right = new Rect(new Point(left.Right + PageGap, margin + (height - b.Height) / 2), b);
                return new[] { left, right };
            }

            layoutStart = continuousReading ? 0 : session.PageIndex;
            var bounds = new Rect[continuousReading ? count : 1];
            double top = margin, widest = 0;
            for (int i = 0; i < bounds.Length; i++)
            {
                var paper = ReadingPageSize(layoutStart + i);
                var frame = FrameSize(paper, PageScale(paper.Width, paper.Height));
                bounds[i] = new Rect(new Point(0, top), frame);
                widest = Math.Max(widest, frame.Width);
                top += frame.Height + PageGap;
            }
            for (int i = 0; i < bounds.Length; i++)
                bounds[i].X = margin + (widest - bounds[i].Width) / 2;
            extent = new Size(widest + 2 * margin, top - PageGap + margin);
            return bounds;
        }

        private bool InLayout(int index) => readingBounds != null && index >= layoutStart && index - layoutStart < readingBounds.Length;
        private Rect BoundsOf(int index) => readingBounds[index - layoutStart];
        private double StripInset => Math.Max(0, (Scroller.ViewportWidth - ReadingStrip.Width) / 2);
        private double StripTopInset => Math.Max(0, (Scroller.ViewportHeight - ReadingStrip.Height) / 2);

        private void RebuildReadingLayout(bool preservePosition = true, Point? pointer = null)
        {
            ShowLinkHint(null);
            int anchorIndex = session.PageIndex;
            Point? relative = null;
            if (preservePosition && InLayout(activeReadingIndex))
            {
                Point point = pointer ?? new Point(0, 0);
                double x = Scroller.HorizontalOffset + point.X - StripInset;
                double y = Scroller.VerticalOffset + point.Y - StripTopInset;
                int oldIndex = activeReadingIndex;
                if (pointer.HasValue)
                {
                    if (continuousReading) oldIndex = PageAtHeight(y);
                    else if (readingBounds.Length == 2) oldIndex = layoutStart + (x < readingBounds[0].Right + PageGap / 2 ? 0 : 1);
                    anchorIndex = oldIndex;
                }
                var old = BoundsOf(oldIndex);
                relative = new Point((x - old.Left) / old.Width, (y - old.Top) / old.Height);
            }

            var file = session.Document;
            var dpi = VisualTreeHelper.GetDpi(this);
            if (readingDocument != file || !dpi.Equals(readingDpi))
            {
                foreach (var tile in readingTiles.Values) ReadingStrip.Children.Remove(tile);
                readingTiles.Clear();
                pageLinks.Clear();
                if (readingDocument != file) pageSizes.Clear();
                readingDocument = file;
                readingDpi = dpi;
            }

            positioningReading = true;
            try
            {
                readingBounds = MeasurePages(out var extent);
                ReadingStrip.Width = extent.Width;
                ReadingStrip.Height = extent.Height;
                Scroller.UpdateLayout();
                if (relative.HasValue && InLayout(anchorIndex))
                {
                    var current = BoundsOf(anchorIndex);
                    double top = StripTopInset + current.Top + relative.Value.Y * current.Height - (pointer?.Y ?? 0);
                    double left = Scroller.HorizontalOffset;
                    if (pointer.HasValue) left = StripInset + current.Left + relative.Value.X * current.Width - pointer.Value.X;
                    Scroller.ScrollToVerticalOffset(top);
                    Scroller.ScrollToHorizontalOffset(left);
                }
                else AlignCurrentPage();
                Scroller.UpdateLayout();
                if (pointer.HasValue && continuousReading) FollowReadingPosition();
                UpdateReadingTiles();
            }
            finally { positioningReading = false; }
        }

        private void AlignCurrentPage()
        {
            Rect target = BoundsOf(session.PageIndex);
            double x = target.Left - ReadingMargin;
            if (continuousReading) x = Math.Min(x, Scroller.ScrollableWidth / 2);
            Scroller.ScrollToHorizontalOffset(x);
            Scroller.ScrollToVerticalOffset(continuousReading ? target.Top - ReadingMargin : 0);
        }

        private void GoToReadingPage()
        {
            positioningReading = true;
            try
            {
                AlignCurrentPage();
                Scroller.UpdateLayout();
                UpdateReadingTiles();
            }
            finally { positioningReading = false; }
        }

        private int PageAtHeight(double y)
        {
            int low = 0, high = readingBounds.Length - 1;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (readingBounds[mid].Bottom + PageGap / 2 < y) low = mid + 1;
                else high = mid;
            }
            return low;
        }

        private void ScrollReading(long steps)
        {
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + steps * ScrollStep);
            Scroller.UpdateLayout();
        }

        private void ReadingScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (e.HorizontalChange != 0 || e.VerticalChange != 0) ShowLinkHint(null);
            if (!continuousReading || positioningReading || readingBounds == null || page == null || e.VerticalChange == 0) return;
            Guard(() =>
            {
                FollowReadingPosition();
                UpdateReadingTiles();
            });
        }

        private void FollowReadingPosition()
        {
            if (Scroller.ScrollableHeight < 0.5) return;
            int index = PageAtHeight(Scroller.VerticalOffset + Scroller.ViewportHeight / 2);
            if (Scroller.VerticalOffset < 0.5) index = 0;
            else if (Scroller.VerticalOffset >= Scroller.ScrollableHeight - 0.5) index = readingBounds.Length - 1;
            if (!Overlay.IsMouseCaptured && index != session.PageIndex) SetCurrentPage(index, true, true);
        }

        private void RevealOnPage(PdfBox box)
        {
            // A short page can occupy less than half the viewport. Keep its search
            // match or comment active while WPF brings the rectangle into view.
            positioningReading = true;
            try
            {
                PageSurface.BringIntoView(ViewRect(box));
                Scroller.UpdateLayout();
                if (continuousReading) UpdateReadingTiles();
            }
            finally { positioningReading = false; }
        }

        private void UpdateReadingTiles()
        {
            int first = layoutStart, last = layoutStart + readingBounds.Length - 1;
            if (continuousReading)
            {
                double start = Scroller.VerticalOffset;
                first = PageAtHeight(start - ScrollStep);
                last = PageAtHeight(start + Scroller.ViewportHeight + ScrollStep);
            }
            int current = session.PageIndex;
            var keep = new HashSet<int> { displayedPhysicalPage };
            for (int i = first; i <= last; i++) keep.Add(session.Document.PhysicalPageIndex(i));
            foreach (int physical in readingTiles.Keys.Where(key => !keep.Contains(key)).ToArray())
            {
                ReadingStrip.Children.Remove(readingTiles[physical]);
                readingTiles.Remove(physical);
                pageLinks.Remove(physical);
            }
            for (int i = first; i <= last; i++) ShowReadingTile(i);
            if (current < first || current > last) ShowReadingTile(current);
            activeReadingIndex = current;
        }

        private void ShowReadingTile(int index)
        {
            int physical = session.Document.PhysicalPageIndex(index);
            if (!readingTiles.TryGetValue(physical, out var tile))
            {
                var preview = new Image { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
                tile = new Border { Background = Brushes.White, BorderBrush = (Brush)FindResource("PageEdge"),
                    BorderThickness = PageFrame.BorderThickness, Child = preview };
                readingTiles.Add(physical, tile);
                ReadingStrip.Children.Add(tile);
            }

            var image = (Image)tile.Child;
            Rect bounds = BoundsOf(index);
            bool current = index == session.PageIndex;
            if (tile.Width != bounds.Width || tile.Height != bounds.Height || image.Source == null)
            {
                double w = (bounds.Width - 2) * readingDpi.DpiScaleX, h = (bounds.Height - 2) * readingDpi.DpiScaleY;
                if (current) image.Source = page.Render(w, h);
                else using (var neighbor = session.Document.OpenPage(index)) image.Source = neighbor.Render(w, h);
            }
            tile.Width = bounds.Width;
            tile.Height = bounds.Height;
            tile.Tag = image.Tag = index;
            AutomationProperties.SetAutomationId(image, "ReadingPage" + (index + 1));
            Canvas.SetLeft(tile, bounds.Left);
            Canvas.SetTop(tile, bounds.Top);
            tile.Visibility = current ? Visibility.Hidden : Visibility.Visible;
            if (!current) return;

            Canvas.SetLeft(PageFrame, bounds.Left);
            Canvas.SetTop(PageFrame, bounds.Top);
            PageSurface.Width = bounds.Width - 2;
            PageSurface.Height = bounds.Height - 2;
            if (PageImage.Source == image.Source) return;
            PageImage.Source = image.Source;
            scale = PageSurface.Width / page.Width;
            if (!ZoomLabel.IsKeyboardFocusWithin) ZoomLabel.Text = ZoomText;
            DrawOverlays();
        }
    }
}
