using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private Task<bool> activeExport;

        private void ExportImageClick(object sender, RoutedEventArgs e) => ExportImage();

        private async void ExportImage()
        {
            CloseModeMenu();
            if (activeExport != null || session == null || immersive || leavingDocument || Overlay.IsMouseCaptured) return;
            if (!session.Document.CanCopy)
            {
                Status.Text = T("This PDF restricts copying.", "此 PDF 的权限限制了复制。");
                return;
            }
            int number = session.PageIndex + 1;
            var dialog = new SaveFileDialog
            {
                Title = T("Export current page as PNG", "导出当前页为 PNG"),
                Filter = T("PNG image (*.png)|*.png", "PNG 图片 (*.png)|*.png"),
                DefaultExt = ".png", AddExtension = true, OverwritePrompt = true,
                InitialDirectory = Path.GetDirectoryName(session.FilePath),
                FileName = Path.GetFileNameWithoutExtension(session.FilePath) + $"-{number}.png"
            };
            if (dialog.ShowDialog(Host) != true) return;
            await ExportImageAsync(dialog.FileName, number - 1);
        }

        internal async Task<bool> ExportImageAsync(string path, int index)
        {
            if (activeExport != null || session == null) return false;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            activeExport = done.Task;
            ExportImageCommand.IsEnabled = false;
            bool success = false;
            try
            {
                Status.Text = T("Exporting image…", "正在导出图片…");
                // PDFium stays on the reader thread. Only a frozen bitmap goes to the encoder.
                System.Windows.Media.Imaging.BitmapSource bitmap;
                using (var source = session.Document.OpenPage(index)) bitmap = source.ExportImage();
                await Task.Run(() => PdfPage.WritePng(bitmap, path));
                success = true;
                Status.Text = string.Format(T("Exported page {0} · {1}", "已导出第 {0} 页 · {1}"), index + 1, Path.GetFileName(path));
                return true;
            }
            catch (Exception ex)
            {
                Status.Text = T("Export failed", "导出失败");
                ShowError(T("Could not export the page. ", "无法导出页面。") + ex.Message);
                return false;
            }
            finally
            {
                activeExport = null;
                ExportImageCommand.IsEnabled = session.Document.CanCopy;
                done.TrySetResult(success);
            }
        }
    }
}
