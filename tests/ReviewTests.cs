using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AstraPDF.Core;
using static AstraPDF.Tests.Program;

namespace AstraPDF.Tests
{
    internal static class ReviewTests
    {
        private static bool Red(BitmapSource image, int x, int y)
        {
            var data = new byte[4];
            image.CopyPixels(new Int32Rect(x, y, 1, 1), data, 4, 0);
            return data[2] > 170 && data[1] < 110 && data[0] < 110;
        }

        internal static async Task BackgroundInk(string root)
        {
            var original = Fixture.Links();
            string target = Path.Combine(root, "ink-history.pdf");
            string partial = Path.Combine(root, "ink-snapshot.pdf");
            var blue = new ReviewStyle(Colors.Blue, 2);
            var red = new ReviewStyle(Colors.Red, 4);
            using (var session = new DocumentSession(target, original, null))
            {
                Point[] stroke = { new Point(15, 54), new Point(65, 61), new Point(110, 86) };
                int links;
                using (var page = session.Document.OpenPage(0)) links = page.ReadLinks().Count;
                session.DrawInk(0, stroke, red);
                var snapshot = session.SaveAsync(partial);
                stroke[0] = new Point(155, 125);
                session.DrawInk(0, stroke, blue);
                session.DrawInk(2, new[] { new Point(78, 87) }, red);
                session.DeletePages(new[] { 1 }, 0);
                await snapshot;
                Check(session.IsDirty && session.Document.Count == 2, "later ink and page deletion are still unsaved");
                using (var file = new PdfFile(File.ReadAllBytes(partial), null))
                using (var page = file.OpenPage(0))
                    Check(file.Count == 3 && page.ErasableInk().Single().Points[0].X == 15 &&
                        page.ReadLinks().Count == links, "background save writes only captured ink and preserves links");
                using (var p = session.Document.OpenPage(0)) session.EraseInk(0, new[] { p.Reviews().First() });
                await session.SaveAsync(target);
                Check(!session.IsDirty && !session.SourceChanged(), "mixed ink and page operations reach a clean save");
                using (var file = new PdfFile(File.ReadAllBytes(target), null))
                using (var first = file.OpenPage(0))
                using (var last = file.OpenPage(1))
                {
                    var remaining = first.ErasableInk().Single();
                    Check(file.Count == 2 && remaining.Points[0].X == 155 && remaining.Width == 2,
                        "eraser removes the intended stroke after a link");
                    Check(last.ErasableInk().Single().Points.Length == 2, "deferred ink follows a page through deletion");
                    Check(first.ReadLinks().Count == links, "eraser does not remove links");
                }
                session.Undo();
                using (var p = session.Document.OpenPage(0)) Check(p.ErasableInk().Count == 2, "undo erase after saving");
                session.Undo();
                using (var p = session.Document.OpenPage(2)) Check(p.ErasableInk().Count == 1, "undo page deletion retains ink");
                session.Redo();
                session.Redo();
                Check(!session.IsDirty, "redo returns to the saved ink revision");
                session.DrawInk(1, stroke, blue);
                session.Change("rotate", 1, f => f.RotatePages(new[] { 1 }));
                using (var p = session.Document.OpenPage(1)) Check(p.ErasableInk().Count == 2, "rotation commits pending ink");
                session.Undo();
                using (var p = session.Document.OpenPage(1)) Check(p.ErasableInk().Count == 2, "undo rotation returns to ink");
                session.Undo();
                Check(!session.IsDirty, "undo later strokes restores save checkpoint");
                session.DrawInk(0, stroke, red);
                Check(!session.CanRedo, "drawing invalidates redo");
                using (var split = new PdfFile(session.Document.Extract(new[] { 0 }), null))
                using (var p = split.OpenPage(0)) Check(p.ErasableInk().Count == 2, "split includes pending ink");
            }

            using (var session = new DocumentSession(target, Fixture.LockedInk(), null))
            {
                ReviewItem[] items;
                using (var p = session.Document.OpenPage(0))
                {
                    Check(p.ErasableInk().Count == 1 && p.ErasableInk().Single().Item.Index == 2, "ignore locked and hidden ink");
                    items = p.Reviews().ToArray();
                }
                Check(items[0].Locked, "locked ink recognized");
                items[0].Locked = false;
                try { session.EraseInk(0, new[] { items[2], items[0] }); Check(false, "erase locked annotation"); }
                catch (InvalidOperationException) { Check(!session.IsDirty, "locked erasure rejected atomically"); }
                using (var p = session.Document.OpenPage(0)) Check(p.Reviews().Count == 3, "partial erasure rolled back");
            }
        }

