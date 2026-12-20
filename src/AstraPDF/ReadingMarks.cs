using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        // Marks belong to the open tab, independently of the PDF's own outline.
        private const string MarkLetters = "abcdefghijklmnopqrstuvwxyz";
        private readonly SortedDictionary<char, ReadingPosition> marks = new SortedDictionary<char, ReadingPosition>();
        private Key markPrefix;

        private bool HandleMarkKey(KeyEventArgs e, ModifierKeys mods)
        {
            if (markPrefix != Key.None)
            {
                if (e.IsRepeat) return true;
                bool set = markPrefix == Key.M;
                ClearPagePrefix();
                if (e.Key >= Key.A && e.Key <= Key.Z)
                {
                    char letter = MarkLetters[e.Key - Key.A];
                    if (set) SetMark(letter);
                    else JumpToMark(letter);
                }
                return e.Key != Key.Tab;
            }
            if (mods != ModifierKeys.None || (e.Key != Key.M && e.Key != Key.OemQuotes)) return false;
            ClearPagePrefix();
            if (e.IsRepeat) return true;
            markPrefix = e.Key;
            commandHint = e.Key == Key.M
                ? T("Mark this spot · press a–z or Esc to cancel", "标记当前位置 · 按 a–z 选择标记，Esc 取消")
                : T("Go to mark · press a–z or Esc to cancel", "返回标记 · 按 a–z 选择标记，Esc 取消");
            Status.Text = commandHint;
            return true;
        }

        private void SetMark(char letter)
        {
            if (!InLayout(session.PageIndex)) return;
            marks[letter] = CurrentPosition();
            UpdateReadingMarks();
            if (ReadingMarks.IsVisible)
            {
                ReadingMarks.UpdateLayout();
                int index = marks.Keys.TakeWhile(c => c < letter).Count();
                (ReadingMarks.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement)?.BringIntoView();
            }
            Status.Text = string.Format(T("Marked page {0} · press '{1} to return", "已标记第 {0} 页 · 按 '{1} 返回"),
                session.PageIndex + 1, letter);
        }

        private void JumpToMark(char letter)
        {
            if (!marks.TryGetValue(letter, out var location))
            {
                Status.Text = string.Format(T("Mark {0} is empty. Press m{0} to set it.", "未设置标记 {0}，按 m{0} 设置。"), letter);
                return;
            }
            int index = session.IndexOfPageId(location.PageId);
            if (index < 0)
            {
                Status.Text = T("The marked page is unavailable in this revision.", "当前文档版本中没有标记所指的页面。");
                return;
            }
            JumpToLocation(index, offset: location.Offset);
        }

        private void BookmarkPanelSizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Keep the embedded outline accessible even in a short comparison pane.
            MarkList.MaxHeight = Math.Min(112, Math.Max(28, e.NewSize.Height * 0.4));
        }

        private void UpdateReadingMarks()
        {
            if (ShowBookmarks.IsChecked != true || immersive) return;
            AddMarkButton.IsEnabled = marks.Count < MarkLetters.Length;
            ReadingMarks.ItemsSource = marks.Select(mark =>
            {
                int index = session.IndexOfPageId(mark.Value.PageId);
                string pageLabel = index < 0 ? T("Unavailable", "不可用") :
                    string.Format(T("Page {0}", "第 {0} 页"), index + 1);
                return new
                {
                    Letter = mark.Key, Page = pageLabel, Available = index >= 0,
                    Jump = string.Format(T("Mark {0} · {1} ('{0})", "标记 {0} · {1}（'{0}）"), mark.Key, pageLabel),
                    Remove = string.Format(T("Remove mark {0}", "移除标记 {0}"), mark.Key)
                };
            }).ToList();
        }

        private void AddMarkClick(object sender, RoutedEventArgs e)
        {
            char letter = MarkLetters.FirstOrDefault(c => !marks.ContainsKey(c));
            if (letter != default) SetMark(letter);
        }

        private void JumpMarkClick(object sender, RoutedEventArgs e) => JumpToMark((char)((FrameworkElement)sender).Tag);

        private void RemoveMarkClick(object sender, RoutedEventArgs e)
        {
            char letter = (char)((FrameworkElement)sender).Tag;
            marks.Remove(letter);
            UpdateReadingMarks();
            Status.Text = string.Format(T("Removed mark {0}", "已移除标记 {0}"), letter);
        }
    }
}
