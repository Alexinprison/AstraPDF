using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private long? pageCountPrefix;
        private bool firstG;
        private string commandHint;
        private string deleteAddress;

        private void SetupPageShortcuts()
        {
            PreviewMouseDown += (s, e) => ClearPagePrefix();
            PreviewMouseWheel += (s, e) => ClearPagePrefix();
            PreviewGotKeyboardFocus += (s, e) => ClearPagePrefix();
            IsKeyboardFocusWithinChanged += (s, e) => { if (!IsKeyboardFocusWithin) ClearPagePrefix(); };
        }

        internal void ClearPagePrefix()
        {
            pageCountPrefix = null;
            firstG = false;
            deleteAddress = null;
            markPrefix = Key.None;
            if (commandHint != null && Status.Text == commandHint) Status.Text = "";
            commandHint = null;
        }

        private void GoToPage(long number)
        {
            if (number < 1 || number > session.Document.Count)
            {
                Status.Text = Lang.T($"Enter a page from 1 to {session.Document.Count}.", $"请输入 1 到 {session.Document.Count} 之间的页码。");
                return;
            }
            JumpToLocation((int)number - 1);
        }

        private static int PageDigit(Key key)
        {
            if (key >= Key.D0 && key <= Key.D9) return key - Key.D0;
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return key - Key.NumPad0;
            return -1;
        }

        private void ShowDeleteHint()
        {
            commandHint = string.IsNullOrWhiteSpace(deleteAddress)
                ? Lang.T("d · Press d to delete this page, or type a page or range (3-7) and press Enter.",
                    "d · 再按 d 删除当前页，或输入页码或范围（如 3-7）后按 Enter。")
                : Lang.T($"d{deleteAddress} · Enter to delete, Esc to cancel", $"d{deleteAddress} · Enter 删除，Esc 取消");
            Status.Text = commandHint;
        }

        private void CommitDeleteAddress()
        {
            string address = deleteAddress.Trim();
            ClearPagePrefix();
            if (address.StartsWith("+", StringComparison.Ordinal)) address = address.Substring(1).TrimStart();
            string[] endpoints = address.Split('-');
            int count = session.Document.Count;
            int last = 0;
            bool valid = int.TryParse(endpoints[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int first);
            if (endpoints.Length == 1) last = first;
            else if (endpoints.Length == 2)
                valid &= int.TryParse(endpoints[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out last);
            else valid = false;
            if (!valid || first < 1 || last < first || last > count)
            {
                Status.Text = Lang.T($"Enter a page or an ascending range between 1 and {count}.",
                    $"请输入 1 至 {count} 之间的页码或从小到大的范围。");
                return;
            }
            DeletePages(Enumerable.Range(first - 1, last - first + 1).ToArray());
        }

        // Absolute page addresses have variable length. Enter terminates the address so a pause
        // between digits or before the range separator can never commit a partial command.
        private void ContinueDeleteCommand(KeyEventArgs e, ModifierKeys mods)
        {
            if (e.Key == Key.D && mods == ModifierKeys.None && e.IsRepeat) return;
            if (e.Key == Key.D && string.IsNullOrWhiteSpace(deleteAddress) && mods == ModifierKeys.None)
            {
                ClearPagePrefix();
                DeletePages(new[] { session.PageIndex });
                return;
            }
            if (e.Key == Key.Enter) { CommitDeleteAddress(); return; }
            if (e.Key == Key.Escape) { ClearPagePrefix(); return; }
            if (e.Key == Key.Back)
            {
                if (deleteAddress.Length == 0) { ClearPagePrefix(); return; }
                deleteAddress = deleteAddress.Substring(0, deleteAddress.Length - 1);
                ShowDeleteHint();
                return;
            }
            int digit = PageDigit(e.Key);
            char next;
            if (digit >= 0 && mods == ModifierKeys.None) next = (char)('0' + digit);
            else if ((e.Key == Key.Subtract || e.Key == Key.OemMinus) && mods == ModifierKeys.None) next = '-';
            else if (e.Key == Key.Add || (e.Key == Key.OemPlus && mods == ModifierKeys.Shift)) next = '+';
            else if (e.Key == Key.Space) next = ' ';
            else if (e.Key >= Key.A && e.Key <= Key.Z) next = (char)('a' + (e.Key - Key.A));
            else next = '?';
            if (deleteAddress.Length >= 64)
            {
                ClearPagePrefix();
                Status.Text = Lang.T("Page address is too long. Command canceled.", "输入的页码过长，已取消命令。");
                return;
            }
            deleteAddress += next;
            ShowDeleteHint();
        }

        private bool HandlePageKeys(KeyEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return false;
            if (deleteAddress != null)
            {
                if (e.Key == Key.Tab) { ClearPagePrefix(); return false; }
                ContinueDeleteCommand(e, mods);
                return true;
            }
            if (HandleMarkKey(e, mods)) return true;
            if (!immersive && e.Key == Key.D && mods == ModifierKeys.None)
            {
                ClearPagePrefix();
                if (e.IsRepeat) return true;
                if (!session.Document.CanAssemble)
                {
                    Status.Text = Lang.T("This PDF restricts page organization.", "此 PDF 的权限限制了页面整理。");
                    return true;
                }
                deleteAddress = "";
                ShowDeleteHint();
                return true;
            }
            int digit = PageDigit(e.Key);
            if (digit >= 0 && mods == ModifierKeys.None)
            {
                firstG = false;
                pageCountPrefix = Math.Min((pageCountPrefix ?? 0) * 10 + digit, (long)int.MaxValue + 1);
                commandHint = Lang.T($"Go to page {pageCountPrefix} · press G", $"跳至第 {pageCountPrefix} 页 · 按 G 确认");
                Status.Text = commandHint;
                return true;
            }
            long? count = pageCountPrefix;
            bool secondG = firstG;
            ClearPagePrefix();
            if (e.Key == Key.G)
            {
                if (count.HasValue) GoToPage(count.Value);
                else if (mods == ModifierKeys.Shift) GoToPage(session.Document.Count);
                else if (secondG) GoToPage(1);
                else
                {
                    firstG = true;
                    Status.Text = commandHint = Lang.T("Press g again for the first page.", "再按一次 g 跳到首页。");
                }
                return true;
            }
            if (e.Key == Key.J || e.Key == Key.K)
            {
                long distance = (e.Key == Key.J ? 1 : -1) * (count ?? 1);
                if (continuousReading) Guard(() => ScrollReading(distance));
                else if (layout == PageLayout.TwoPage && !ThumbList.IsKeyboardFocusWithin) Navigate(distance);
                else
                {
                    int index = (int)Math.Max(0, Math.Min(session.Document.Count - 1, session.PageIndex + distance));
                    if (index != session.PageIndex) Guard(() => ShowPage(index));
                    else if (InLayout(index)) Guard(GoToReadingPage);
                }
                return true;
            }
            if (e.Key == Key.L || e.Key == Key.H)
            {
                if (!e.IsRepeat)
                    Guard(() => { if (e.Key == Key.L) EnterReading(); else LeaveReading(true); });
                return true;
            }
            if (!immersive && e.Key == Key.U && mods == ModifierKeys.None)
            {
                if (!e.IsRepeat) UndoClick(this, e);
                return true;
            }
            if (e.Key == Key.Delete && mods == ModifierKeys.None && ReviewList.IsKeyboardFocusWithin)
            {
                if (!e.IsRepeat) RemoveReviewClick(this, e);
                return true;
            }
            return false;
        }

        private async void WindowKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift) return;
            ShowLinkHint(null);
            if (Overlay.IsMouseCaptured)
            {
                if (e.Key == Key.Escape)
                {
                    Overlay.ReleaseMouseCapture();
                    selection = default;
                    DrawOverlays();
                }
                e.Handled = true;
                return;
            }
            if (HandleMenuKey(e)) { e.Handled = true; return; }
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers == ModifierKeys.Alt && (key == Key.Left || key == Key.Right) &&
                session != null && !LanguagePicker.IsDropDownOpen &&
                (!(Keyboard.FocusedElement is TextBoxBase) || SearchBox.IsKeyboardFocusWithin))
            {
                ClearPagePrefix();
                e.Handled = true;
                NavigateHistory(key == Key.Left);
                return;
            }
            if ((Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0 || LanguagePicker.IsDropDownOpen)
            { ClearPagePrefix(); return; }
            if (ctrl) ClearPagePrefix();
            if (ctrl && e.Key == Key.O) { e.Handled = true; OpenClick(this, e); return; }
            if (session == null) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.G)
            {
                e.Handled = true;
                PageNumber.Focus();
                PageNumber.SelectAll();
                return;
            }
            if (!immersive && ctrl && shift && e.Key == Key.E) { e.Handled = true; ExportImage(); return; }
            if (ctrl && e.Key == Key.F)
            {
                e.Handled = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
                if (FindCommands.ActualHeight <= ToolbarViewport.ViewportHeight) FindCommands.BringIntoView();
                else SearchBox.BringIntoView();
                return;
            }
            if (ctrl && e.Key == Key.S) { e.Handled = true; if (activeSave == null && (shift || session.IsDirty)) await SaveAsync(shift); return; }
            if (e.Key == Key.F3) { ClearPagePrefix(); e.Handled = true; Find(shift ? -1 : 1); return; }
            if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is PasswordBox) return;
            if (HandlePageKeys(e)) { e.Handled = true; return; }
            if (!immersive && ReviewMode.IsChecked == true && Keyboard.Modifiers == ModifierKeys.None &&
                (e.Key == Key.P || e.Key == Key.E))
            {
                (e.Key == Key.P ? InkTool : EraserTool).IsChecked = true;
                ShowNotes.IsChecked = true;
                Scroller.Focus();
            }
            else if (!immersive && ctrl && e.Key == Key.Z) { if (shift) RedoClick(this, e); else UndoClick(this, e); }
            else if (!immersive && ctrl && e.Key == Key.Y) RedoClick(this, e);
            else if (ctrl && e.Key == Key.C) CopySelection();
            else if ((ctrl || immersive) && (e.Key == Key.Add || e.Key == Key.OemPlus)) ZoomBy(1.2);
            else if ((ctrl || immersive) && (e.Key == Key.Subtract || e.Key == Key.OemMinus)) ZoomBy(1 / 1.2);
            else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) FitPageClick(this, e);
            else if (ctrl && !shift && PageDigit(e.Key) == 1) SetScale(100 / PercentPerScale);
            else if (ctrl && !shift && PageDigit(e.Key) == 2) FitWidthClick(this, e);
            else if (immersive && (e.Key == Key.Right || e.Key == Key.Left)) Navigate(e.Key == Key.Right ? 1 : -1);
            else if (immersive && e.Key == Key.Space) Navigate(shift ? -1 : 1);
            else if (e.Key == Key.PageDown) Navigate(1);
            else if (e.Key == Key.PageUp) Navigate(-1);
            else if (e.Key == Key.Escape) { CancelPan(); selection = default; searchRange = default; reviewBox = null; DrawOverlays(); }
            else return;
            e.Handled = true;
        }
    }
}
