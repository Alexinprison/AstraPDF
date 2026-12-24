using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private static MenuItem DocumentCommand(string id, string label, Action action = null, string shortcut = null)
        {
            var item = new MenuItem { Header = label.Replace("_", "__"), InputGestureText = shortcut ?? "" };
            AutomationProperties.SetName(item, label);
            AutomationProperties.SetAutomationId(item, id);
            if (action != null) item.Click += (sender, e) => action();
            return item;
        }

        private void DocumentMenuClick(object sender, RoutedEventArgs e)
        {
            var host = Window.GetWindow(this) as TabHost;
            if (host == null) return;
            var documents = host.Documents.Where(d => d.DocumentPath != null).ToList();
            var menu = new ContextMenu { PlacementTarget = WindowsButton, Placement = PlacementMode.Bottom };
            var partners = new List<MenuItem>();
            for (int index = 0; index < documents.Count; index++)
            {
                var view = documents[index];
                string label = host.DocumentLabel(view);
                if (view.IsDirty) label += T(" (unsaved)", "（未保存）");
                var item = DocumentCommand("SwitchDocument" + (index + 1), label, () => host.ShowDocument(view));
                item.IsCheckable = true;
                item.IsChecked = view == host.ActiveDocument;
                item.ToolTip = view.DocumentPath;
                menu.Items.Add(item);
                if (view == this || DocumentPath == null) continue;
                string tileLabel = documents.Count == 2
                    ? string.Format(T("View side by side with {0}", "与 {0} 左右并排"), label) : label;
                var partner = DocumentCommand("TileWithDocument" + (index + 1), tileLabel, () => host.Compare(this, view));
                partner.ToolTip = view.DocumentPath;
                partners.Add(partner);
            }
            if (documents.Count > 0) menu.Items.Add(new Separator());
            var next = DocumentCommand("NextDocument", T("Next document", "下一个文档"), () => host.CycleDocument(1), "Ctrl+Tab");
            var previous = DocumentCommand("PreviousDocument", T("Previous document", "上一个文档"), () => host.CycleDocument(-1), "Ctrl+Shift+Tab");
            next.IsEnabled = previous.IsEnabled = documents.Count > 1;
            menu.Items.Add(next);
            menu.Items.Add(previous);

            var tile = partners.Count == 1 ? partners[0] : DocumentCommand("TileDocuments", T("View side by side with…", "选择文档左右并排…"));
            AutomationProperties.SetAutomationId(tile, "TileDocuments");
            if (partners.Count > 1)
                foreach (var partner in partners) tile.Items.Add(partner);
            tile.IsEnabled = partners.Count > 0;
            menu.Items.Add(tile);
            if (host.IsComparing)
                menu.Items.Add(DocumentCommand("EndComparison", T("End comparison", "结束并排"), host.EndComparison));
            menu.Items.Add(new Separator());
            if (session != null)
            {
                var export = DocumentCommand("ExportImage", T("Export page as PNG…", "导出当前页为 PNG…"), ExportImage, "Ctrl+Shift+E");
                export.IsEnabled = ExportImageCommand.IsEnabled;
                menu.Items.Add(export);
            }
            menu.Items.Add(DocumentCommand("CloseDocument", T("Close tab", "关闭标签"), () => host.RequestClose(this), "Ctrl+W"));
            menu.IsOpen = true;
        }

        private void DocumentSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (BottomBar == null) return;
            CloseModeMenu();
            UpdateToolbarHeight();
            if (!e.WidthChanged) return;
            double width = e.NewSize.Width;
            SetCommandRow(FileCommands, 2, width < 800);
            SetCommandRow(FindCommands, 1, width < 720);
            SetCommandRow(ZoomCommands, 3, width < 720);
            ZoomRule.Visibility = width < 720 ? Visibility.Collapsed : Visibility.Visible;
            UpdateSidebarWidth();
        }

        private void BottomSizeChanged(object sender, SizeChangedEventArgs e) => UpdateToolbarHeight();

        private void UpdateToolbarHeight()
        {
            // Leave room for the document and footer when the commands wrap onto several lines.
            double readingSpace = Math.Min(140, ActualHeight * 0.4);
            ToolbarViewport.MaxHeight = Math.Max(36, ActualHeight - BottomBar.ActualHeight - readingSpace);
        }

        private void UpdateSidebarWidth()
        {
            bool compact = ActualWidth < 560;
            SideTabs.Tag = compact ? "Compact" : null;
            double width = compact ? 134 : ShowBookmarks.IsChecked == true ? Math.Min(260, ActualWidth * 0.32) : 166;
            SidebarWidth.Width = new GridLength(immersive ? 0 : width);
        }

        private static void SetCommandRow(FrameworkElement commands, int normalColumn, bool wrap)
        {
            Grid.SetRow(commands, wrap ? 1 : 0);
            Grid.SetColumn(commands, wrap ? 0 : normalColumn);
            Grid.SetColumnSpan(commands, wrap ? normalColumn + 1 : 1);
            commands.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
    }
}
