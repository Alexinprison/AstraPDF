using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    internal sealed class PageEntry
    {
        public int Index { get; }
        public int Number => Index + 1;
        public PageEntry(int index) { Index = index; }
        public override string ToString() => string.Format(T("Page {0}", "第 {0} 页"), Number);
    }

    public partial class DocumentView
    {
        private enum ZoomMode { Whole, Width, Manual }
        private ZoomMode zoomMode = ZoomMode.Whole;
        private double scale = 1;
        private bool renderPending;
        private int searchGeneration;
        private TextRange searchRange, selection;
        private PdfBox? reviewBox;
        private int anchor = -1;
        private List<Point> ink;
        private Polyline inkPreview;
        private readonly Dictionary<int, BitmapSource> thumbnailCache = new Dictionary<int, BitmapSource>();

        private PdfFile thumbnailDocument;
        private int displayedPhysicalPage = -1;
        private readonly HashSet<Image> visibleThumbnails = new HashSet<Image>();
        private readonly HashSet<Image> pendingThumbnails = new HashSet<Image>();
        private bool thumbnailWorkScheduled;

        private void ShowPage(int index, bool syncList = true, bool resetViewport = true, bool reuseIfUnchanged = false, bool refreshReadingLayout = false)
        {
            if (session == null || index < 0 || index >= session.Document.Count) return;
            ResetWheelTravel();
            readingZoomPointer = null;
            bool changed = SetCurrentPage(index, syncList, reuseIfUnchanged);
            if (!IsVisible || Scroller.ActualWidth == 0)
            {
                ScheduleRender();
                return;
            }
            bool align = resetViewport && (changed || !reuseIfUnchanged);
            if (!InLayout(index) || refreshReadingLayout) RebuildReadingLayout(!align);
            else if (align) GoToReadingPage();
            else UpdateReadingTiles();
        }

        private bool SetCurrentPage(int index, bool syncList, bool reuseIfUnchanged)
        {
            int physical = session.Document.PhysicalPageIndex(index);
            bool samePage = reuseIfUnchanged && page != null && displayedPhysicalPage == physical;
            if (!samePage)
            {
                var next = session.Document.OpenPage(index);
                ReleasePage();
                page = next;
                displayedPhysicalPage = physical;
            }
            session.PageIndex = index;
            PageNumber.Text = (index + 1).ToString();
            PageTotal.Text = "/ " + session.Document.Count;
            Status.Text = "";
            if (syncList)
            {
                syncing = true;
                try
                {
                    if (ThumbList.SelectedItems.Count > 1) ThumbList.UnselectAll();
                    ThumbList.SelectedIndex = index;
                    ThumbList.ScrollIntoView(ThumbList.SelectedItem);
                }
                finally { syncing = false; }
            }
            if (samePage) return false;
            var reviews = page.Reviews();
            ReviewList.ItemsSource = reviews;
            NoReviews.Visibility = reviews.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            return true;
        }

        private void ScheduleRender()
        {
            if (renderPending || page == null) return;
            renderPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                renderPending = false;
                if (page == null || !IsVisible) return;
                Guard(RenderPage);
            }));
        }

        private void RenderPage()
        {
            var pointer = readingZoomPointer;
            readingZoomPointer = null;
            RebuildReadingLayout(pointer: pointer);
        }

        private double PageScale(double width, double height, double gutter = 0)
        {
            if (zoomMode == ZoomMode.Manual) return scale;
            double padding = ReadingMargin * 2 + 4;
            double scrollBar = immersive ? 0 : SystemParameters.VerticalScrollBarWidth;
            double w = Math.Max(40, Scroller.ActualWidth - padding - gutter - scrollBar);
            double h = Math.Max(40, Scroller.ActualHeight - padding);
            return zoomMode == ZoomMode.Width ? w / width : Math.Min(w / width, h / height);
        }

        private void ViewerSizeChanged(object sender, SizeChangedEventArgs e) => ScheduleRender();
        private void Navigate(long delta)
        {
            int step = layout == PageLayout.TwoPage ? 2 : 1;
            long group = session.PageIndex / step;
            long target = Math.Max(0, Math.Min((session.Document.Count - 1) / step, group + delta));
            if (target != group) Guard(() => ShowPage((int)(target * step)));
        }
        private void PreviousClick(object sender, RoutedEventArgs e) => Navigate(-1);
        private void NextClick(object sender, RoutedEventArgs e) => Navigate(1);
        private static string PageNumberError => T("Enter a page number within the document.", "请输入文档范围内的页码。");

        private void PageNumberKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; Scroller.Focus(); return; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (int.TryParse(PageNumber.Text, out int number) && number >= 1 && number <= session.Document.Count)
            {
                GoToPage(number);
                Scroller.Focus();
            }
            else
            {
                PageNumber.Text = (session.PageIndex + 1).ToString();
                PageNumber.SelectAll();
                Status.Text = PageNumberError;
            }
        }

        private void PageNumberLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (session != null) PageNumber.Text = (session.PageIndex + 1).ToString();
            if (Status.Text == PageNumberError) Status.Text = "";
        }

        // A scale of one is one WPF unit per PDF point (72/96 of actual size).
        private const double PercentPerScale = 100.0 * 72 / 96;
        private const int MinZoom = 9, MaxZoom = 600;
        private string ZoomText => Math.Round(scale * PercentPerScale) + "%";
        private static string ZoomError => T($"Enter a whole number from {MinZoom} to {MaxZoom} for zoom.",
            $"缩放比例请输入 {MinZoom} 到 {MaxZoom} 之间的整数。");

        private void ZoomBy(double factor, Point? pointer = null) => SetScale(scale * factor, pointer);

        private void SetScale(double requested, Point? pointer = null)
        {
            readingZoomPointer = pointer ?? new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
            zoomMode = ZoomMode.Manual;
            scale = Math.Max(MinZoom / PercentPerScale, Math.Min(MaxZoom / PercentPerScale, requested));
            ScheduleRender();
        }

        private void ZoomPressed(object sender, MouseButtonEventArgs e)
        {
            if (ZoomLabel.IsKeyboardFocusWithin) return;
            e.Handled = true;
            ZoomLabel.Focus();
        }
        private void ZoomFocused(object sender, KeyboardFocusChangedEventArgs e) => ZoomLabel.SelectAll();
        private void ZoomLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ZoomLabel.Text = ZoomText;
            if (Status.Text == ZoomError) Status.Text = "";
        }
        private void ZoomKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; Scroller.Focus(); return; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            string value = ZoomLabel.Text.Trim();
            if (value.EndsWith("%", StringComparison.Ordinal) || value.EndsWith("％", StringComparison.Ordinal))
                value = value.Substring(0, value.Length - 1).TrimEnd();
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int percent) ||
                percent < MinZoom || percent > MaxZoom)
            {
                Status.Text = ZoomError;
                ZoomLabel.SelectAll();
                return;
            }
            SetScale(percent / PercentPerScale);
            Scroller.Focus();
        }
        private void ZoomInClick(object sender, RoutedEventArgs e) => ZoomBy(1.2);
        private void ZoomOutClick(object sender, RoutedEventArgs e) => ZoomBy(1 / 1.2);
        private void FitWidthClick(object sender, RoutedEventArgs e) { zoomMode = ZoomMode.Width; ScheduleRender(); }
        private void FitPageClick(object sender, RoutedEventArgs e) { zoomMode = ZoomMode.Whole; ScheduleRender(); }

        private void ThumbnailContext(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is Image image && image.IsLoaded) RequestThumbnail(image);
        }
        private void ThumbnailLoaded(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            visibleThumbnails.Add(image);
            RequestThumbnail(image);
        }
        private void ThumbnailUnloaded(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            visibleThumbnails.Remove(image);
            pendingThumbnails.Remove(image);
        }
        private void RequestThumbnail(Image image)
        {
            if (session == null || !(image.DataContext is PageEntry entry) || entry.Index >= session.Document.Count)
            {
                image.Source = null;
                return;
            }
            int key = session.Document.PhysicalPageIndex(entry.Index);
            if (thumbnailDocument == session.Document && thumbnailCache.TryGetValue(key, out var cached))
            {
                image.Source = cached;
                pendingThumbnails.Remove(image);
                return;
            }
            image.Source = null;
            pendingThumbnails.Add(image);
            ScheduleThumbnailWork();
        }
        private void ScheduleThumbnailWork()
        {
            if (thumbnailWorkScheduled || pendingThumbnails.Count == 0) return;
            thumbnailWorkScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                thumbnailWorkScheduled = false;
                if (pendingThumbnails.Count == 0) return;
                var image = pendingThumbnails.First();
                pendingThumbnails.Remove(image);
                if (image.IsLoaded && session != null && image.DataContext is PageEntry entry && entry.Index < session.Document.Count)
                {
                    // Resolve the page at dispatch time; recycled tiles may now show a different page.
                    int key = session.Document.PhysicalPageIndex(entry.Index);
                    try
                    {
                        if (!thumbnailCache.TryGetValue(key, out var bitmap))
                        {
                            using (var thumbnail = session.Document.OpenPage(entry.Index))
                            {
                                double ratio = Math.Min(138 / thumbnail.Width, 160 / thumbnail.Height);
                                bitmap = thumbnail.Render(thumbnail.Width * ratio, thumbnail.Height * ratio);
                            }
                            if (thumbnailCache.Count >= 160) thumbnailCache.Remove(thumbnailCache.Keys.First());
                            thumbnailCache[key] = bitmap;
                        }
                        image.Source = bitmap;
                        image.ToolTip = null;
                    }
                    catch (Exception ex) { image.ToolTip = ex.Message; }
                }
                ScheduleThumbnailWork();
            }));
        }
        private void ThumbSelection(object sender, SelectionChangedEventArgs e)
        {
            if (syncing || e.AddedItems.Count == 0 || session == null) return;
            var item = (PageEntry)e.AddedItems[e.AddedItems.Count - 1];
            if (item.Index != session.PageIndex) Guard(() => ShowPage(item.Index, false));
        }

        private Point ToPdf(Point view) => page.FromView(new Point(
            Math.Max(0, Math.Min(1, view.X / PageSurface.Width)), Math.Max(0, Math.Min(1, view.Y / PageSurface.Height))));

        private Rect ViewRect(PdfBox box)
        {
            Point a = page.ToView(box.Left, box.Top), b = page.ToView(box.Right, box.Bottom);
            return new Rect(new Point(a.X * PageSurface.Width, a.Y * PageSurface.Height), new Point(b.X * PageSurface.Width, b.Y * PageSurface.Height));
        }
        private void Shade(PdfBox box, Color color, bool outline = false)
        {
            var rect = ViewRect(box);
            var visual = new Rectangle { Width = Math.Max(rect.Width, 1), Height = Math.Max(rect.Height, 1),
                Fill = new SolidColorBrush(color), IsHitTestVisible = false };
            if (outline) { visual.Stroke = Brushes.SeaGreen; visual.StrokeThickness = 1.5; }
            Canvas.SetLeft(visual, rect.Left);
            Canvas.SetTop(visual, rect.Top);
            Overlay.Children.Add(visual);
        }
        private void DrawOverlays()
        {
            Overlay.Children.Clear();
            if (page == null || immersive || double.IsNaN(PageSurface.Width)) return;
            foreach (var b in page.Boxes(searchRange)) Shade(b, Color.FromArgb(116, 255, 174, 67));
            foreach (var b in page.Boxes(selection)) Shade(b, Color.FromArgb(86, 46, 140, 171));
            if (reviewBox.HasValue) Shade(reviewBox.Value, Color.FromArgb(30, 22, 130, 95), true);
            if (inkPreview != null) Overlay.Children.Add(inkPreview);
        }

        private void PageDown(object sender, MouseButtonEventArgs e)
        {
            if (page == null || immersive || panButton.HasValue || PagesMode.IsChecked == true) return;
            Point view = e.GetPosition(Overlay), pdf = ToPdf(view);
            e.Handled = true;
            Guard(() =>
            {
                if (EditMode.IsChecked == true) { EditAt(pdf); return; }
                if (ReviewMode.IsChecked == true && NoteTool.IsChecked == true) { AddNoteAt(pdf); return; }
                if (ReviewMode.IsChecked == true && InkTool.IsChecked == true)
                {
                    ink = new List<Point> { pdf };
                    inkPreview = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(22, 105, 142)),
                        StrokeThickness = Math.Max(1, 1.6 * scale), IsHitTestVisible = false };
                    inkPreview.Points.Add(view);
                }
                else
                {
                    if (ReadMode.IsChecked == true) BeginLink(e);
                    // A link annotation also works on a page with an unreadable text layer.
                    try { anchor = page.CharacterAt(pdf, 4); }
                    catch (InvalidOperationException) when (pressedLink != null) { anchor = -1; }
                    selection = anchor >= 0 && pressedLink == null ? new TextRange(anchor, 1) : default;
                    if (anchor < 0 && pressedLink == null)
                    {
                        Status.Text = T("There is no selectable text here.", "此处没有可选择的文字。");
                        DrawOverlays();
                        return;
                    }
                }
                reviewBox = null;
                Overlay.CaptureMouse();
                DrawOverlays();
            });
        }
        private void PageMove(object sender, MouseEventArgs e)
        {
            if (!Overlay.IsMouseCaptured || page == null || StillClickingLink(e)) return;
            Point view = e.GetPosition(Overlay), pdf = ToPdf(view);
            if (ink != null)
            {
                if ((ink[ink.Count - 1] - pdf).Length < 0.6) return;
                ink.Add(pdf);
                inkPreview.Points.Add(view);
            }
            else if (anchor >= 0)
            {
                int end = page.CharacterAt(pdf, 9);
                if (end < 0) return;
                selection = TextRange.Between(anchor, end);
                DrawOverlays();
            }
        }
        private void PageUp(object sender, MouseButtonEventArgs e)
        {
            if (!Overlay.IsMouseCaptured || page == null) return;
            var link = FinishLink(e);
            if (link != null)
            {
                e.Handled = true;
                Overlay.ReleaseMouseCapture();
                FollowLink(link);
                return;
            }
            var stroke = ink;
            int start = anchor;
            if (start >= 0)
            {
                int end = page.CharacterAt(ToPdf(e.GetPosition(Overlay)), 9);
                if (end >= 0) selection = TextRange.Between(start, end);
            }
            Overlay.ReleaseMouseCapture();
            if (stroke?.Count >= 2) ChangePage("添加手写批注", p => p.AddInk(stroke));
            else if (start >= 0 && ReviewMode.IsChecked == true && HighlightTool.IsChecked == true)
            {
                var range = selection;
                ChangePage("高亮文字", p => p.Highlight(range));
            }
            else DrawOverlays();
            e.Handled = true;
        }
        private void CaptureLost(object sender, MouseEventArgs e)
        {
            pressedLink = null;
            anchor = -1; ink = null; inkPreview = null; DrawOverlays();
        }
        private void ChangePage(string label, Action<PdfPage> edit)
        {
            int index = session.PageIndex;
            Apply(label, index, file => { using (var working = file.OpenPage(index)) edit(working); }, keepViewport: true);
        }
        private void EditAt(Point pdf)
        {
            var target = page.TargetAt(pdf);
            if (target == null)
            {
                Status.Text = T("Click an editable text object. Text in scans, outlines or reusable graphics cannot be edited directly.", "请选中可编辑的文字对象。扫描图像、轮廓或复用图形中的文字无法直接修改。");
                return;
            }
            reviewBox = target.Box; DrawOverlays();
            var dialog = new InputDialog(Host, T("Edit existing text", "修改原有文字"), string.Format(T("Edit the selected text ({0}). Clear the field to remove it.", "修改所选文字（当前字体 {0}）。清空可以删除这一段。"), target.Font),
                target.Text, T("Fit longer text to the original width", "较长的新文字适应原宽"), true);
            if (dialog.ShowDialog() == true && dialog.Value != target.Text)
                ChangePage("修改文字", p => p.ReplaceText(target, dialog.Value, dialog.Option));
            reviewBox = null; DrawOverlays();
        }
        private void AddNoteAt(Point point)
        {
            var dialog = new InputDialog(Host, T("Add note", "添加便笺"), T("Note text", "便笺内容"), multiline: true);
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Value))
                ChangePage("添加便笺", p => p.AddNote(point, dialog.Value));
        }
        private void CopySelection()
        {
            if (page == null || selection.Count < 1) return;
            if (!session.Document.CanCopy) { Status.Text = T("This PDF restricts copying.", "此 PDF 的权限限制了复制。"); return; }
            Guard(() => { string value = page.SelectedText(selection); if (value.Length > 0) { Clipboard.SetText(value); Status.Text = T("Selected text copied", "已复制选中文字"); } });
        }
        private void ReviewSelection(object sender, SelectionChangedEventArgs e)
        {
            if (syncing) return;
            reviewBox = (ReviewList.SelectedItem as ReviewItem)?.Box;
            DrawOverlays();
            if (reviewBox.HasValue && !double.IsNaN(PageSurface.Width)) RevealOnPage(reviewBox.Value);
        }
        private void EditReviewClick(object sender, RoutedEventArgs e)
        {
            if (!(ReviewList.SelectedItem is ReviewItem item)) { Status.Text = T("Select a comment first.", "请先选择一条批注。"); return; }
            if (item.Locked || !session.Document.CanReview || item.Kind == 3)
            { MessageBox.Show(Host, item.Content, item.Label, MessageBoxButton.OK); return; }
            var dialog = new InputDialog(Host, T("Edit comment", "编辑批注"), item.Label + T(" · Comment text", " · 批注内容"), item.Content, multiline: true);
            if (dialog.ShowDialog() == true && dialog.Value != item.Content)
                ChangePage("编辑批注", p => p.ChangeReview(item, dialog.Value, false));
        }
        private void RemoveReviewClick(object sender, RoutedEventArgs e)
        {
            if (ReviewList.SelectedItem is ReviewItem item) ChangePage("删除批注", p => p.ChangeReview(item, "", true));
            else Status.Text = T("Select a comment first.", "请先选择一条批注。");
        }

        private void SearchTextChanged(object sender, TextChangedEventArgs e) { searchGeneration++; searchRange = default; if (page != null) DrawOverlays(); }
        private void SearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; Find((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1); }
            if (e.Key == Key.Escape) { SearchBox.Clear(); Scroller.Focus(); e.Handled = true; }
        }
        private void FindClick(object sender, RoutedEventArgs e) => Find(1);
        private void FindPreviousClick(object sender, RoutedEventArgs e) => Find(-1);
        private async void Find(int direction)
        {
            string query = SearchBox.Text;
            if (session == null || string.IsNullOrWhiteSpace(query)) { SearchBox.Focus(); return; }
            int generation = ++searchGeneration, origin = session.PageIndex, count = session.Document.Count;
            var last = searchRange;
            Status.Text = T("Searching…", "正在查找…");
            try
            {
                for (int step = 0; step <= count; step++)
                {
                    if (generation != searchGeneration || page == null) return;
                    int index = (origin + direction * step + count) % count;
                    List<TextRange> ranges;
                    using (var searched = session.Document.OpenPage(index)) ranges = searched.Find(query);
                    var ordered = direction > 0 ? ranges.AsEnumerable() : ranges.AsEnumerable().Reverse();
                    var next = ordered.FirstOrDefault(r => step != 0 || last.Count == 0 || (r.Start - last.Start) * direction > 0);
                    if (next.Count > 0)
                    {
                        var before = CurrentPosition();
                        if (session.PageIndex != index) { ShowPage(index); generation = searchGeneration; }
                        searchRange = next;
                        selection = default;
                        if (renderPending) await Dispatcher.Yield(DispatcherPriority.Background);
                        if (generation != searchGeneration || page == null || session.PageIndex != index || searchRange.Count == 0) return;
                        DrawOverlays();
                        var boxes = page.Boxes(next);
                        if (boxes.Count != 0) RevealOnPage(boxes[0]);
                        RememberJump(before);
                        Status.Text = string.Format(T("Page {0} · Match {1} of {2} on this page", "第 {0} 页 · 本页第 {1} / {2} 处"), index + 1, ranges.FindIndex(r => r.Start == next.Start) + 1, ranges.Count);
                        return;
                    }
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                searchRange = default; DrawOverlays(); Status.Text = string.Format(T("No matches for “{0}”.", "没有找到“{0}”。"), query);
            }
            catch (Exception ex) { Status.Text = ex.Message; }
        }
    }
}
