using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AstraPDF.Tests
{
    internal sealed partial class ReaderSmoke
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ClientPoint { public int X, Y; }
        [DllImport("user32")] private static extern bool ScreenToClient(IntPtr hwnd, ref ClientPoint point);

        private static FieldInfo Field(object obj, string name) =>
            (obj is MouseDevice ? typeof(MouseDevice) : obj.GetType()).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(obj.GetType().Name, name);

        // WPF MouseEventArgs.GetPosition reads the device, even for an explicitly routed
        // event. Prime only .NET Framework's in-process mouse cache. Never move the OS cursor.
        private UIElement PointAt(FrameworkElement surface, double x, double y)
        {
            var device = Mouse.PrimaryDevice;
            var source = (HwndSource)PresentationSource.FromVisual(host);
            if (device.ActiveSource != source)
            {
                var input = Field(device, "_inputSource");
                input.SetValue(device, Activator.CreateInstance(input.FieldType, BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Public, null, new object[] { source }, null));
            }
            var mouse = Field(source, "_mouse").GetValue(source);
            var provider = Field(mouse, "_value").GetValue(mouse);
            Field(provider, "_active").SetValue(provider, true);
            var screen = surface.PointToScreen(new Point(x * surface.ActualWidth, y * surface.ActualHeight));
            var point = new ClientPoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) };
            if (!ScreenToClient(source.Handle, ref point)) throw new InvalidOperationException("Missing test window");
            Field(device, "_lastPosition").SetValue(device, new Point(point.X, point.Y));
            return Mouse.Captured as UIElement ?? view.Scroller.InputHitTest(Mouse.GetPosition(view.Scroller)) as UIElement
                ?? throw new InvalidDataException("Pointer missed document surface");
        }

        private static void SendMouse(UIElement target, MouseEventArgs e, RoutedEvent preview, RoutedEvent bubble)
        {
            e.RoutedEvent = preview;
            target.RaiseEvent(e);
            if (!e.Handled) { e.RoutedEvent = bubble; target.RaiseEvent(e); }
        }

        private void Drag(double x1, double y1, double x2, double y2, bool cancel = false, FrameworkElement surface = null)
        {
            surface = surface ?? view.Overlay;
            WithKey(1, () =>
            {
                SendMouse(PointAt(surface, x1, y1), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left),
                    Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent);
                for (int i = 1; i <= 4 && view.Overlay.IsMouseCaptured; i++)
                    SendMouse(PointAt(surface, x1 + (x2 - x1) * i / 4, y1 + (y2 - y1) * i / 4),
                        new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount), Mouse.PreviewMouseMoveEvent, Mouse.MouseMoveEvent);
            });
            if (cancel) Press(Key.Escape);
            SendMouse(PointAt(surface, x2, y2), new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left),
                Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent);
        }

        private void ToolMenuCapture(string name)
        {
            var top = view.ReviewMode.TranslatePoint(new Point(0, -3), view);
            var end = view.ModeMenu.TranslatePoint(new Point(view.ModeMenu.ActualWidth + 10,
                view.ModeMenu.ActualHeight + 6), view);
            var box = new Rect(0, top.Y, Math.Ceiling(end.X), Math.Ceiling(end.Y - top.Y));
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawRectangle(new VisualBrush(view) { Viewbox = box, ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.Fill }, null, new Rect(box.Size));
            var image = new RenderTargetBitmap((int)box.Width * 2, (int)box.Height * 2, 192, 192, PixelFormats.Pbgra32);
            image.Render(visual);
            WriteScreenshot(image, name);
        }

        private void Screenshot(string name)
        {
            var content = (FrameworkElement)host.Content;
            var size = content.RenderSize;
            var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            var surface = new DrawingVisual();
            using (var context = surface.RenderOpen())
                context.DrawRectangle(new VisualBrush(content) { Viewbox = new Rect(size), ViewboxUnits = BrushMappingMode.Absolute }, null, new Rect(size));
            picture.Render(surface);
            WriteScreenshot(picture, name);
        }

        private void WriteScreenshot(BitmapSource picture, string name)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var stream = File.Create(Path.Combine(root, name + ".png"))) encoder.Save(stream);
        }
    }
}
