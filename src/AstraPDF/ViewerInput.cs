using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AstraPDF
{
    public partial class TabHost
    {
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(HorizontalWheel);
        }

        // WPF routes vertical wheels, but does not surface WM_MOUSEHWHEEL. Use the
        // signed screen coordinates so either pane can scroll on a secondary monitor.
        private IntPtr HorizontalWheel(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEHWHEEL = 0x020E;
            if (message != WM_MOUSEHWHEEL || !IsEnabled) return IntPtr.Zero;
            long coordinates = lParam.ToInt64();
            var cursor = new Point((short)coordinates, (short)(coordinates >> 16));
            int delta = (short)(wParam.ToInt64() >> 16);
            if (left?.ScrollUnderPointer(cursor, delta) == true || right?.ScrollUnderPointer(cursor, delta) == true)
                handled = true;
            return IntPtr.Zero;
        }
    }

    public partial class DocumentView
    {
        private MouseButton? panButton;
        private Point panStart;
        private Vector panOffset;
        private int wheelAtEdge, lastWheelTime;

        private void ResetWheelTravel() => wheelAtEdge = 0;

        internal bool ScrollUnderPointer(Point screen, int delta)
        {
            if (page == null || !Scroller.IsVisible || !Scroller.IsEnabled) return false;
            Point local = Scroller.PointFromScreen(screen);
            if (!new Rect(Scroller.RenderSize).Contains(local)) return false;
            ClearPagePrefix();
            ScrollWheel(delta, true);
            return true;
        }

        private void ViewerWheel(object sender, MouseWheelEventArgs e)
        {
            if (page == null) return;
            e.Handled = true;
            if (Overlay.IsMouseCaptured) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                ResetWheelTravel();
                ZoomBy(Math.Pow(1.15, e.Delta / (double)Mouse.MouseWheelDeltaForOneLine), e.GetPosition(Scroller));
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) ScrollWheel(-e.Delta, true);
            else ScrollWheel(-e.Delta, false);
        }

        // Precision touchpads can send much less than one wheel notch per event.
        // Keep both axes proportional and require a full notch before turning a page.
        private void ScrollWheel(int delta, bool horizontal)
        {
            if (delta == 0 || panButton.HasValue || Overlay.IsMouseCaptured) return;
            const int notch = Mouse.MouseWheelDeltaForOneLine;
            int lines = SystemParameters.WheelScrollLines;
            if (lines == 0) return;
            double viewport = horizontal ? Scroller.ViewportWidth : Scroller.ViewportHeight;
            double distance = delta / (double)notch * (lines < 0 ? viewport : lines * 24.0);
            if (horizontal)
            {
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + distance);
                Scroller.UpdateLayout();
                return;
            }

            bool atEdge = delta < 0 ? Scroller.VerticalOffset <= 0.5 :
                Scroller.VerticalOffset >= Scroller.ScrollableHeight - 0.5;
            if (continuousReading || !atEdge)
            {
                ResetWheelTravel();
                Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + distance);
                Scroller.UpdateLayout();
                return;
            }

            int now = Environment.TickCount;
            if (unchecked(now - lastWheelTime) > 350 || Math.Sign(wheelAtEdge) != Math.Sign(delta)) ResetWheelTravel();
            lastWheelTime = now;
            wheelAtEdge += delta;
            if (Math.Abs(wheelAtEdge) < notch) return;
            ResetWheelTravel();
            int before = session.PageIndex;
            Navigate(Math.Sign(delta));
            if (delta < 0 && before != session.PageIndex) Scroller.ScrollToBottom();
        }

        private void ViewerMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (page != null && (e.ChangedButton == MouseButton.XButton1 || e.ChangedButton == MouseButton.XButton2))
            {
                e.Handled = true;
                NavigateHistory(e.ChangedButton == MouseButton.XButton1);
                return;
            }
            if (page == null || (e.ChangedButton != MouseButton.Right && e.ChangedButton != MouseButton.Left)) return;
            for (Visual part = e.OriginalSource as Visual; part != null && part != Scroller; part = VisualTreeHelper.GetParent(part) as Visual)
                if (part is ScrollBar) return;
            Scroller.Focus();
            ResetWheelTravel();
            if (e.ChangedButton == MouseButton.Right || immersive)
            {
                e.Handled = true;
                if (panButton.HasValue || Overlay.IsMouseCaptured || !Scroller.CaptureMouse()) return;
                ShowLinkHint(null);
                if (e.ChangedButton == MouseButton.Left) BeginLink(e);
                panButton = e.ChangedButton;
                panStart = e.GetPosition(Scroller);
                panOffset = new Vector(Scroller.HorizontalOffset, Scroller.VerticalOffset);
                Scroller.Cursor = Cursors.SizeAll;
                Scroller.ForceCursor = true;
                return;
            }

            // Promote a visible neighbor to the editable page before forwarding
            // the same click. Coordinates are resolved against its new overlay.
            if (e.OriginalSource is FrameworkElement source && source.Tag is int index && InLayout(index))
            {
                Guard(() =>
                {
                    SetCurrentPage(index, true, true);
                    UpdateReadingTiles();
                    PageFrame.UpdateLayout();
                    PageDown(Overlay, e);
                });
            }
        }

        private void ViewerMouseMove(object sender, MouseEventArgs e)
        {
            if (!panButton.HasValue)
            {
                if (!Overlay.IsMouseCaptured && e.LeftButton == MouseButtonState.Released)
                    ShowLinkHint(e.OriginalSource is Visual source && ReadingStrip.IsAncestorOf(source) ? LinkAt(e) : null);
                return;
            }
            e.Handled = true;
            var held = panButton == MouseButton.Right ? e.RightButton : e.LeftButton;
            if (held == MouseButtonState.Released) { CancelPan(); return; }
            if (!StillClickingLink(e)) PanTo(e.GetPosition(Scroller));
        }

        private void ViewerMouseLeave(object sender, MouseEventArgs e) => ShowLinkHint(null);

        private void PanTo(Point position)
        {
            Vector target = panOffset + (panStart - position);
            Scroller.ScrollToHorizontalOffset(target.X);
            Scroller.ScrollToVerticalOffset(target.Y);
        }

        private void ViewerMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != panButton) return;
            e.Handled = true;
            var link = FinishLink(e);
            if (link == null) PanTo(e.GetPosition(Scroller));
            CancelPan();
            if (link != null) FollowLink(link);
        }

        private void ViewerCaptureLost(object sender, MouseEventArgs e)
        {
            if (e.OriginalSource == Scroller) CancelPan();
        }

        internal void CancelPan()
        {
            pressedLink = null;
            if (!panButton.HasValue) return;
            panButton = null;
            Scroller.ForceCursor = false;
            Scroller.ClearValue(CursorProperty);
            if (Scroller.IsMouseCaptured) Scroller.ReleaseMouseCapture();
        }
    }
}
