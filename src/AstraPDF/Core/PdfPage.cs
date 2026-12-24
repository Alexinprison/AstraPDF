using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal struct TextRange
    {
        public int Start, Count;
        public TextRange(int start, int count) { Start = start; Count = count; }
        public static TextRange Between(int a, int b) => new TextRange(Math.Min(a, b), Math.Abs(b - a) + 1);
    }

    internal sealed class TextTarget
    {
        public int Index;
        public string Text, Font;
        public PdfBox Box;
    }

    internal sealed partial class PdfPage : IDisposable
    {
        private readonly PdfFile file;
        private readonly int physicalIndex;
        internal IntPtr Handle { get; private set; }
        private IntPtr text;
        internal IntPtr Text => text != IntPtr.Zero ? text : (text = Require(FPDFText_LoadPage(Handle), Lang.T("Could not read the text layer.", "无法读取文字层。")));
        public double Width { get; }
        public double Height { get; }

        internal PdfPage(PdfFile file, int index)
        {
            this.file = file;
            physicalIndex = index;
            Handle = Require(FPDF_LoadPage(file.Handle, index), Lang.T("Could not open this page.", "无法打开此页。"));
            Width = FPDF_GetPageWidthF(Handle);
            Height = FPDF_GetPageHeightF(Handle);
            if (!(Width > 0 && Height > 0) || double.IsInfinity(Width + Height))
            {
                Dispose();
                throw new InvalidOperationException(Lang.T("This page has invalid dimensions.", "此页的尺寸无效。"));
            }
        }

        public BitmapSource Render(double requestedWidth, double requestedHeight, double? exportDpi = null)
        {
            double factor = Math.Min(1, Math.Min(8192 / Math.Max(requestedWidth, requestedHeight),
                Math.Sqrt(12000000 / (requestedWidth * requestedHeight))));
            int w = Math.Max(1, (int)Math.Ceiling(requestedWidth * factor));
            int h = Math.Max(1, (int)Math.Ceiling(requestedHeight * factor));
            double dpi = exportDpi.HasValue ? Math.Max(1, exportDpi.Value * factor) : 96;
            var image = new WriteableBitmap(w, h, dpi, dpi, PixelFormats.Bgr32, null);
            image.Lock();
            try
            {
                IntPtr bitmap = Require(FPDFBitmap_CreateEx(w, h, 3, image.BackBuffer, image.BackBufferStride), Lang.T("The page image is too large to render.", "页面图像过大。"));
                try
                {
                    Require(FPDFBitmap_FillRect(bitmap, 0, 0, w, h, 0xffffffff), Lang.T("Could not render the page.", "无法绘制页面。"));
                    FPDF_RenderPageBitmap(bitmap, Handle, 0, 0, w, h, 0, 1); // Include PDF annotations.
                    file.DrawFormFields(bitmap, Handle, w, h);
                }
                finally { FPDFBitmap_Destroy(bitmap); }
                image.AddDirtyRect(new Int32Rect(0, 0, w, h));
            }
            finally { image.Unlock(); }
            image.Freeze();
            return image;
        }

        // A normalized device surface keeps hit-testing independent of zoom, DPI, crop box and rotation.
        private const int MapUnits = 65536;
        public Point FromView(Point normalized)
        {
            Require(FPDF_DeviceToPage(Handle, 0, 0, MapUnits, MapUnits, 0,
                (int)Math.Round(normalized.X * MapUnits), (int)Math.Round(normalized.Y * MapUnits), out var x, out var y), Lang.T("Could not map this page’s coordinates.", "无法定位此页。"));
            return new Point(x, y);
        }
        public Point ToView(double x, double y)
        {
            Require(FPDF_PageToDevice(Handle, 0, 0, MapUnits, MapUnits, 0, x, y, out var dx, out var dy), Lang.T("Could not map this page’s coordinates.", "无法定位此页。"));
            return new Point((double)dx / MapUnits, (double)dy / MapUnits);
        }

        public int CharacterAt(Point pdf, double tolerance = 3)
            => FPDFText_GetCharIndexAtPos(Text, pdf.X, pdf.Y, tolerance, tolerance);

        public List<PdfBox> Boxes(TextRange range)
        {
            var boxes = new List<PdfBox>();
            if (range.Count < 1) return boxes;
            int count = FPDFText_CountRects(Text, range.Start, range.Count);
            for (int i = 0; i < count; i++)
                if (FPDFText_GetRect(Text, i, out var l, out var t, out var r, out var b) != 0 && l != r && t != b)
                    boxes.Add(new PdfBox(l, t, r, b));
            return boxes;
        }

        public string SelectedText(TextRange range)
        {
            if (range.Count < 1) return "";
            var buffer = new ushort[checked(range.Count * 2 + 1)];
            int length = FPDFText_GetText(Text, range.Start, range.Count, buffer);
            return length > 1 ? new string(buffer.Take(length - 1).Select(c => (char)c).ToArray()) : "";
        }

        public List<TextRange> Find(string query)
        {
            var ranges = new List<TextRange>();
            if (string.IsNullOrWhiteSpace(query)) return ranges;
            IntPtr search = FPDFText_FindStart(Text, query, 0, 0);
            if (search == IntPtr.Zero) return ranges;
            try
            {
                while (FPDFText_FindNext(search) != 0)
                    ranges.Add(new TextRange(FPDFText_GetSchResultIndex(search), FPDFText_GetSchCount(search)));
            }
            finally { FPDFText_FindClose(search); }
            return ranges;
        }

        internal static string ReadWide(Func<byte[], uint, uint> read)
        {
            uint size = read(null, 0);
            if (size < 2) return "";
            var bytes = new byte[size];
            uint used = read(bytes, size);
            if (used < 2 || used > size) return "";
            return Encoding.Unicode.GetString(bytes, 0, checked((int)used - 2));
        }

        // Layout extraction can append separators from adjacent objects. Keep only real glyphs owned by this object.
        private string ObjectText(IntPtr obj)
        {
            var value = new StringBuilder();
            IntPtr layer = Text;
            int count = FPDFText_CountChars(layer);
            for (int i = 0; i < count; i++)
            {
                if (FPDFText_GetTextObject(layer, i) != obj || FPDFText_IsGenerated(layer, i) != 0) continue;
                uint code = FPDFText_GetUnicode(layer, i);
                if (code > 0 && code <= 0xffff) value.Append((char)code);
                else if (code <= 0x10ffff && code > 0xffff) value.Append(char.ConvertFromUtf32((int)code));
            }
            return value.ToString();
        }

        public TextTarget TargetAt(Point pdf)
        {
            int character = CharacterAt(pdf);
            if (character < 0) return null;
            IntPtr target = FPDFText_GetTextObject(Text, character);
            int objects = FPDFPage_CountObjects(Handle);
            for (int i = 0; target != IntPtr.Zero && i < objects; i++)
            {
                if (FPDFPage_GetObject(Handle, i) != target) continue;
                int mode = FPDFTextObj_GetTextRenderMode(target);
                if (mode == 3 || mode >= 4) return null; // Invisible text or a clipping mask.
                if (FPDFPageObj_GetBounds(target, out var l, out var b, out var r, out var t) == 0) return null;
                return new TextTarget { Index = i, Text = ObjectText(target), Font = FontName(target), Box = new PdfBox(l, t, r, b) };
            }
            return null;
        }

        private static string FontName(IntPtr obj)
        {
            IntPtr font = FPDFTextObj_GetFont(obj);
            var length = FPDFFont_GetBaseFontName(font, null, UIntPtr.Zero);
            if (length == UIntPtr.Zero) return "";
            var buffer = new byte[checked((int)length.ToUInt64())];
            FPDFFont_GetBaseFontName(font, buffer, length);
            return Encoding.UTF8.GetString(buffer).TrimEnd('\0').Split('+').Last();
        }

        private void ResetText()
        {
            if (text != IntPtr.Zero) { FPDFText_ClosePage(text); text = IntPtr.Zero; }
        }
        public void Dispose()
        {
            ResetText();
            if (Handle != IntPtr.Zero) { FPDF_ClosePage(Handle); Handle = IntPtr.Zero; }
        }
    }
}
