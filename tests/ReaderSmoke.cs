using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AstraPDF.Core;
using System.Windows.Threading;

namespace AstraPDF.Tests
{
    internal sealed partial class ReaderSmoke
    {
        private readonly string root;
        private readonly StreamWriter log;
        private readonly App app;
        private TabHost host;
        private DocumentView view;

        private ReaderSmoke(string directory, StreamWriter results)
        {
            root = directory;
            log = results;
            app = new App();
            app.InitializeComponent();
        }

        internal static int Run(string root)
        {
            using (var log = new StreamWriter(Path.Combine(root, "results.log")) { AutoFlush = true })
            {
                try
                {
                    var smoke = new ReaderSmoke(root, log);
                    smoke.app.DispatcherUnhandledException += (s, e) => { log.WriteLine(e.Exception); Environment.Exit(1); };
                    smoke.app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(smoke.Test));
                    return smoke.app.Run();
                }
                catch (Exception ex) { log.WriteLine(ex); return 1; }
            }
        }

        private void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidDataException(description);
            log.WriteLine("OK " + description);
        }

        private Task Idle() => app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

        private async Task Open(string name, byte[] bytes)
        {
            string path = Path.Combine(root, name + ".pdf");
            File.WriteAllBytes(path, bytes);
            app.OpenDocuments(new[] { path });
            for (int i = 0; i < 200 && app.FindDocument(path) == null; i++) await Task.Delay(20);
            await Idle();
            view = app.FindDocument(path);
            Check(view != null && view == host.ActiveDocument && view.PageImage.Source != null, "open " + name);
            view.Scroller.Focus();
        }

        // Keyboard state belongs only to the test thread's input queue. Route events directly to WPF.
        [DllImport("user32")] private static extern bool SetKeyboardState(byte[] state);
        private static void WithKey(int key, Action action)
        {
            var state = new byte[256];
            if (key != 0) state[key] = 128;
            if (key >= 16 && key <= 18) state[160 + (key - 16) * 2] = 128;
            if (!SetKeyboardState(state)) throw new InvalidOperationException("Cannot set test input state");
            try { action(); }
            finally { SetKeyboardState(new byte[256]); }
        }

        private void Press(Key key, int modifier = 0) => WithKey(modifier, () =>
        {
            var target = Keyboard.FocusedElement as UIElement ?? view.Scroller;
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host), Environment.TickCount, key);
            e.RoutedEvent = Keyboard.PreviewKeyDownEvent;
            target.RaiseEvent(e);
            if (!e.Handled) { e.RoutedEvent = Keyboard.KeyDownEvent; target.RaiseEvent(e); }
        });

        private void Choose(RadioButton choice)
        {
            choice.IsChecked = true;
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, choice));
            view.UpdateLayout();
        }

        private void FillDialog(string value)
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = app.Windows.OfType<InputDialog>().Single();
                ((StackPanel)dialog.Content).Children.OfType<TextBox>().Single().Text = value;
                dialog.DialogResult = true;
            }));
        }

        private async Task Save()
        {
            view.Scroller.Focus();
            Press(Key.S, 17);
            for (int i = 0; i < 250 && view.HasPendingCloseWork; i++) await Task.Delay(20);
            Check(!view.HasPendingCloseWork, "Ctrl+S saves all changes");
        }

        private async Task TestReview()
        {
            view.ReviewMode.IsChecked = true;
            await Idle();
            Check(view.ModeMenu.IsVisible && view.ReviewTools.Children.Count == 12, "review tool menu");
            Screenshot("menu");
            Choose(view.InkTool);
            Check(view.ReviewColors.IsVisible && view.SizeSlider.IsVisible, "pen style controls");
            for (int i = 0; i <= 1; ++i)
            {
                view.LanguagePicker.SelectedIndex = i;
                await Idle();
                view.ReviewMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                ToolMenuCapture(i == 0 ? "review-en" : "review-zh");
                view.CloseModeMenu();
            }
            view.LanguagePicker.SelectedIndex = 0;
            view.ReviewMode.Focus();
            Press(Key.Down);
            Press(Key.Right);
            Press(Key.Enter);
            Check(view.EraserTool.IsChecked == true && !view.ModeMenu.IsVisible, "keyboard review menu");
            Press(Key.P);
            Check(view.InkTool.IsChecked == true, "P selects the pen");
            view.SizeSlider.Value = 4;
            ((RadioButton)view.ReviewColors.Children[2]).IsChecked = true;
            Drag(.1, .7, .4, .7, true);
            Check(view.ReviewList.Items.Count == 0 && !view.IsDirty && !view.Overlay.IsMouseCaptured, "Esc cancels a stroke");
            Drag(.1, .7, .4, .7);
            await Idle();
            Check(view.ReviewList.Items.Count == 1 && view.IsDirty, "pen drag creates one annotation");
            Press(Key.U);
            await Idle();
            Check(view.ReviewList.Items.Count == 0 && !view.IsDirty, "undo ink");
            Press(Key.Y, 17);
            Drag(.1, .8, .4, .8);
            await Idle();
            Check(view.ReviewList.Items.Count == 2, "redo and draw");
            Screenshot("ink");
            Press(Key.E);
            Check(view.EraserTool.IsChecked == true, "E selects the eraser");
            view.UpdateLayout();
            Drag(.2, .65, .2, .85, true);
            Check(view.ReviewList.Items.Count == 2, "cancel eraser preview");
            Drag(.2, .65, .2, .85);
            Check(view.ReviewList.Items.Count == 0, "one sweep erases two strokes");
            Press(Key.Z, 17);
            Check(view.ReviewList.Items.Count == 2, "one Ctrl+Z restores both strokes");
            view.QuickEraser.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(view.InkTool.IsChecked == true && view.SizeSlider.Value == 4 &&
                ((RadioButton)view.ReviewColors.Children[2]).IsChecked == true, "return to pen with per-tool style");

            Choose(view.HighlightTool);
            Drag(.108, .375, .351, .375);
            Choose(view.UnderlineTool);
            Drag(.108, .375, .265, .455);
            Choose(view.SquigglyTool);
            Drag(.107, .455, .27, .455);
            Choose(view.StrikeoutTool);
            Drag(.245, .375, .35, .375);
            Check(view.ReviewList.Items.Cast<ReviewItem>().Skip(2).Select(r => r.Kind).SequenceEqual(new[] { 9, 10, 11, 12 }),
                "all four text markups");
            Check(((ReviewItem)view.ReviewList.Items[3]).Content.Contains("Second"), "multiline text selection");

            Choose(view.RectangleTool);
            Drag(.62, .47, .44, .3);
            Choose(view.EllipseTool);
            Drag(.72, .3, .9, .47);
            Choose(view.LineTool);
            Drag(.55, .68, .85, .68);
            Choose(view.ArrowTool);
            Drag(.56, .84, .91, .76);
            Check(view.ReviewList.Items.Count == 10 && ((ReviewItem)view.ReviewList.Items[9]).IsArrow,
                "rectangle, ellipse, line and arrow");
            Choose(view.NoteTool);
            FillDialog("Check formula");
            Drag(.15, .52, .15, .52);
            Choose(view.TextBoxTool);
            FillDialog("中文 / Note");
            Drag(.42, .51, .42, .51);
            await Idle();
            Check(view.ReviewList.Items.Count == 12 && ((ReviewItem)view.ReviewList.Items[11]).CanEditText, "note and visible text");
            view.ReviewList.SelectedIndex = 11;
            FillDialog("复核 / Checked");
            view.ReviewList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
            await Idle();
            Check(((ReviewItem)view.ReviewList.Items[11]).Content == "复核 / Checked", "edit text box through sidebar");
            view.LanguagePicker.SelectedIndex = 1;
            Choose(view.InkTool);
            await Idle();
            Check(view.ActiveToolName.Text == "画笔" && (string)view.ExportImageCommand.Content == "导出当前页为 PNG…",
                "Chinese tool labels and image export");
            Screenshot("reviews-zh");
            view.LanguagePicker.SelectedIndex = 0;
            await Idle();
            Screenshot("reviews-en");

            Check(await view.ExportImageAsync(Path.Combine(root, "export.png"), 0) && view.IsDirty, "export PNG without saving PDF");
            await Save();
            using (var file = new PdfFile(File.ReadAllBytes(view.DocumentPath), null))
            using (var p = file.OpenPage(0))
                Check(p.Reviews().Count == 12 && p.ErasableInk().First().Width == 4, "reopen all review tools");
            view.TwoPageButton.IsChecked = true;
            await Idle();
            var adjacent = view.ReadingStrip.Children.OfType<Border>().Single(t => t.IsVisible && t.Tag is int);
            Drag(.2, .25, .52, .31, surface: adjacent);
            await Idle();
            Check(view.PageNumber.Text == "2" && view.ReviewList.Items.Count == 1, "draw directly on rotated right-hand page");
            view.ContinuousButton.IsChecked = true;
            await Idle();
            Drag(.1, .4, .35, .4);
            await Idle();
            Check(view.ContinuousButton.IsChecked == true && view.ReviewList.Items.Count == 2,
                "draw in continuous layout");
            await Save();
            using (var file = new PdfFile(File.ReadAllBytes(view.DocumentPath), null))
            using (var p = file.OpenPage(1))
                Check(p.ErasableInk().Count == 2, "reopen deferred ink added in both layouts");
        }

        private async Task TestZoomAndCompactMenu()
        {
            Press(Key.G);
            Press(Key.G);
            await Idle();
            view.ZoomLabel.Focus();
            view.ZoomLabel.Text = "300%";
            Press(Key.Enter);
            await Idle();
            view.Scroller.ScrollToVerticalOffset(160);
            view.Scroller.ScrollToHorizontalOffset(50);
            await Idle();
            double left = view.Scroller.HorizontalOffset, top = view.Scroller.VerticalOffset;
            bool samePlace() => Math.Abs(view.Scroller.HorizontalOffset - left) < 2 && Math.Abs(view.Scroller.VerticalOffset - top) < 2;
            Check(left > 0 && top > 0, "zoom and scroll both axes");
            Drag(.16, .24, .24, .26);
            await Idle();
            Check(samePlace() && view.IsDirty, "ink preserves zoomed viewport");
            Press(Key.Z, 17);
            await Idle();
            Check(samePlace() && !view.IsDirty, "undo keeps location at high zoom");
            Press(Key.Y, 17);
            await Idle();
            Check(samePlace() && view.IsDirty, "redo keeps location at high zoom");
            Press(Key.U);
            Press(Key.D0, 17);
            host.Width = 300;
            host.Height = 425;
            await Idle();
            view.ReviewMode.Focus();
            Press(Key.Down);
            await Idle();
            Screenshot("menu-small");
            Check(view.ModeMenu.IsVisible && view.ModeMenu.ActualWidth <= view.ActualWidth &&
                view.ReviewTools.Columns == 1, "compact tool menu");
            Press(Key.Up);
            Press(Key.Enter);
            await Idle();
            Check(view.StrikeoutTool.IsChecked == true, "compact menu keyboard navigation");
            Screenshot("compact");
            view.ReviewPanel.ScrollToBottom();
            await Idle();
            Check(view.ReviewPanel.VerticalOffset > 0 && view.ReviewList.ActualHeight >= 40,
                "comments and actions are reachable in short windows");
            Screenshot("compact-list");
            host.Width = 1180;
            host.Height = 800;
            await Idle();
        }

        private async Task TestNavigation()
        {
            view.ShowBookmarks.IsChecked = true;
            await Idle();
            ((TreeViewItem)view.BookmarkTree.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected = true;
            await Idle();
            Check(view.PageNumber.Text == "2", "bookmark jump");
            var other = view;
            await Open("Links", Fixture.Links());
            Press(Key.M);
            Press(Key.A);
            Drag(.18, .20, .18, .20);
            await Idle();
            Check(view.PageNumber.Text == "3", "internal link");
            Press(Key.Left, 18);
            await Idle();
            Check(view.PageNumber.Text == "1", "Alt+Left returns to the link");
            Press(Key.Right, 18);
            await Idle();
            Check(view.PageNumber.Text == "3", "Alt+Right follows history");
            Press(Key.OemQuotes);
            Press(Key.A);
            await Idle();
            Check(view.PageNumber.Text == "1", "return to mark");
            Press(Key.F11);
            await Idle();
            Check(!view.ToolbarViewport.IsVisible && !view.BottomBar.IsVisible && !view.Sidebar.IsVisible, "full-screen reading");
            Press(Key.Escape);
            await Idle();
            Check(view.ToolbarViewport.IsVisible && view.BottomBar.IsVisible, "exit full-screen reading");
            view.PagesMode.IsChecked = true;
            view.CloseModeMenu();
            view.PagesMode.Focus();
            Press(Key.Down);
            Press(Key.Up);
            Check(view.DeleteCommand.IsKeyboardFocused, "keyboard access to the page menu");
            Press(Key.Escape);
            Press(Key.D);
            Press(Key.D2);
            Press(Key.OemMinus);
            Press(Key.D3);
            Press(Key.Enter);
            Check(view.PageTotal.Text == "/ 1", "delete an inclusive range");
            Press(Key.U);
            Check(view.PageTotal.Text == "/ 3", "restore range");
            host.Compare(view, other);
            await Idle();
            Check(host.IsComparing && view.IsVisible && other.IsVisible, "compare document panes");
            host.EndComparison();
            await Idle();
            Check(!host.IsComparing, "leave comparison");
        }

        private async void Test()
        {
            try
            {
                host = (TabHost)app.MainWindow;
                Check(host != null && host.IsVisible, "reader on isolated desktop");
                await Open("Review", Fixture.Create("First", "Second", "Third"));
                Check(view.ContinuousButton.IsChecked == true, "continuous reading by default");
                Press(Key.H);
                Press(Key.J);
                Check(view.PageNumber.Text == "2", "page navigation");
                Press(Key.D);
                Press(Key.D);
                Check(view.PageTotal.Text == "/ 2", "delete page");
                Press(Key.U);
                Check(view.PageTotal.Text == "/ 3", "undo");
                Press(Key.G, 17);
                Check(view.PageNumber.IsKeyboardFocused, "Ctrl+G focuses page number");
                view.PageNumber.Text = "1";
                Press(Key.Enter);
                await Idle();
                Check(view.PageNumber.Text == "1", "jump to page");
                await TestReview();
                await TestZoomAndCompactMenu();
                await Open("Bookmarks", Fixture.Bookmarks());
                Check(host.Documents.Count == 2, "two tabs, one host");
                await TestNavigation();
                log.WriteLine("Private window tests passed.");
                app.Shutdown(0);
            }
            catch (Exception ex) { log.WriteLine(ex); app.Shutdown(1); }
        }
    }
}
