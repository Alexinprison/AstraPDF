using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class TabHost : Window
    {
        private readonly List<DocumentView> documents = new List<DocumentView>();
        private DocumentView left, right;
        private bool selecting, approvedClose;
        private static App DocumentApp => (App)Application.Current;

        internal IReadOnlyList<DocumentView> Documents => documents;
        internal DocumentView ActiveDocument { get; private set; }
        internal bool IsClosingDocuments { get; private set; }
        internal bool IsComparing => right != null;

        public TabHost()
        {
            InitializeComponent();
        }

        internal void AddDocument(DocumentView view)
        {
            documents.Add(view);
            var label = new TextBlock { MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var close = new Button { Content = "×", FontSize = 17, Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(5,0,0,0) };
            close.Click += (sender, e) => { e.Handled = true; RequestClose(view); };
            var layout = new StackPanel { Orientation = Orientation.Horizontal };
            layout.Children.Add(label);
            layout.Children.Add(close);
            DocumentTabs.Items.Add(new ListBoxItem { Content = layout, Tag = view });
            view.Visibility = Visibility.Collapsed;
            PaneGrid.Children.Add(view);
            view.DocumentChanged += ViewChanged;
            view.PreviewGotKeyboardFocus += PaneFocused;
            view.PreviewMouseDown += PaneClicked;
            RefreshHeaders();
            ShowDocument(view);
        }

        internal void ShowDocument(DocumentView view)
        {
            if (view == null || !documents.Contains(view)) return;
            if (view != left && view != right)
            {
                left = view;
                right = null;
                LayoutPanes();
            }
            SelectView(view);
            FocusView(view);
        }

        private void FocusView(DocumentView view)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (view == ActiveDocument && view.IsVisible && view.IsEnabled && !view.IsKeyboardFocusWithin)
                    view.FocusDocument();
            }));
        }

        private void SelectView(DocumentView view)
        {
            if (ActiveDocument != view) { ActiveDocument?.CancelPan(); ActiveDocument?.CloseModeMenu(); }
            ActiveDocument = view;
            if (fullScreenReading) LayoutPanes();
            selecting = true;
            try
            {
                DocumentTabs.SelectedIndex = documents.IndexOf(view);
                if (DocumentTabs.SelectedItem != null) DocumentTabs.ScrollIntoView(DocumentTabs.SelectedItem);
            }
            finally { selecting = false; }
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            Title = ActiveDocument?.DocumentPath == null ? "AstraPDF" :
                (ActiveDocument.IsDirty ? "* " : "") + Path.GetFileName(ActiveDocument.DocumentPath) + " — AstraPDF";
        }

        private void TabSelected(object sender, SelectionChangedEventArgs e)
        {
            if (!selecting && DocumentTabs.SelectedItem is ListBoxItem item) ShowDocument((DocumentView)item.Tag);
        }

        private void TabMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (ActiveDocument != null && !e.Handled) FocusView(ActiveDocument);
        }

        private void PaneFocused(object sender, KeyboardFocusChangedEventArgs e) => ActivatePane((DocumentView)sender);
        private void PaneClicked(object sender, MouseButtonEventArgs e) => ActivatePane((DocumentView)sender);
        private void ActivatePane(DocumentView pane)
        {
            if (pane != ActiveDocument && (pane == left || pane == right)) SelectView(pane);
        }

        internal void CycleDocument(int direction)
        {
            var open = documents.Where(d => d.DocumentPath != null).ToList();
            if (open.Count == 0) return;
            int index = open.IndexOf(ActiveDocument);
            ShowDocument(open[(index + direction + open.Count) % open.Count]);
        }

        internal void Compare(DocumentView first, DocumentView other)
        {
            if (first == other || !documents.Contains(first) || !documents.Contains(other)) return;
            left = first;
            right = other;
            LayoutPanes();
            SelectView(first);
            FocusView(first);
        }

        internal void EndComparison()
        {
            left = ActiveDocument;
            right = null;
            LayoutPanes();
            if (left != null) FocusView(left);
        }

        private void EndComparisonClick(object sender, RoutedEventArgs e) => EndComparison();

        private void PaneSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (right != null && e.WidthChanged) LayoutPanes();
        }

        private void LayoutPanes()
        {
            var primary = fullScreenReading ? ActiveDocument : left;
            var secondary = fullScreenReading ? null : right;
            bool stacked = secondary != null && PaneGrid.ActualWidth < 600;
            var half = new GridLength(1, GridUnitType.Star);
            var zero = new GridLength(0);
            SecondColumn.Width = secondary != null && !stacked ? half : zero;
            DividerColumn.Width = secondary != null && !stacked ? new GridLength(2) : zero;
            SecondRow.Height = stacked ? half : zero;
            DividerRow.Height = stacked ? new GridLength(2) : zero;
            Grid.SetColumn(Divider, stacked ? 0 : 1);
            Grid.SetRow(Divider, stacked ? 1 : 0);
            EndComparisonButton.Visibility = Divider.Visibility = secondary == null ? Visibility.Collapsed : Visibility.Visible;
            foreach (var view in documents)
            {
                Grid.SetColumn(view, view == secondary && !stacked ? 2 : 0);
                Grid.SetRow(view, view == secondary && stacked ? 2 : 0);
                view.Visibility = view == primary || view == secondary ? Visibility.Visible : Visibility.Collapsed;
                view.SetImmersive(fullScreenReading && view == primary);
            }
        }

        private void ViewChanged(object sender, EventArgs e) => RefreshHeaders();

        internal string DocumentLabel(DocumentView view)
        {
            string path = view.DocumentPath;
            if (path == null) return "AstraPDF";
            string name = Path.GetFileName(path);
            var otherFolders = documents.Where(other => other != view &&
                string.Equals(name, Path.GetFileName(other.DocumentPath), StringComparison.OrdinalIgnoreCase))
                .Select(other => Path.GetDirectoryName(other.DocumentPath)).ToArray();
            if (otherFolders.Length == 0) return name;

            // Include only enough of the containing folder to distinguish same-name tabs.
            var folder = new DirectoryInfo(Path.GetDirectoryName(path));
            string suffix = folder.Name;
            while (folder.Parent != null && otherFolders.Any(other =>
                other.EndsWith(Path.DirectorySeparatorChar + suffix, StringComparison.OrdinalIgnoreCase)))
            {
                folder = folder.Parent;
                suffix = Path.Combine(folder.Name, suffix);
            }
            return name + " — " + suffix;
        }

        private void RefreshHeaders()
        {
            TabBar.Visibility = !fullScreenReading && documents.Any(d => d.DocumentPath != null) ? Visibility.Visible : Visibility.Collapsed;
            EndComparisonButton.Content = T("End comparison", "结束并排");
            AutomationProperties.SetName(DocumentTabs, T("Document tabs", "文档标签"));
            for (int i = 0; i < documents.Count; i++)
            {
                var view = documents[i];
                var tab = (ListBoxItem)DocumentTabs.Items[i];
                var header = (StackPanel)tab.Content;
                var label = (TextBlock)header.Children[0];
                var close = (Button)header.Children[1];
                string name = DocumentLabel(view);
                label.Text = (view.IsDirty ? "* " : "") + name;
                tab.ToolTip = view.DocumentPath;
                tab.Visibility = view.DocumentPath == null ? Visibility.Collapsed : Visibility.Visible;
                close.ToolTip = string.Format(T("Close {0}", "关闭 {0}"), name);
                AutomationProperties.SetName(tab, label.Text);
                AutomationProperties.SetName(close, (string)close.ToolTip);
                AutomationProperties.SetAutomationId(tab, "DocumentTab" + (i + 1));
                AutomationProperties.SetAutomationId(close, "CloseTab" + (i + 1));
                AutomationProperties.SetAutomationId(view, "DocumentView" + (i + 1));
            }
            UpdateTitle();
        }

        internal void RemoveDocument(DocumentView view)
        {
            int index = documents.IndexOf(view);
            if (index < 0) return;
            var next = ActiveDocument == view ? (view == left ? right : left) : ActiveDocument;
            view.DocumentChanged -= ViewChanged;
            view.PreviewMouseDown -= PaneClicked;
            view.PreviewGotKeyboardFocus -= PaneFocused;
            selecting = true;
            try { DocumentTabs.Items.RemoveAt(index); }
            finally { selecting = false; }
            documents.RemoveAt(index);
            PaneGrid.Children.Remove(view);
            view.DisposeDocument();
            if (approvedClose) return;
            if (next == null && documents.Count > 0) next = documents[Math.Min(index, documents.Count - 1)];
            if (view == left || view == right) { left = next; right = null; }
            LayoutPanes();
            SelectView(next);
            RefreshHeaders();
            if (next != null) FocusView(next);
        }

        internal async void RequestClose(DocumentView view)
        {
            if (IsClosingDocuments || !documents.Contains(view) || DocumentApp.IsOpeningDocument) return;
            if (documents.Count == 1) { Close(); return; }
            IsClosingDocuments = true;
            try
            {
                if (view.HasPendingCloseWork) ShowDocument(view);
                if (await view.ConfirmCloseAsync()) RemoveDocument(view);
            }
            finally
            {
                IsClosingDocuments = false;
                DocumentApp.ResumeOpenRequests();
            }
        }

        protected override async void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || approvedClose) return;
            e.Cancel = true;
            if (IsClosingDocuments || DocumentApp.IsOpeningDocument || DocumentApp.HasOpenRequests) return;
            IsClosingDocuments = true;
            try
            {
                // Finish this WPF Closing event before issuing the final Close().
                await Dispatcher.Yield(DispatcherPriority.Normal);
                // Keep the confirmed revisions stable while another tab is saving or asking the user.
                TabBar.IsEnabled = PaneGrid.IsEnabled = false;
                foreach (var view in documents.Where(d => d.HasPendingCloseWork).ToArray())
                {
                    ShowDocument(view);
                    if (!await view.ConfirmCloseAsync()) return;
                }
                if (!DocumentApp.TryCommitHostClose()) return;
                approvedClose = true;
                Close();
            }
            finally
            {
                if (!approvedClose)
                {
                    TabBar.IsEnabled = PaneGrid.IsEnabled = true;
                    IsClosingDocuments = false;
                    if (ActiveDocument != null) FocusView(ActiveDocument);
                    DocumentApp.ResumeOpenRequests();
                }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            foreach (var view in documents.ToArray()) RemoveDocument(view);
            base.OnClosed(e);
        }

        private void ShellKey(object sender, KeyEventArgs e)
        {
            if (IsClosingDocuments && !PaneGrid.IsEnabled) { e.Handled = true; return; }
            if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None && ActiveDocument?.DocumentPath != null)
            {
                e.Handled = true;
                if (!e.IsRepeat) ToggleFullScreen(ActiveDocument);
                return;
            }
            if (fullScreenReading && e.Key == Key.Escape)
            {
                e.Handled = true;
                ExitFullScreen();
                return;
            }
            if (ActiveDocument == null || (Keyboard.Modifiers != ModifierKeys.Control &&
                Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift))) return;
            if (ActiveDocument.LanguagePicker.IsDropDownOpen) return;
            if (fullScreenReading && (e.Key == Key.F || e.Key == Key.O || e.Key == Key.W ||
                (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control))) ExitFullScreen();
            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                if (!e.IsRepeat) CycleDocument((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            }
            else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (!e.IsRepeat) RequestClose(ActiveDocument);
            }
            else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control && !ActiveDocument.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                if (!e.IsRepeat) ActiveDocument.ChooseDocuments();
            }
        }

        private void ShellDeactivated(object sender, EventArgs e)
        {
            ActiveDocument?.ClearPagePrefix();
            foreach (var view in documents) view.CloseModeMenu();
            ActiveDocument?.CancelPan();
        }

        private void ShellDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        private void ShellDrop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths) || paths.Length == 0) return;
            e.Handled = true;
            DocumentApp.OpenDocuments(paths, ActiveDocument);
        }
    }
}
