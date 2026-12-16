using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using AstraPDF.Core;

namespace AstraPDF.Tests
{
    internal static class SlideGraphics
    {
        public static void TestSharedGraphics(string root)
        {
            byte[] bytes = Fixture.SharedShadedPages();
            string path = Path.Combine(root, "shared-graphics.pdf");
            File.WriteAllBytes(path, bytes);
            using (var original = new PdfFile(bytes, null))
            using (var session = new DocumentSession(path, bytes, null))
            using (var originalPage = original.OpenPage(0))
            {
                Rect mask = NormalizedBounds(originalPage, HitText(originalPage, "ORIGINAL").Box);
                foreach (string replacement in new[] { "NEW", "图形", "" })
                {
                    session.Change("Edit text", 0, f => {
                        using (var p = f.OpenPage(0)) p.ReplaceText(HitText(p, "ORIGINAL"), replacement, true);
                    });
                    string output = Path.Combine(root, "shared-graphics-edited.pdf");
                    session.Save(output);
                    using (var reopened = new PdfFile(File.ReadAllBytes(output), null))
                    using (var edited = reopened.OpenPage(0))
                    using (var sibling = reopened.OpenPage(1))
                    {
                        Rect editedMask = mask;
                        if (replacement.Length > 0)
                            editedMask = Rect.Union(mask, NormalizedBounds(edited, HitText(edited, replacement).Box));
                        Program.Check(edited.Find("ORIGINAL").Count == 0 && edited.Find("NEXT").Count == 1 &&
                            sibling.Find("ORIGINAL").Count == 1, "only the intended text object is replaced");
                        int extra = ChangedPixels(originalPage, edited, editedMask, out int total);
                        Program.Check(extra == 0 && total > 0, $"preserve adjacent glyph positions, the clipped gradient and its soft mask ({extra} extra pixels)");
                        Program.Check(ChangedPixels(originalPage, sibling, Rect.Empty, out _) == 0,
                            "independent rendering of sibling with shared content streams and resource dictionary");
                    }
                    session.Undo();
                }
            }
        }

        // Optional regression using the original 546-page Beamer slide deck as read-only input.
        // AstraPDF.Tests.exe --course-slides "slides.pdf" "new output directory"
        public static void Run(string input, string destination)
        {
            Directory.CreateDirectory(destination);
            string output = Path.Combine(destination, "slides-edited.pdf");
            if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The output must be separate from the source.");
            byte[] original = File.ReadAllBytes(input);
            var edits = new[] {
                new { Page = 1, Search = "置换群", Replacement = "置换组" },
                new { Page = 58, Search = "判断下列", Replacement = "课后练习" },
                new { Page = 68, Search = "数据仓库", Replacement = "数据视图" },
                new { Page = 421, Search = "表示有限", Replacement = "另一个例子" },
                new { Page = 422, Search = "构造状态图", Replacement = "请完成练习" }
            };
            using (var reference = new PdfFile(original, null))
            using (var session = new DocumentSession(input, original, null))
            {
                var masks = new Dictionary<int, Rect>();
                foreach (var e in edits)
                {
                    int index = e.Page - 1;
                    session.Change("Edit text", index, f =>
                    {
                        using (var p = f.OpenPage(index))
                        {
                            var target = HitText(p, e.Search);
                            masks[index] = NormalizedBounds(p, target.Box);
                            p.ReplaceText(target, e.Replacement, true);
                        }
                    });
                }
                session.Save(output);
                bool clean = true;
                using (var reopened = new PdfFile(File.ReadAllBytes(output), null))
                {
                    Program.Check(reopened.Count == reference.Count, "page count survives text edits");
                    foreach (var e in edits)
                    {
                        int index = e.Page - 1;
                        using (var before = reference.OpenPage(index))
                        using (var after = reopened.OpenPage(index))
                        {
                            Program.Check(after.Find(e.Search).Count < before.Find(e.Search).Count,
                                $"the original text on page {e.Page} was removed from its text layer");
                            masks[index] = Rect.Union(masks[index], NormalizedBounds(after, HitText(after, e.Replacement).Box));
                            int outside = ChangedPixels(before, after, masks[index], out int total);
                            Console.WriteLine($"Page {e.Page}: {outside} changed pixels outside the edited text, {total} in total. Mask {masks[index]}");
                            clean &= outside == 0 && total > 0;
                        }
                        int sibling = e.Page == 421 ? index - 1 : index + 1;
                        using (var before = reference.OpenPage(sibling))
                        using (var after = reopened.OpenPage(sibling))
                            clean &= ChangedPixels(before, after, Rect.Empty, out int _) == 0;
                    }
                }
                Program.Check(clean, "only pixels in the edited text regions may change after a save and reopen");
            }
        }

        private static TextTarget HitText(PdfPage p, string search)
        {
            var hit = p.Find(search).First();
            var b = p.Boxes(new TextRange(hit.Start, 1)).First();
            return p.TargetAt(new Point((b.Left + b.Right) / 2, (b.Top + b.Bottom) / 2))
                ?? throw new InvalidDataException("Could not select " + search);
        }

        private static Rect NormalizedBounds(PdfPage p, PdfBox b)
            => new Rect(p.ToView(b.Left, b.Top), p.ToView(b.Right, b.Bottom));

        private static int ChangedPixels(PdfPage before, PdfPage after, Rect mask, out int total)
        {
            var a = before.Render(1200, 1200 * before.Height / before.Width);
            var b = after.Render(1200, 1200 * after.Height / after.Width);
            int w = a.PixelWidth, h = a.PixelHeight;
            Program.Check(w == b.PixelWidth && h == b.PixelHeight, "page dimensions preserved");
            byte[] oldPixels = Pixels(a), newPixels = Pixels(b);
            Rect pixelMask = Rect.Empty;
            if (!mask.IsEmpty)
            {
                pixelMask = new Rect(mask.Left * w, mask.Top * h, mask.Width * w, mask.Height * h);
                pixelMask.Inflate(2, 2); // Include antialiasing at glyph edges.
            }
            int outside = 0;
            total = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int k = (y * w + x) * 4;
                    if (oldPixels[k] == newPixels[k] && oldPixels[k + 1] == newPixels[k + 1] && oldPixels[k + 2] == newPixels[k + 2]) continue;
                    total++;
                    if (!pixelMask.Contains(x, y)) outside++;
                }
            return outside;
        }

        private static byte[] Pixels(BitmapSource bitmap)
        {
            int stride = bitmap.PixelWidth * 4;
            byte[] bytes = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(bytes, stride, 0);
            return bytes;
        }
    }
}