        internal static void Run(string root)
        {
            var source = Fixture.Create("MARKUPS", "ROTATED");
            var fileName = Path.Combine(root, "review.pdf");
            File.WriteAllBytes(fileName, source);
            var red = new ReviewStyle(Color.FromRgb(214, 46, 54), 4);
            var blue = new ReviewStyle(Color.FromRgb(21, 91, 204), 1);
            using (var session = new DocumentSession(fileName, source, null))
            {
                void Change(Action<PdfPage> action, int index = 0) => session.Change("review", index,
                    file => { using (var page = file.OpenPage(index)) action(page); });
                Change(p => p.AddInk(new[] { new Point(20, 120), new Point(100, 120), new Point(100, 20) }, red));
                Change(p => p.AddInk(new[] { new Point(60, 80) }, red));
                Change(p => p.AddShape(ReviewTool.Rectangle, new Point(190, 120), new Point(130, 70), red));
                Change(p => p.AddShape(ReviewTool.Ellipse, new Point(220, 70), new Point(280, 120), red));
                Change(p => p.AddShape(ReviewTool.Line, new Point(125, 50), new Point(280, 50), red));
                Change(p => p.AddShape(ReviewTool.Arrow, new Point(295, 120), new Point(360, 45), red));
                Change(p => p.MarkText(ReviewTool.Underline, p.Find("Review").Single(), blue));
                Change(p => p.MarkText(ReviewTool.Strikeout, p.Find("selection").Single(), blue));
                Change(p => p.MarkText(ReviewTool.Squiggly, p.Find("Second line").Single(), blue));
                Change(p => p.MarkText(ReviewTool.Highlight, p.Find("NEIGHBOR").Single(),
                    new ReviewStyle(Color.FromRgb(255, 206, 35))));
                Change(p => p.AddNote(new Point(342, 202), "核对 / Check", blue));
                Change(p => p.AddInk(new[] { p.FromView(new Point(.1, .1)), p.FromView(new Point(.5, .1)) }, red), 1);
                var title = new ReviewStyle(Color.FromRgb(13, 91, 156), 14);
                Change(p => p.AddTextBox(new Point(152, 203), "中文 / Test\n批注", title));
                Change(p => p.AddTextBox(p.FromView(new Point(.2, .4)), "Rotated 中文", title), 1);
                Check(session.IsDirty, "new annotations are unsaved");
                using (var p = session.Document.OpenPage(1))
                {
                    var image = p.ExportImage();
                    Check(image.PixelWidth == 600 && image.PixelHeight == 760 && Red(image, 120, 76), "ink and PNG follow rotation and crop box");
                }
                string png = Path.Combine(root, "page.png");
                using (var p = session.Document.OpenPage(0))
                {
                    var image = p.ExportImage();
                    Check(image.PixelWidth == 800 && image.PixelHeight == 640 && image.DpiX == 144, "PNG resolution");
                    Check(Red(image, 115, 400) && Red(image, 115, 403) && !Red(image, 115, 407), "ink color and width");
                    Check(Red(image, 120, 480), "single tap dot");
                    Check(Red(image, 260, 450) && Red(image, 440, 450) && !Red(image, 500, 450), "outlined shapes");
                    Check(Red(image, 400, 540) && Red(image, 655, 475), "line and arrow");
                    PdfPage.WritePng(image, png);
                    try { PdfPage.WritePng(image, fileName); Check(false, "wrong extension accepted"); }
                    catch (ArgumentException) { Check(File.ReadAllBytes(fileName).SequenceEqual(source), "a PNG cannot replace a PDF"); }
                }
                using (var stream = File.OpenRead(png))
                {
                    var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    Check(image.PixelWidth == 800 && Red(image, 115, 400), "PNG contains unsaved ink");
                }
                Check(session.IsDirty, "PNG export does not save the document");
                File.WriteAllBytes(fileName, session.Document.Serialize());
                using (var file = new PdfFile(File.ReadAllBytes(fileName), null))
                using (var page = file.OpenPage(0))
                {
                    var items = page.Reviews();
                    Check(items.Select(i => i.Kind).SequenceEqual(new[] { 15, 15, 5, 6, 4, 4, 10, 12, 11, 9, 1, 3 }),
                        "standard annotation subtypes after reopening");
                    Check(items[6].Content == "Review" && items[10].Content == "核对 / Check", "Unicode and selected text");
                    Check(page.Find("Review selection").Count == 1, "original content remains searchable");
                    var ink = page.ErasableInk();
                    Check(ink.Count == 2 && ink[0].Width == 4, "erasable ink geometry");
                    Check(!ink[0].Touches(new Point(50, 60), new Point(70, 60), 3), "eraser ignores empty space inside bounds");
                    Check(ink[0].Touches(new Point(65, 180), new Point(65, 50), 2), "fast eraser sweep intersects a segment");
                    Check(ink[0].Touches(new Point(70, 123), new Point(70, 123), 2), "eraser includes the pen radius");
                }
                Change(p => p.ChangeReview(p.Reviews().Last(), "新内容", false));
                using (var p = session.Document.OpenPage(0))
                {
                    var item = p.Reviews().Last();
                    Check(item.CanEditText && item.Content == "新内容" && item.Box.Right - item.Box.Left < 55, "edit and resize FreeText");
                    PdfPage.WritePng(p.ExportImage(), Path.Combine(root, "textbox.png"));
                }
                using (var p = session.Document.OpenPage(0))
                    session.EraseInk(0, p.ErasableInk().Select(i => i.Item).Concat(p.Reviews()));
                using (var p = session.Document.OpenPage(0))
                    Check(p.Reviews().Count == 10 && p.ErasableInk().Count == 0, "erase ink only, once per annotation");
                session.Undo();
                using (var p = session.Document.OpenPage(0)) Check(p.ErasableInk().Count == 2, "one undo restores all erased strokes");
                session.Redo();
                using (var p = session.Document.OpenPage(0)) Check(p.ErasableInk().Count == 0, "redo ink deletion");
            }
            using (var file = new PdfFile(Fixture.Links(), null))
            {
                using (var p = file.OpenPage(0)) p.AddShape(ReviewTool.Arrow, new Point(45, 60), new Point(140, 110), blue);
                using (var p = file.OpenPage(0))
                    Check(p.ReadLinks().Count > 1 && p.Reviews().Single().Kind == 4, "arrows preserve existing links");
            }
        }
    }
}
