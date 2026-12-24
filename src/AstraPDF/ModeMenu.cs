using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private readonly DispatcherTimer menuDelay = new DispatcherTimer();
        private RadioButton menuOwner;

        private void SetupModeMenu()
        {
            BindPageAction(MergeCommand, MergeClick);
            BindPageAction(SplitCommand, SplitClick);
            BindPageAction(MoveUpCommand, MoveUpClick);
            BindPageAction(MoveDownCommand, MoveDownClick);
            BindPageAction(MoveToCommand, MoveToClick);
            BindPageAction(RotateCommand, RotateClick);
            BindPageAction(DeleteCommand, DeleteClick);

            menuDelay.Tick += (s, e) =>
            {
                menuDelay.Stop();
                if (PagesMode.IsMouseOver && Mouse.Captured == null) OpenModeMenu(PagesMode, preview: true);
                else if (menuOwner?.IsMouseOver != true && !ModeMenu.IsMouseOver && !ModeMenu.IsKeyboardFocusWithin)
                    CloseModeMenu();
            };
            PagesMode.MouseLeave += MenuMouseLeave;
            ReviewMode.MouseLeave += MenuMouseLeave;
            ModeMenu.MouseLeave += MenuMouseLeave;
            ModeMenu.MouseEnter += (s, e) => menuDelay.Stop();
            PreviewMouseDown += (s, e) =>
            {
                if (menuOwner != null && e.OriginalSource is UIElement target &&
                    !ModeMenu.IsAncestorOf(target) && !menuOwner.IsAncestorOf(target) && target != menuOwner)
                    CloseModeMenu();
            };
            ToolbarViewport.ScrollChanged += (s, e) => { if (e.VerticalChange != 0) CloseModeMenu(); };
        }

        private void BindPageAction(Button button, RoutedEventHandler action)
        {
            button.Click += (sender, e) =>
            {
                if (session == null || !PagesMode.IsEnabled || immersive) return;
                PagesMode.IsChecked = true;
                ShowThumbs.IsChecked = true;
                CloseModeMenu();
                Scroller.Focus();
                action(sender, e);
            };
        }

        private void PagesModeEnter(object sender, MouseEventArgs e)
        {
            if (!PagesMode.IsEnabled || menuOwner == PagesMode || Mouse.Captured != null) return;
            menuDelay.Stop();
            menuDelay.Interval = TimeSpan.FromMilliseconds(320);
            menuDelay.Start();
        }

        private void MenuMouseLeave(object sender, MouseEventArgs e)
        {
            if (sender != menuOwner && sender != ModeMenu && sender != PagesMode) return;
            menuDelay.Stop();
            if (menuOwner == null) return;
            // Allow the pointer to cross the gap between the tab and the flyout.
            menuDelay.Interval = TimeSpan.FromMilliseconds(180);
            menuDelay.Start();
        }

        private void ModeMenuClick(object sender, RoutedEventArgs e) => OpenModeMenu((RadioButton)sender);

        private void OpenModeMenu(RadioButton owner, bool preview = false)
        {
            menuDelay.Stop();
            if (session == null || !owner.IsVisible || !owner.IsEnabled || immersive) return;
            bool review = owner == ReviewMode;
            if (!preview)
            {
                (review ? ShowNotes : ShowThumbs).IsChecked = true;
                // On narrow panes, focusing the tab may still have a pending scroll.
                // Finish it before the flyout is positioned and starts watching for scrolling.
                owner.BringIntoView();
                ToolbarViewport.UpdateLayout();
            }
            if (owner == menuOwner) return;
            menuOwner = owner;
            ToolTipService.SetIsEnabled(ReviewMode, !review);
            ReviewTools.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            PageTools.Visibility = review ? Visibility.Collapsed : Visibility.Visible;
            Point origin = owner.TranslatePoint(new Point(0, owner.ActualHeight), this);
            if (review) origin.X = Math.Max(origin.X, Sidebar.ActualWidth + 3);
            ReviewTools.Columns = ActualWidth < 310 ? 1 : 2;
            ModeMenu.Width = review && ReviewTools.Columns == 2 ? 316 : 196;
            ModeMenu.MaxWidth = ActualWidth;
            ModeMenu.MaxHeight = Math.Max(0, ActualHeight - origin.Y - 4);
            Canvas.SetLeft(ModeMenu, Math.Max(0, Math.Min(origin.X, ActualWidth - ModeMenu.Width - 4)));
            Canvas.SetTop(ModeMenu, origin.Y);
            ModeMenu.Visibility = Visibility.Visible;
            ModeMenuScroll.ScrollToTop();
        }

        internal void CloseModeMenu()
        {
            menuDelay.Stop();
            if (menuOwner == null) return;
            menuOwner = null;
            ModeMenu.Visibility = Visibility.Collapsed;
            ToolTipService.SetIsEnabled(ReviewMode, true);
        }

        private void ReviewChoiceClick(object sender, RoutedEventArgs e)
        {
            CloseModeMenu();
            Scroller.Focus();
        }

        private bool HandleMenuKey(KeyEventArgs e)
        {
            menuDelay.Stop();
            // Enter and Space belong to a pending d<address> command even when the tab has focus.
            if (deleteAddress != null) return false;
            var tab = Keyboard.FocusedElement as RadioButton;
            if (Keyboard.Modifiers == ModifierKeys.None && (tab == ReviewMode || tab == PagesMode) &&
                (e.Key == Key.Down || e.Key == Key.Enter || e.Key == Key.Space))
            {
                tab.IsChecked = true;
                OpenModeMenu(tab);
                ModeMenu.UpdateLayout();
                if (tab == PagesMode) MergeCommand.Focus();
                else ReviewTools.Children.OfType<RadioButton>().First(t => t.IsChecked == true).Focus();
                return true;
            }
            if (menuOwner == null) return false;
            if (e.Key == Key.Escape)
            {
                if (ModeMenu.IsKeyboardFocusWithin) menuOwner.Focus();
                CloseModeMenu();
                return true;
            }
            if (ModeMenu.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.None)
            {
                bool review = menuOwner == ReviewMode;
                bool vertical = e.Key == Key.Up || e.Key == Key.Down;
                if (vertical || (review && (e.Key == Key.Left || e.Key == Key.Right)))
                {
                    Panel panel = review ? (Panel)ReviewTools : PageTools;
                    var items = panel.Children.OfType<ButtonBase>().ToArray();
                    int current = Array.IndexOf(items, Keyboard.FocusedElement);
                    int step = review && vertical ? ReviewTools.Columns : 1;
                    if (e.Key == Key.Up || e.Key == Key.Left) step = -step;
                    int next = current;
                    for (int i = 0; i < items.Length; ++i)
                    {
                        next = (next + items.Length + step) % items.Length;
                        if (items[next].IsEnabled && items[next].Focus()) break;
                    }
                    return true;
                }
                if (e.Key == Key.Enter && tab != null)
                {
                    tab.IsChecked = true;
                    ReviewChoiceClick(tab, e);
                    return true;
                }
                if (e.Key == Key.Space || e.Key == Key.Enter) return false;
            }
            if (ModeMenu.IsKeyboardFocusWithin) menuOwner.Focus();
            CloseModeMenu();
            return false;
        }

        private void UpdateModeTips()
        {
            ReadMode.ToolTip = continuousReading
                ? T("J/K to scroll · H to select pages · number + G to jump", "J/K 上下滚动 · H 返回页面选择 · 页码加 G 跳转")
                : layout == PageLayout.TwoPage
                    ? T("Click either page to select it · J/K to turn spreads\nL for continuous scrolling · number + G to jump",
                        "单击左页或右页选中它 · J/K 翻动双页\nL 连续阅读 · 页码加 G 跳转")
                    : T("J/K to turn pages · L to read continuously\nNumber + G to jump · dd to delete · u to undo",
                        "J/K 翻页 · L 连续阅读\n页码加 G 跳转 · dd 删页 · u 撤销");
            ReadMode.ToolTip += T("\nClick a link to jump · Alt+← back · Alt+→ forward",
                "\n单击链接跳转 · Alt+← 后退 · Alt+→ 前进");
            ReadMode.ToolTip += T("\nCtrl+G to go to a page · ma to mark · 'a to return",
                "\nCtrl+G 输入页码 · ma 标记位置 · 'a 返回标记");
            EditMode.ToolTip = T("Click existing text on the page to edit it.", "单击页面上的原有文字进行修改。");
            foreach (var choice in reviewChoices) choice.Key.ToolTip = ToolInstruction(choice.Value);
            ReviewMode.ToolTip = ActiveChoice().Content + " · " + ToolInstruction(tool) +
                T("\nClick Review to choose a tool.", "\n单击“审阅”选择工具。");
            foreach (var mode in new[] { ReadMode, EditMode, ReviewMode })
                AutomationProperties.SetHelpText(mode, (string)mode.ToolTip);
            AutomationProperties.SetHelpText(PagesMode, T("Open page actions or drag thumbnails to reorder pages.", "打开页面操作菜单，或拖动缩略图调整顺序。"));
        }
    }
}
