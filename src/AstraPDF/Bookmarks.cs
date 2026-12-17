using System;
using System.Windows;
using System.Windows.Input;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private PdfFile bookmarkDocument;
        private int[] bookmarkPages;

        private void UpdateBookmarks()
        {
            var file = session?.Document;
            if (file == null) return;
            if (file != bookmarkDocument)
            {
                var entries = PdfBookmark.Read(file);
                bookmarkDocument = file;
                BookmarkTree.ItemsSource = entries;
                NoBookmarks.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (file.VisiblePages != bookmarkPages)
            {
                foreach (PdfBookmark item in BookmarkTree.Items) item.UpdatePageNumbers(file.VisiblePages);
            }
            bookmarkPages = file.VisiblePages;
        }

        private void BookmarkSelected(object sender, RoutedPropertyChangedEventArgs<object> e) =>
            JumpToBookmark(e.NewValue as PdfBookmark);

        private void BookmarkPressed(object sender, MouseButtonEventArgs e)
        {
            // Selecting an already highlighted entry does not raise SelectedItemChanged.
            if (((FrameworkElement)sender).DataContext == BookmarkTree.SelectedItem && e.ClickCount == 1)
                JumpToBookmark(BookmarkTree.SelectedItem as PdfBookmark);
        }

        private void BookmarkKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Space) return;
            e.Handled = true;
            JumpToBookmark(BookmarkTree.SelectedItem as PdfBookmark);
        }

        private void JumpToBookmark(PdfBookmark item)
        {
            if (item == null || bookmarkDocument != session?.Document || !BookmarkTree.IsVisible) return;
            if (!item.PageNumber.HasValue)
            {
                Status.Text = T("This bookmark has no available page in this document.", "此书签在当前文档中没有可跳转的页面。");
                return;
            }
            Guard(() =>
            {
                int index = item.PageNumber.Value - 1;
                if (session.PageIndex != index || !InLayout(index)) ShowPage(index);
                else
                {
                    Status.Text = "";
                    GoToReadingPage();
                }
                if (!InLayout(index) || (!item.Left.HasValue && !item.Top.HasValue)) return;

                // Convert through PDFium so crop boxes and page rotations use the same
                // coordinates as text selection. Keep the reader's zoom and layout.
                Point start = page.FromView(new Point(0, 0));
                Point position = page.ToView(item.Left ?? start.X, item.Top ?? start.Y);
                Rect bounds = BoundsOf(index);
                positioningReading = true;
                try
                {
                    double left = bounds.Left + Math.Min(1, Math.Max(0, position.X)) * bounds.Width;
                    double top = bounds.Top + Math.Min(1, Math.Max(0, position.Y)) * bounds.Height;
                    Scroller.ScrollToHorizontalOffset(left - ReadingMargin);
                    Scroller.ScrollToVerticalOffset(top - ReadingMargin);
                    Scroller.UpdateLayout();
                    UpdateReadingTiles();
                }
                finally { positioningReading = false; }
            });
        }
    }
}
