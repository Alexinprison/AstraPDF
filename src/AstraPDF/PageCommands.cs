using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using AstraPDF.Core;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private const string PageDragFormat = "AstraPDF.LocalPageSelection";
        private Point dragOrigin;
        private bool draggingPages;

        private int[] SelectedPages()
        {
            var selected = ThumbList.SelectedItems.Cast<PageEntry>().Select(p => p.Index).OrderBy(i => i).ToArray();
            return selected.Length > 0 ? selected : new[] { session.PageIndex };
        }

        private void DeleteClick(object sender, RoutedEventArgs e) => DeletePages(SelectedPages());

        private void DeletePages(int[] pages)
        {
            if (pages.Length == session.Document.Count) { Status.Text = Lang.T("The document must contain at least one page.", "文档至少需要保留一页。"); return; }
            int current = session.PageIndex;
            int focus = Math.Min(current - pages.Count(p => p < current), session.Document.Count - pages.Length - 1);
            Guard(() =>
            {
                session.DeletePages(pages, focus);
                RefreshDocument();
                Status.Text = Lang.T("Pages deleted · u to undo", "已删除页面 · 按 u 撤销");
            });
        }
        private void RotateClick(object sender, RoutedEventArgs e)
        {
            var pages = SelectedPages();
            Apply("旋转页面", session.PageIndex, f => f.RotatePages(pages));
        }
        private void Move(int[] pages, int destination)
        {
            if (destination < 0 || destination > session.Document.Count - pages.Length) return;
            if (pages.SequenceEqual(Enumerable.Range(destination, pages.Length))) return;
            Apply("移动页面", destination, f => f.MovePages(pages, destination));
        }
        private void MoveUpClick(object sender, RoutedEventArgs e) { var pages = SelectedPages(); Move(pages, pages[0] - 1); }
        private void MoveDownClick(object sender, RoutedEventArgs e)
        {
            var pages = SelectedPages();
            Move(pages, pages[pages.Length - 1] + 2 - pages.Length);
        }
        private void MoveToClick(object sender, RoutedEventArgs e)
        {
            var pages = SelectedPages();
            int max = session.Document.Count - pages.Length + 1;
            var prompt = Lang.T($"Enter the new starting page for the selection (1–{max}).",
                $"将所选 {pages.Length} 页连续移至哪个页码开始？（1–{max}）");
            var dialog = new InputDialog(Host, Lang.T("Move pages", "移动页面"), prompt, (pages[0] + 1).ToString());
            if (dialog.ShowDialog() != true) return;
            if (int.TryParse(dialog.Value, out int target) && target >= 1 && target <= max) Move(pages, target - 1);
            else Status.Text = Lang.T("Enter a valid destination page number.", "请输入有效的目标页码。");
        }
        private void ThumbMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (continuousReading) LeaveReading(false);
            dragOrigin = e.GetPosition(ThumbList);
        }
        private void ThumbMouseMove(object sender, MouseEventArgs e)
        {
            if (session == null || PagesMode.IsChecked != true || e.LeftButton != MouseButtonState.Pressed) return;
            Vector delta = e.GetPosition(ThumbList) - dragOrigin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (ThumbList.SelectedItems.Count == 0) return;
            draggingPages = true;
            try { DragDrop.DoDragDrop(ThumbList, new DataObject(PageDragFormat, SelectedPages()), DragDropEffects.Move); }
            finally { draggingPages = false; }
        }
        private void ThumbDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(PageDragFormat)) return;
            e.Handled = true;
            e.Effects = draggingPages ? DragDropEffects.Move : DragDropEffects.None;
            if (!draggingPages) return;
            double y = e.GetPosition(ThumbList).Y;
            if (ThumbnailScroll() is ScrollViewer scroll)
            {
                if (y < 18) scroll.LineUp();
                if (y > ThumbList.ActualHeight - 18) scroll.LineDown();
            }
        }
        private ScrollViewer ThumbnailScroll()
        {
            if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(ThumbList) == 0) return null;
            var border = System.Windows.Media.VisualTreeHelper.GetChild(ThumbList, 0) as Border;
            return border?.Child as ScrollViewer;
        }
        private void ThumbDrop(object sender, DragEventArgs e)
        {
            if (!draggingPages || !(e.Data.GetData(PageDragFormat) is int[] pages) || session == null) return;
            e.Handled = true;
            int before = session.Document.Count;
            if (ItemsControl.ContainerFromElement(ThumbList, e.OriginalSource as DependencyObject) is ListBoxItem item && item.DataContext is PageEntry target)
                before = target.Index + (e.GetPosition(item).Y > item.ActualHeight / 2 ? 1 : 0);
            Move(pages, before - pages.Count(i => i < before));
        }

        private void MergeClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = PdfFilter, Multiselect = true, InitialDirectory = System.IO.Path.GetDirectoryName(session.FilePath), Title = Lang.T("Insert PDFs after the current page", "在当前页之后插入 PDF") };
            if (dialog.ShowDialog(Host) == true) Merge(dialog.FileNames);
        }
        private void Merge(string[] paths)
        {
            Guard(() =>
            {
                var inputs = new List<DocumentSession>();
                try
                {
                    foreach (string path in paths)
                    {
                        var input = LoadFile(path);
                        if (input == null) return;
                        inputs.Add(input);
                    }
                    int first = session.PageIndex + 1;
                    Apply("合并 PDF", first, file =>
                    {
                        int insert = first;
                        foreach (var source in inputs)
                        {
                            file.InsertDocument(source.Document, insert);
                            insert += source.Document.Count;
                        }
                    });
                }
                finally { foreach (var input in inputs) input.Dispose(); }
            });
        }

        private string splitFolder;

        private void OpenOutputFolder(object sender, RoutedEventArgs e)
        {
            Guard(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                { FileName = splitFolder, UseShellExecute = true }));
        }

        private void SplitClick(object sender, RoutedEventArgs e)
        {
            int count = session.Document.Count;
            if (count < 2) { Status.Text = Lang.T("The document needs at least two pages to split.", "拆分至少需要两页。"); return; }
            var dialog = new SplitDialog(Host, count, session.PageIndex + 1, System.IO.Path.GetDirectoryName(session.FilePath), session.Document.IsEncrypted);
            if (dialog.ShowDialog() != true) return;
            Guard(() =>
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string directory;
                try { directory = session.Split(dialog.Folder, dialog.Cuts); }
                finally { Mouse.OverrideCursor = null; }
                Status.Text = Lang.T($"Saved {dialog.Cuts.Length + 1} PDFs", $"已拆分为 {dialog.Cuts.Length + 1} 份") + " · " + directory;
                Status.ToolTip = directory;
                splitFolder = directory;
                OutputFolderButton.ToolTip = directory;
                OutputFolderButton.Visibility = Visibility.Visible;
            });
        }
    }
}
