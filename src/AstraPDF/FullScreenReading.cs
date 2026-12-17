using System.Windows;
using System.Windows.Controls;

namespace AstraPDF
{
    public partial class TabHost
    {
        private bool fullScreenReading;
        private WindowState previousState;
        private WindowStyle previousStyle;
        private ResizeMode previousResizeMode;

        internal void ToggleFullScreen(DocumentView view)
        {
            if (fullScreenReading) { ExitFullScreen(); return; }
            if (view?.DocumentPath == null || IsClosingDocuments) return;
            if (view != ActiveDocument) SelectView(view);
            previousState = WindowState;
            previousStyle = WindowStyle;
            previousResizeMode = ResizeMode;
            fullScreenReading = true;
            TabBar.Visibility = Visibility.Collapsed;
            LayoutPanes();
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            ActiveDocument.Scroller.Focus();
        }

        internal void ExitFullScreen()
        {
            if (!fullScreenReading) return;
            fullScreenReading = false;
            WindowState = WindowState.Normal;
            WindowStyle = previousStyle;
            ResizeMode = previousResizeMode;
            WindowState = previousState;
            RefreshHeaders();
            LayoutPanes();
            ActiveDocument?.Scroller.Focus();
        }
    }

    public partial class DocumentView
    {
        private bool immersive;

        private void FullScreenClick(object sender, RoutedEventArgs e) => Host.ToggleFullScreen(this);

        internal void SetImmersive(bool enabled)
        {
            if (immersive == enabled) return;
            CloseModeMenu();
            CancelPan();
            if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
            ClearPagePrefix();
            ResetWheelTravel();
            immersive = enabled;
            var visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            ToolbarViewport.Visibility = Sidebar.Visibility = BottomBar.Visibility = visibility;
            UpdateSidebarWidth();
            Scroller.HorizontalScrollBarVisibility = Scroller.VerticalScrollBarVisibility =
                enabled ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            UpdateModes();
            DrawOverlays();
            ScheduleRender();
        }
    }
}
