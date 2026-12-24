using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace AstraPDF.Core
{
    internal sealed partial class PdfPage
    {
        internal BitmapSource ExportImage()
        {
            if (!file.CanCopy) throw new InvalidOperationException(Lang.T("This PDF restricts copying.", "此 PDF 的权限限制了复制。"));
            // Render from the current document, independent of monitor DPI, scroll position and zoom.
            return Render(Width * 2, Height * 2, 144);
        }

        internal static void WritePng(BitmapSource image, string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(Lang.T("Choose a file name ending in .png.", "请选择以 .png 结尾的文件名。"));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var output = new MemoryStream())
            {
                encoder.Save(output);
                DocumentSession.WriteAtomic(path, output.ToArray());
            }
        }
    }
}
