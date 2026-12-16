using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView : UserControl
    {
        private DocumentSession session;
        private PdfPage page;
        private bool syncing;
        private Task<bool> activeSave;
        private string reservedPath;
        private bool leavingDocument;
        internal bool IsDirty => session?.IsDirty == true;
        internal bool HasPendingCloseWork => leavingDocument || activeSave != null || IsDirty;
        internal event EventHandler DocumentChanged;
        private TabHost Host => Window.GetWindow(this) as TabHost ?? Application.Current.MainWindow as TabHost;
        internal string DocumentPath => session?.FilePath;
        private static App DocumentApp => (App)Application.Current;
        private static string PdfFilter => T("PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*", "PDF 文档 (*.pdf)|*.pdf|所有文件 (*.*)|*.*");

        public DocumentView()
        {
            InitializeComponent();
            Lang.Apply(this);
            LanguagePicker.SelectedIndex = Lang.Chinese ? 1 : 0;
            UpdateCommands();
            SetupPageShortcuts();
            ThumbList.GotKeyboardFocus += (s, e) => { if (continuousReading) LeaveReading(false); };
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) CancelPan();
                else if (page != null && (PageImage.Source == null || !VisualTreeHelper.GetDpi(this).Equals(readingDpi)))
                    ScheduleRender();
            };
        }

        private void LanguageChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || LanguagePicker.SelectedIndex < 0 || (LanguagePicker.SelectedIndex == 1) == Lang.Chinese) return;
            Guard(() =>
            {
                Lang.SetChinese(LanguagePicker.SelectedIndex == 1);
                foreach (var view in Host.Documents) view.RefreshLanguage();
            });
            LanguagePicker.SelectedIndex = Lang.Chinese ? 1 : 0;
        }

        private void RefreshLanguage()
        {
            LanguagePicker.SelectedIndex = Lang.Chinese ? 1 : 0;
            Lang.Apply(this);
            UpdateCommands();
            UpdateModes();
            if (ReviewList.Items.Count > 0)
            {
                var selectedReview = ReviewList.SelectedItem;
                syncing = true;
                try { ReviewList.Items.Refresh(); ReviewList.SelectedItem = selectedReview; }
                finally { syncing = false; }
            }
            Status.Text = "";
            Status.ToolTip = null;
        }

        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { ShowError(ex.Message); }
        }

        private void ShowError(string message)
        {
            Status.Text = message;
            MessageBox.Show(Host, message, "AstraPDF", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private DocumentSession LoadFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            string password = null;
            while (true)
            {
                try { return new DocumentSession(path, bytes, password); }
                catch (PasswordNeeded)
                {
                    string message = (password == null ? T("Enter the document password", "请输入打开密码") : T("Incorrect password. Try again", "密码不正确，请重新输入")) + " · " + Path.GetFileName(path);
                    var dialog = new InputDialog(Host, T("Open protected PDF", "打开受保护的 PDF"), message, password: true);
                    if (dialog.ShowDialog() != true) return null;
                    password = dialog.Value;
                }
            }
        }

        internal bool HoldsPath(string fullPath) =>
            string.Equals(DocumentPath, fullPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(reservedPath, fullPath, StringComparison.OrdinalIgnoreCase);

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ScheduleRender();
        }

        internal void FocusDocument()
        {
            if (IsKeyboardFocusWithin) return;
            var previous = FocusManager.GetFocusedElement(this) as UIElement;
            if (previous != null && previous.IsVisible && previous.IsEnabled && previous.Focus()) return;
            if (session == null) ChooseButton.Focus();
            else Scroller.Focus();
        }

        internal void ShowOpenError(string path, Exception ex) =>
            ShowError(T("Could not open ", "无法打开 ") + path + "\n\n" + ex.Message);

        internal bool TryOpenDocument(string path)
        {
            if (session != null || leavingDocument) throw new InvalidOperationException();
            leavingDocument = true;
            reservedPath = path;
            try
            {
                session = LoadFile(path);
                if (session == null) return false;
                session.ReplacingDocument += ReleasePage;
                Welcome.Visibility = Visibility.Collapsed;
                Workspace.Visibility = Visibility.Visible;
                ReadMode.IsChecked = true;
                ShowThumbs.IsChecked = true;
                zoomMode = ZoomMode.Whole;
                RefreshDocument();
                Status.Text = T("Opened", "已打开");
                return true;
            }
            catch (Exception ex)
            {
                session?.Dispose();
                session = null;
                Welcome.Visibility = Visibility.Visible;
                Workspace.Visibility = Visibility.Collapsed;
                FileLabel.Text = "";
                FileLabel.ToolTip = null;
                UpdateCommands();
                ShowOpenError(path, ex);
                return false;
            }
            finally { reservedPath = null; leavingDocument = false; }
        }

        private void OpenClick(object sender, RoutedEventArgs e) => ChooseDocuments();

        internal void ChooseDocuments()
        {
            if (leavingDocument) return;
            var dialog = new OpenFileDialog { Filter = PdfFilter, Multiselect = true, Title = T("Open PDFs", "打开 PDF 文档") };
            if (dialog.ShowDialog(Host) == true) DocumentApp.OpenDocuments(dialog.FileNames, this);
        }

        // A background save can finish while a text editor or page dialog owns the
        // window. Let its click handler finish applying the edit before deciding to leave.
        internal static async Task WaitForDialogsAsync()
        {
            while (ComponentDispatcher.IsThreadModal)
            {
                var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler handler = (sender, args) => closed.TrySetResult(true);
                ComponentDispatcher.LeaveThreadModal += handler;
                try { await closed.Task; }
                finally { ComponentDispatcher.LeaveThreadModal -= handler; }
            }
        }

        internal async Task<bool> ConfirmCloseAsync()
        {
            if (leavingDocument) return false;
            leavingDocument = true;
            try { return await CanLeaveAsync(); }
            catch (Exception ex) { ShowError(ex.Message); return false; }
            finally { leavingDocument = false; }
        }

        private async Task<bool> CanLeaveAsync()
        {
            while (true)
            {
                if (activeSave != null && !await activeSave) return false;
                await WaitForDialogsAsync();
                if (activeSave != null) continue;
                if (session?.IsDirty != true) return true;
                string name = Path.GetFileName(session.FilePath);
                if (Host.Documents.Any(view => view != this && string.Equals(Path.GetFileName(view.DocumentPath), name, StringComparison.OrdinalIgnoreCase)))
                    name = session.FilePath;
                var answer = MessageBox.Show(Host, string.Format(T("Save changes to “{0}”?", "保存对“{0}”的修改吗？"), name),
                    T("Unsaved changes", "文档有未保存的修改"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                if (answer == MessageBoxResult.No) return true;
                if (answer != MessageBoxResult.Yes || !await SaveAsync(false)) return false;
                // Edits and undo remain available during saving. Check the live revision again.
            }
        }

        private async Task<bool> SaveAsync(bool choosePath)
        {
            if (session == null) return false;
            if (activeSave != null) return await activeSave;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            activeSave = done.Task;
            bool saved = false;
            try
            {
                string path = session.FilePath;
                if (choosePath)
                {
                    var dialog = new SaveFileDialog { Title = T("Save PDF as", "另存 PDF"), Filter = T("PDF documents (*.pdf)|*.pdf", "PDF 文档 (*.pdf)|*.pdf"), DefaultExt = ".pdf",
                        FileName = Path.GetFileNameWithoutExtension(path) + T("-edited.pdf", "-编辑.pdf"), InitialDirectory = Path.GetDirectoryName(path) };
                    if (dialog.ShowDialog(Host) != true) return false;
                    path = dialog.FileName;
                }

                path = Path.GetFullPath(path);
                if (DocumentApp.FindDocument(path, this) != null)
                {
                    ShowError(T("This file is open in another tab. Choose a different name or close that tab first.",
                        "这份文件已在另一个标签页中打开。请选择其他文件名，或先关闭那个标签页。") + "\n\n" + path);
                    return false;
                }
                reservedPath = path;
                var save = session.PrepareSave(path);
                string previousStatus = Status.Text;
                UpdateCommands();
                var sourceState = choosePath ? SourceFileState.Unchanged : await Task.Run(save.CheckSource);
                if (sourceState != SourceFileState.Unchanged)
                {
                    await WaitForDialogsAsync();
                    bool missing = sourceState == SourceFileState.Missing;
                    string question = missing
                        ? T("The PDF is no longer at this location. Create a new file here?", "原位置已找不到这份 PDF。要在这里重新创建文件吗？")
                        : T("The PDF on disk has different content. Overwrite it with your edits?", "磁盘上的 PDF 内容已更改。要用当前编辑的版本覆盖它吗？");
                    var answer = MessageBox.Show(Host, question + "\n\n" + path,
                        missing ? T("File not found", "找不到文件") : T("File changed", "文件已更改"),
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                    if (answer != MessageBoxResult.Yes) return false;
                }
                await save.WriteAsync();
                saved = true;
                if (Status.Text == previousStatus || string.IsNullOrEmpty(Status.Text))
                    Status.Text = session.IsDirty
                        ? T("File saved. Further changes are unsaved.", "文件已保存，后续修改仍待保存。")
                        : T("Saved to ", "已保存到 ") + path;
                return true;
            }
            catch (Exception ex)
            {
                await WaitForDialogsAsync();
                ShowError(T("Could not save the PDF. ", "未能保存 PDF。") + ex.Message);
                return false;
            }
            finally
            {
                reservedPath = null;
                activeSave = null;
                UpdateCommands();
                done.SetResult(saved);
            }
        }

        private async void SaveClick(object sender, RoutedEventArgs e) => await SaveAsync(false);
        private async void SaveAsClick(object sender, RoutedEventArgs e) => await SaveAsync(true);

        private void Apply(string label, int focus, Action<PdfFile> action, bool keepViewport = false)
        {
            Guard(() =>
            {
                Mouse.OverrideCursor = Cursors.Wait;
                try { session.Change(label, focus, action); }
                finally { Mouse.OverrideCursor = null; }
                RefreshDocument(keepViewport);
                Status.Text = string.Format(T("{0} · Ctrl+Z to undo", "已{0} · Ctrl+Z 撤销"), OperationName(label));
            });
        }

        private void UndoClick(object sender, RoutedEventArgs e)
        {
            if (session?.CanUndo != true) return;
            Guard(() => { string label = session.UndoLabel; session.Undo(); RefreshDocument(); Status.Text = T("Undid · ", "已撤销 · ") + OperationName(label); });
        }
        private void RedoClick(object sender, RoutedEventArgs e)
        {
            if (session?.CanRedo != true) return;
            Guard(() => { string label = session.RedoLabel; session.Redo(); RefreshDocument(); Status.Text = T("Redid · ", "已重做 · ") + OperationName(label); });
        }

        private static string OperationName(string operation)
        {
            switch (operation)
            {
                case "删除页面": return T("Delete pages", operation);
                case "旋转页面": return T("Rotate pages", operation);
                case "移动页面": return T("Move pages", operation);
                case "合并 PDF": return T("Merge PDFs", operation);
                case "添加手写批注": return T("Draw ink", operation);
                case "高亮文字": return T("Highlight text", operation);
                case "修改文字": return T("Edit text", operation);
                case "添加便笺": return T("Add note", operation);
                case "编辑批注": return T("Edit comment", operation);
                case "删除批注": return T("Delete comment", operation);
                default: return operation;
            }
        }

        private void UpdateCommands()
        {
            UndoButton.IsEnabled = session?.CanUndo == true;
            RedoButton.IsEnabled = session?.CanRedo == true;
            UndoButton.ToolTip = T("Undo", "撤销") + (UndoButton.IsEnabled ? " · " + OperationName(session.UndoLabel) : "") + " (u / Ctrl+Z)";
            RedoButton.ToolTip = T("Redo", "重做") + (RedoButton.IsEnabled ? " · " + OperationName(session.RedoLabel) : "") + " (Ctrl+Y)";
            SaveButton.IsEnabled = activeSave == null && session?.IsDirty == true;
            SaveAsButton.IsEnabled = activeSave == null && session != null;
            DocumentChanged?.Invoke(this, EventArgs.Empty);
            if (session == null) return;
            string filename = Path.GetFileName(session.FilePath);
            FileLabel.Text = activeSave != null ? T("Saving…  ·  ", "正在保存…  ·  ") + filename
                : filename + (session.IsDirty ? T("  ·  Unsaved", "  ·  未保存") : "");
            FileLabel.ToolTip = session.FilePath;
            EditMode.IsEnabled = session.Document.CanEdit;
            ReviewMode.IsEnabled = session.Document.CanReview;
            PagesMode.IsEnabled = session.Document.CanAssemble;
        }

        private void RefreshDocument(bool keepViewport = false)
        {
            UpdateCommands();
            searchGeneration++;
            var document = session.Document;
            if (thumbnailDocument != document)
            {
                thumbnailDocument = document;
                thumbnailCache.Clear();
            }
            syncing = true;
            try
            {
                var entries = ThumbList.ItemsSource as ObservableCollection<PageEntry>;
                int count = document.Count;
                // A one-page change only adds or removes the final logical page number.
                if (entries == null || Math.Abs(entries.Count - count) > 1)
                    ThumbList.ItemsSource = new ObservableCollection<PageEntry>(Enumerable.Range(0, count).Select(i => new PageEntry(i)));
                else if (entries.Count > count) entries.RemoveAt(count);
                else if (entries.Count < count) entries.Add(new PageEntry(count - 1));
                foreach (var image in visibleThumbnails) RequestThumbnail(image);
            }
            finally { syncing = false; }
            ShowPage(session.PageIndex, resetViewport: !keepViewport, reuseIfUnchanged: true, refreshReadingLayout: true);
            UpdateModes();
        }

        private void ReleasePage()
        {
            searchGeneration++;
            if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
            page?.Dispose();
            page = null;
            displayedPhysicalPage = -1;
            selection = default;
            searchRange = default;
            reviewBox = null;
            PageImage.Source = null;
            Overlay.Children.Clear();
        }

        internal void DisposeDocument()
        {
            CancelPan();
            session?.Dispose();
            session = null;
        }

        private void ModeChanged(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || session == null) return;
            if (ReviewMode.IsChecked == true) ShowNotes.IsChecked = true;
            if (PagesMode.IsChecked == true) ShowThumbs.IsChecked = true;
            UpdateModes();
        }
        private void ReviewToolChanged(object sender, RoutedEventArgs e) { if (IsLoaded) UpdateModes(); }
        private void SideChanged(object sender, RoutedEventArgs e) { if (IsLoaded) UpdateSidebar(); }

        private void UpdateModes()
        {
            bool review = ReviewMode.IsChecked == true;
            bool organize = PagesMode.IsChecked == true;
            ReviewTools.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            PageTools.Visibility = organize ? Visibility.Visible : Visibility.Collapsed;
            ModeHint.Visibility = review || organize ? Visibility.Collapsed : Visibility.Visible;
            ModeHint.Text = EditMode.IsChecked == true ? T("Click existing text on the page to edit it.", "单击页面上的原有文字进行修改。")
                : continuousReading ? T("J/K to scroll · H to select pages · number + G to jump", "J/K 上下滚动 · H 返回页面选择 · 页码加 G 跳转")
                : layout == PageLayout.TwoPage ? T("Click either page to select it · J/K to turn spreads · L for continuous scrolling", "单击左页或右页选中它 · J/K 翻动双页 · L 连续阅读")
                : T("J/K to turn pages · L to read continuously · number + G to jump · dd to delete · u to undo", "J/K 翻页 · L 连续阅读 · 页码加 G 跳转 · dd 删页 · u 撤销");
            ReviewHint.Text = NoteTool.IsChecked == true ? T("Click the page to place a note.", "单击页面放置便笺。") : InkTool.IsChecked == true ? T("Click and drag to draw on the page.", "按住鼠标在页面上书写。") : T("Drag across the text you want to highlight.", "拖选要高亮的文字。");
            Overlay.Cursor = ReadingStrip.Cursor = immersive || (!review && EditMode.IsChecked != true) ? Cursors.Arrow :
                review && HighlightTool.IsChecked != true ? Cursors.Cross : Cursors.IBeam;
            PageFrame.BorderBrush = (Brush)FindResource(
                !immersive && layout == PageLayout.TwoPage ? "Accent" : "PageEdge");
            UpdateSidebar();
        }

        private void UpdateSidebar()
        {
            bool showNotes = ShowNotes.IsChecked == true;
            ThumbList.Visibility = showNotes ? Visibility.Collapsed : Visibility.Visible;
            ReviewPanel.Visibility = showNotes ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FilesDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        private void FilesDropped(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths) || paths.Length == 0) return;
            e.Handled = true;
            if (!immersive && paths.Length > 1 && session != null && PagesMode.IsChecked == true) Merge(paths);
            else DocumentApp.OpenDocuments(paths, this);
        }
    }
}
