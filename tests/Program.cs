using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AstraPDF.Core;

namespace AstraPDF.Tests
{
    internal static class Program
    {
        private static int checks;
        internal static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidDataException(description);
            checks++;
        }
        private static bool Has(PdfFile file, int index, string value)
        { using (var page = file.OpenPage(index)) return page.Find(value).Count > 0; }

        private static TextTarget Target(PdfPage page, string search)
        {
            var range = page.Find(search).Single();
            var box = page.Boxes(new TextRange(range.Start, 1)).First();
            return page.TargetAt(new Point((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2));
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (IsolatedDesktop.IsChild) return ReaderSmoke.Run(IsolatedDesktop.VerifyChild());
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length == 1 && args[0] == "--reader-smoke") return IsolatedDesktop.Run();
            bool courseSlides = args.Length == 3 && args[0] == "--course-slides";
            string root = courseSlides ? Path.GetFullPath(args[2]) : args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Path.GetTempPath(), "AstraPDF-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Native.FPDF_InitLibrary();
            try
            {
                if (courseSlides)
                {
                    SlideGraphics.Run(args[1], root);
                    Console.WriteLine($"{checks} slide graphics checks passed. {root}");
                    return 0;
                }
                SlideGraphics.TestSharedGraphics(root);
                TestDocument(root);
                ReviewTests.Run(root);
                TestBookmarks(root);
                TestLinks(root);
                TestReadingLocations(root);
                TestDeleteHistory(root);
                TestSourceChangeDetection(root);
                TestBackgroundSave(root);
                File.WriteAllBytes(Path.Combine(root, "navigation.pdf"),
                    Fixture.Create(Enumerable.Range(1, 14).Select(n => "Page " + n).ToArray()));
                using (var form = new PdfFile(Fixture.Form(), null))
                using (var page = form.OpenPage(0))
                {
                    var bitmap = page.Render(200, 200);
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(55, 140, 1, 1), pixel, 4, 0);
                    Check(pixel[2] > 230 && pixel[1] < 25 && pixel[0] < 25, "existing form field appearance renders");
                }
                if (args.Length > 1) TestSuppliedChinese(root, args[1]);
                if (args.Length > 2) TestPasswords(root, args[2]);
                Console.WriteLine($"{checks} checks passed. {root}");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Native.FPDF_DestroyLibrary(); }
        }

        private static void TestDocument(string root)
        {
            byte[] original = Fixture.Create("ALPHA", "BRAVO", "CHARLIE");
            string source = Path.Combine(root, "original.pdf");
            File.WriteAllBytes(source, original);
            var other = Fixture.Create("DELTA", "ECHO");
            File.WriteAllBytes(Path.Combine(root, "merge-input.pdf"), other);
            using (var session = new DocumentSession(source, original, null))
            {
                Check(session.Document.Count == 3 && !session.IsDirty, "open three-page document");
                using (var p = session.Document.OpenPage(1))
                {
                    var q = new Point(51.2, 195.1);
                    var v = p.ToView(q.X, q.Y);
                    Check((p.FromView(v) - q).Length < 0.02, "rotated crop-box mapping");
                    var image = p.Render(180, 225);
                    Check(image.PixelWidth == 180 && image.PixelHeight == 225, "page rendering");
                    var r = p.Find("review").Single();
                    Check(p.SelectedText(r) == "Review", "select and copy searchable text");
                }

                session.Change("文字", 0, f =>
                {
                    using (var p = f.OpenPage(0))
                    {
                        var target = Target(p, "ALPHA");
                        Check(target.Text == "ALPHA", "select just one existing object: " + string.Join(" ", target.Text.Select(c => ((int)c).ToString("X4"))));
                        p.ReplaceText(target, "REVISED", true);
                    }
                });
                Check(!Has(session.Document, 0, "ALPHA") && Has(session.Document, 0, "REVISED") && Has(session.Document, 0, "NEIGHBOR"), "replace original ASCII, preserve neighbor");

                session.Change("中文", 0, f =>
                {
                    using (var p = f.OpenPage(0)) p.ReplaceText(Target(p, "REVISED"), "定稿2026", true);
                });
                Check(!Has(session.Document, 0, "REVISED") && Has(session.Document, 0, "定稿2026"), "missing-glyph fallback saves searchable Chinese");

                session.Change("高亮", 0, f => { using (var p = f.OpenPage(0)) p.Highlight(p.Find("Review selection").Single()); });
                session.Change("便笺", 0, f => { using (var p = f.OpenPage(0)) p.AddNote(new Point(290, 196), "请核对页码"); });
                session.Change("手写", 0, f => { using (var p = f.OpenPage(0)) p.AddInk(new List<Point> { new Point(90, 90), new Point(96, 99), new Point(110, 80) }); });
                using (var p = session.Document.OpenPage(0))
                {
                    var notes = p.Reviews();
                    Check(notes.Select(n => n.Kind).SequenceEqual(new[] { 9, 1, 15 }), "three standard PDF annotation types");
                    Check(notes[1].Content == "请核对页码", "Unicode note round trip");
                }
                session.Change("批注", 0, f => { using (var p = f.OpenPage(0)) p.ChangeReview(p.Reviews()[1], "已核对。", false); });
                session.Change("删除批注", 0, f => { using (var p = f.OpenPage(0)) p.ChangeReview(p.Reviews()[1], "", true); });
                using (var p = session.Document.OpenPage(0)) Check(p.Reviews().Count == 2, "remove annotation");
                session.Undo();
                using (var p = session.Document.OpenPage(0)) Check(p.Reviews()[1].Content == "已核对。", "restore annotation");

                session.DeletePages(new[] { 0 }, 0);
                Check(session.Document.Count == 2 && Has(session.Document, 0, "BRAVO"), "delete current page immediately");
                session.Undo();
                using (var p = session.Document.OpenPage(0)) Check(p.Reviews().Count == 3 && p.Find("定稿2026").Count == 1, "undo delete preserves text and annotations");
                session.Redo(); Check(session.Document.Count == 2, "redo delete");
                session.Undo();
                session.Change("移动", 0, f => f.MovePages(new[] { 2 }, 0));
                Check(!session.CanRedo && Has(session.Document, 0, "CHARLIE") && Has(session.Document, 1, "定稿2026"), "reorder and branch after undo");
                session.Change("旋转", 0, f => f.RotatePages(new[] { 0 }));
                using (var p = session.Document.OpenPage(0)) Check(p.Height > p.Width, "page rotated");
                session.Change("合并", 2, f => { using (var input = new PdfFile(other, null)) f.InsertDocument(input, 2); });
                string[] expected = { "CHARLIE", "定稿2026", "DELTA", "ECHO", "BRAVO" };
                Check(session.Document.Count == 5 && expected.Select((s, i) => Has(session.Document, i, s)).All(b => b), "merge ordered pages at selection");

                try
                {
                    session.Change("失败", 0, f => { f.DeletePages(new[] { 0 }); throw new IOException("test failure"); });
                    throw new Exception("missing test failure");
                }
                catch (IOException) { Check(session.Document.Count == 5 && Has(session.Document, 0, expected[0]), "failed partial edit rolls back"); }
                try { session.DeletePages(new[] { 0, 1, 2, 3, 4 }, 0); throw new Exception("deleted every page"); }
                catch (InvalidOperationException) { Check(session.Document.Count == 5, "last page protected"); }

                string split = session.Split(root, new[] { 1, 3 });
                var parts = Directory.GetFiles(split, "*.pdf").OrderBy(s => s).ToArray();
                Check(parts.Length == 3, "split at multiple boundaries");
                int offset = 0;
                foreach (var path in parts)
                    using (var part = new PdfFile(File.ReadAllBytes(path), null))
                    {
                        for (int i = 0; i < part.Count; i++) Check(Has(part, i, expected[offset++]), "split content and order");
                    }
                Check(offset == 5 && session.IsDirty, "split exports pending changes");
                Check(original.SequenceEqual(File.ReadAllBytes(source)), "source intact before save");
                string edited = Path.Combine(root, "edited.pdf");
                session.Save(edited);
                Check(!session.IsDirty && session.CanUndo, "save retains history and clean checkpoint");
                session.Undo(); Check(session.IsDirty && session.Document.Count == 3, "undo across save");
                session.Redo(); Check(!session.IsDirty && session.Document.Count == 5, "redo to saved checkpoint");
                session.DeletePages(new[] { 2, 3 }, 1);
                Check(session.Document.Count == 3, "multi-page delete");
                session.Save(edited);
                using (var check = new PdfFile(File.ReadAllBytes(edited), null))
                    Check(check.Count == 3 && Has(check, 2, "BRAVO"), "atomic overwrite reloads");
                session.Undo(); session.Save(edited);
                using (var check = new PdfFile(File.ReadAllBytes(edited), null))
                    Check(check.Count == 5 && Has(check, 4, "BRAVO"), "undo deletion after saving and reopen");
            }
        }

        private static void TestSourceChangeDetection(string root)
        {
            byte[] original = Fixture.Create("ALPHA", "BRAVO");
            byte[] replacement = Fixture.Create("DELTA", "BRAVO");
            Check(original.Length == replacement.Length, "change detection fixture uses equal-length PDFs");
            string path = Path.Combine(root, "external-change.pdf");
            string moved = Path.Combine(root, Guid.NewGuid().ToString("N") + ".pdf");
            File.WriteAllBytes(path, original);
            DateTime openedTime = File.GetLastWriteTimeUtc(path);
            using (var session = new DocumentSession(path, original, null))
            {
                session.DeletePages(new[] { 1 }, 0);
                var pending = session.PrepareSave(path);
                File.SetLastWriteTimeUtc(path, openedTime.AddMinutes(-10));
                Check(!pending.SourceChanged(), "timestamp-only change is safe with unsaved edits");
                File.Move(path, moved);
                try
                {
                    Check(pending.CheckSource() == SourceFileState.Missing, "a moved source is reported as missing");
                    File.WriteAllBytes(path, original);
                }
                finally { File.Delete(moved); }
                Check(!session.SourceChanged(), "a replacement containing identical bytes is safe");

                File.WriteAllBytes(path, replacement);
                File.SetLastWriteTimeUtc(path, openedTime);
                Check(pending.CheckSource() == SourceFileState.Modified, "other PDF contents are detected even at the same size and timestamp");
                Check(session.IsDirty && File.ReadAllBytes(path).SequenceEqual(replacement),
                    "checking for external changes preserves both versions");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    bool readFailed = false;
                    try { pending.CheckSource(); }
                    catch (IOException) { readFailed = true; }
                    Check(readFailed, "a sharing violation is reported as an I/O error");
                }
            }
            // The open command reads bytes before constructing the session. An outside
            // writer may replace the path between those two steps.
            using (var session = new DocumentSession(path, original, null))
                Check(session.SourceChanged(), "the file check uses the bytes actually loaded by the reader");
        }

        private static void TestBackgroundSave(string root)
        {
            // Run on a WPF dispatcher so save completion and foreground edits have the same
            // ordering as a real window, even if the file write finishes almost immediately.
            var frame = new DispatcherFrame();
            var run = Dispatcher.CurrentDispatcher.InvokeAsync<Task>(async () =>
            {
                try { await CheckBackgroundSave(root); await ReviewTests.BackgroundInk(root); }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            run.GetAwaiter().GetResult();
        }

        private static async Task CheckBackgroundSave(string root)
        {
            byte[] original = Fixture.Create("FIRST", "SECOND", "THIRD", "FOURTH");
            string source = Path.Combine(root, "background-source.pdf");
            string target = Path.Combine(root, "background-saved.pdf");
            string retry = Path.Combine(root, "background-retry.pdf");
            File.WriteAllBytes(source, original);
            using (var session = new DocumentSession(source, original, null))
            {
                session.DeletePages(new[] { 1 }, 0);
                Task saving = session.SaveAsync(target);
                session.PageIndex = 2;
                Check(Has(session.Document, session.PageIndex, "FOURTH"), "the live document can be read during a save");
                session.DeletePages(new[] { 0 }, 1);
                await saving;
                Check(session.FilePath == target && session.IsDirty && session.PageIndex == 1 && session.Document.Count == 2,
                    "Save As retains later edits and the current page");
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(target).AddMinutes(-10));
                Check(!session.PrepareSave(target).SourceChanged(), "a new edit during Save As does not become the disk baseline");
                using (var disk = new PdfFile(File.ReadAllBytes(target), null))
                    Check(disk.Count == 3 && Has(disk, 0, "FIRST") && Has(disk, 1, "THIRD") && Has(disk, 2, "FOURTH"),
                        "the first save writes exactly the revision captured before the next deletion");
                session.Undo();
                Check(!session.IsDirty, "undoing to the saved revision restores its clean checkpoint");
                session.Redo();
                File.WriteAllBytes(retry, original);
                using (File.Open(retry, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    bool failed = false;
                    try { await session.SaveAsync(retry); }
                    catch (IOException) { failed = true; }
                    Check(failed && session.FilePath == target && session.IsDirty, "a failed Save As keeps the path and dirty revision");
                }
                Check(!session.SourceChanged(), "a failed Save As keeps the last successful file as the disk baseline");
                Check(File.ReadAllBytes(retry).SequenceEqual(original), "failed replacement leaves the existing destination intact");
                await session.SaveAsync(retry);
                using (var disk = new PdfFile(File.ReadAllBytes(retry), null))
                    Check(!session.IsDirty && session.FilePath == retry && disk.Count == 2 && Has(disk, 0, "THIRD") && Has(disk, 1, "FOURTH"),
                        "retry records every edit made during the earlier save");
                var pending = session.PrepareSave(retry);
                Check(!pending.SourceChanged(), "the written file matches the last successful save");
                File.WriteAllBytes(retry, original);
                Check(pending.SourceChanged(), "a pending save detects changes made outside the application");
                session.Undo();
                session.Change("Rotate pages", 0, file => file.RotatePages(new[] { 0 }));
                await pending.WriteAsync();
                Check(session.IsDirty && session.Document.Count == 3 && !session.CanRedo,
                    "finishing a save after branching retains the new revision and its dirty flag");
                using (var disk = new PdfFile(File.ReadAllBytes(retry), null))
                    Check(disk.Count == 2 && Has(disk, 0, "THIRD"), "a snapshot survives its removal from undo history");
                Check(File.ReadAllBytes(source).SequenceEqual(original), "background Save As preserves the original source");
            }
        }

        private static void TestBookmarks(string root)
        {
            using (var empty = new PdfFile(Fixture.Create("Empty"), null))
                Check(PdfBookmark.Read(empty).Count == 0, "document without bookmarks");
            using (var cycle = new PdfFile(Fixture.CircularBookmarks(), null))
                Check(PdfBookmark.Read(cycle).Single().Children.Count == 0, "cycle in bookmark siblings and children");

            string path = Path.Combine(root, "bookmarks.pdf");
            byte[] bytes = Fixture.Bookmarks();
            File.WriteAllBytes(path, bytes);
            using (var session = new DocumentSession(path, bytes, null))
            {
                var entries = PdfBookmark.Read(session.Document);
                var chapter = entries[0];
                Check(entries.Count == 3 && chapter.Title == "第二章" && chapter.PageNumber == 2 && chapter.Expanded, "Unicode bookmark and initial expansion");
                var detail = chapter.Children[0];
                Check(detail.Title == "Details" && detail.PageNumber == 4 && detail.Destination.Left == 32 && detail.Destination.Top == 200, "nested XYZ destination");
                var appendix = chapter.Children[1];
                Check(appendix.PageNumber == 5 && appendix.Destination.Top == 520 && appendix.Destination.Left == null, "named GoTo action with FitH position");
                Check(entries[1].PageNumber == null && entries[2].PageNumber == null, "remote and missing targets never select a local page");

                session.DeletePages(new[] { 0, 3 }, 0);
                chapter.UpdatePageNumbers(session.Document.VisiblePages);
                Check(chapter.PageNumber == 1 && detail.PageNumber == null && appendix.PageNumber == 3, "deferred page deletion remaps bookmarks");
                session.Undo();
                chapter.UpdatePageNumbers(session.Document.VisiblePages);
                Check(chapter.PageNumber == 2 && detail.PageNumber == 4 && appendix.PageNumber == 5, "undo restores bookmark targets");
                session.Redo();
                using (var saved = new PdfFile(session.Document.Serialize(), null))
                {
                    var first = PdfBookmark.Read(saved)[0];
                    Check(first.PageNumber == 1 && first.Children[0].PageNumber == null && first.Children[1].PageNumber == 3, "reopened bookmark targets after deletion");
                }
                session.Undo();
                session.Change("移动页面", 0, f => f.MovePages(new[] { 3 }, 0));
                Check(PdfBookmark.Read(session.Document)[0].Children[0].PageNumber == 1, "moved page keeps its bookmark");
            }
        }

        private static void TestLinks(string root)
        {
            string path = Path.Combine(root, "links.pdf");
            byte[] bytes = Fixture.Links();
            File.WriteAllBytes(path, bytes);
            using (var session = new DocumentSession(path, bytes, null))
            {
                PdfDestination answer;
                using (var first = session.Document.OpenPage(0))
                {
                    var links = first.ReadLinks();
                    PdfLink At(double x, double y) => links.FirstOrDefault(l => l.Bounds.Contains(first.ToView(x, y)));
                    answer = At(54, 252).Destination;
                    Check(answer.VisibleNumber(null) == 3 && answer.Left == 42 && answer.Top == 112, "named GoTo action with page coordinates");
                    Check(At(250, 257).Destination.VisibleNumber(null) == 2, "direct page link");
                    Check(At(90, 202).Address.AbsoluteUri == "https://example.org/manual?chapter=2#pages", "web link retains query and fragment");
                    Check(At(69, 45).Address.AbsoluteUri == "https://example.org/guide", "printed URL detection");
                    Check(At(145, 45).Destination?.VisibleNumber(null) == 3 && At(145, 45).Address == null,
                        "explicit named destination takes priority over the printed URL");
                    Check(At(205, 202).Unsupported && At(240, 202).Unsupported && At(280, 202).Unsupported, "launch, file and remote actions are blocked");
                    Check(At(240, 115).Unsupported, "JavaScript action is blocked");
                    var rectangle = At(285, 115).Destination;
                    Check(rectangle.Left == 21 && rectangle.Top == 218 && At(330, 115).Destination.Left == 25, "FitR and FitV link coordinates");
                    Check(At(320, 202).Destination == null && At(320, 202).Address == null, "unresolved named link has no destination");
                    Check(At(360, 202) == null, "hidden link does not participate in hit testing");
                    Check(At(60, 150) != null && At(60, 110) != null && At(60, 130) == null && At(180, 110) == null,
                        "only the linked lines of a multiline annotation are clickable");
                }
                using (var second = session.Document.OpenPage(1))
                {
                    var link = second.ReadLinks().Single();
                    Check(link.Bounds.Contains(new Point(0.12, 0.16)) && link.Destination.Top == 280, "rotated and cropped link hit area");
                }
                using (var third = session.Document.OpenPage(2))
                {
                    var target = third.ReadLinks().Single().Destination;
                    Check(target.VisibleNumber(null) == 3 && target.Left == null && target.Top == 510, "same-page anchor");
                }
                session.DeletePages(new[] { 1 }, 0);
                Check(answer.VisibleNumber(session.Document.VisiblePages) == 2, "link page number follows deferred deletion");
                using (var saved = new PdfFile(session.Document.Serialize(), null))
                using (var first = saved.OpenPage(0))
                {
                    var links = first.ReadLinks();
                    Check(links.Single(l => l.Bounds.Contains(first.ToView(54, 252))).Destination.VisibleNumber(null) == 2 &&
                        links.Single(l => l.Bounds.Contains(first.ToView(250, 257))).Destination == null, "saved link destinations after deletion");
                }
                session.DeletePages(new[] { 1 }, 0);
                Check(answer.VisibleNumber(session.Document.VisiblePages) == null, "deleted target does not select a neighbor");
                session.Undo();
                session.Undo();
                Check(answer.VisibleNumber(session.Document.VisiblePages) == 3, "undo restores link");
                session.Change("移动页面", 0, f => f.MovePages(new[] { 2 }, 0));
                using (var first = session.Document.OpenPage(1))
                    Check(first.ReadLinks().Single(l => l.Bounds.Contains(first.ToView(54, 252))).Destination.VisibleNumber(null) == 1,
                        "link follows reordered page");
            }
            Check(PdfLink.WebAddress("http://example.org") != null && PdfLink.WebAddress("javascript:void(0)") == null &&
                PdfLink.WebAddress("https://user@example.org") == null && PdfLink.WebAddress("https://example.org\0bad") == null &&
                PdfLink.WebAddress(@"\\server\share") == null, "web address allowlist");
        }

        private static void TestReadingLocations(string root)
        {
            var labels = new[] { "ALPHA", "BRAVO", "CHARLIE", "DELTA", "ECHO", "FOXTROT" };
            using (var session = new DocumentSession(Path.Combine(root, "locations.pdf"), Fixture.Create(labels), null))
            using (var other = new PdfFile(Fixture.Create(new[] { "EXTRA" }), null))
            {
                int[] ids = Enumerable.Range(0, labels.Length).Select(session.PageId).ToArray();
                bool Matches(int id, int index, string text) => session.IndexOfPageId(id) == index &&
                    session.PageId(index) == id && Has(session.Document, index, text);
                session.DeletePages(new[] { 0, 2 }, 0); // B D E F
                Check(session.IndexOfPageId(ids[2]) == -1 && Matches(ids[3], 1, "DELTA"), "marks after deferred deletion");
                session.Change("Rotate", 1, f => f.RotatePages(new[] { 1 }));
                Check(Matches(ids[3], 1, "DELTA") && session.IndexOfPageId(ids[2]) == -1, "marks after applying a deferred deletion");
                session.Change("Move", 1, f => f.MovePages(new[] { 0, 2 }, 1)); // D B E F
                Check(Matches(ids[3], 0, "DELTA") && Matches(ids[1], 1, "BRAVO") && Matches(ids[4], 2, "ECHO"),
                    "marks follow moved and unselected pages");
                session.Change("Merge", 1, f => { f.InsertDocument(other, 1); f.InsertDocument(other, 3); });
                int inserted = session.PageId(1);
                Check(inserted != session.PageId(3) && Matches(inserted, 1, "EXTRA") && Matches(ids[4], 4, "ECHO"),
                    "identical inserted pages have separate reading locations");
                session.DeletePages(new[] { 1 }, 1);
                Check(session.IndexOfPageId(inserted) == -1 && Matches(ids[4], 3, "ECHO"), "a deleted mark never targets its neighbor");
                session.Undo();
                Check(Matches(inserted, 1, "EXTRA"), "undo restores the marked page");
                session.Undo();
                Check(session.IndexOfPageId(inserted) == -1 && Matches(ids[1], 1, "BRAVO"), "undo merge hides an inserted mark");
                session.Redo();
                Check(Matches(inserted, 1, "EXTRA"), "redo merge restores the same reading location");
                session.Undo();
                session.Change("New branch", 1, f => f.InsertDocument(other, 1));
                Check(session.PageId(1) != inserted && session.IndexOfPageId(inserted) == -1, "a new undo branch cannot reuse an old mark");
                session.Change("Delete", 0, f => f.DeletePages(new[] { 0, 2 }));
                Check(Matches(ids[4], 1, "ECHO") && session.IndexOfPageId(ids[1]) == -1, "reading locations after physical deletion");
                while (session.CanUndo) session.Undo();
                Check(labels.Select((text, i) => Matches(ids[i], i, text)).All(ok => ok) && !session.IsDirty, "undo restores all original reading locations");
            }
        }

        private static void TestDeleteHistory(string root)
        {
            string[] labels = { "ALPHA", "BRAVO", "CHARLIE", "DELTA", "ECHO", "FOXTROT", "GOLF", "HOTEL" };
            byte[] original = Fixture.Create(labels);
            string source = Path.Combine(root, "delete-history-source.pdf");
            File.WriteAllBytes(source, original);

            using (var session = new DocumentSession(source, original, null))
            {
                session.DeletePages(new[] { 1, 4 }, 1); // A C D F G H
                session.DeletePages(new[] { 1, 2 }, 1); // A F G H
                string[] remaining = { "ALPHA", "FOXTROT", "GOLF", "HOTEL" };
                Check(session.Document.Count == 4 && remaining.Select((name, i) => Has(session.Document, i, name)).All(b => b),
                    "consecutive and discontiguous deletions use current visible page numbers");

                string split = session.Split(root, new[] { 1 });
                int offset = 0;
                foreach (string part in Directory.GetFiles(split, "*.pdf").OrderBy(path => path))
                    using (var read = new PdfFile(File.ReadAllBytes(part), null))
                        for (int i = 0; i < read.Count; i++)
                            Check(Has(read, i, remaining[offset++]), "split while deletion history is live");
                Check(offset == 4, "split omitted exactly the deleted pages");

                try
                {
                    session.Change("test rollback", 0, f => { f.DeletePages(new[] { 1 }); throw new IOException("test failure"); });
                    throw new Exception("missing rollback error");
                }
                catch (IOException)
                {
                    Check(session.Document.Count == 4 && Has(session.Document, 1, "FOXTROT"), "failed edit kept deletion history");
                }

                session.Change("Edit text", 1, f =>
                {
                    using (var p = f.OpenPage(1)) p.ReplaceText(Target(p, "FOXTROT"), "REVISED", true);
                });
                Check(session.Document.Count == 4 && Has(session.Document, 1, "REVISED") && Has(session.Document, 2, "GOLF"),
                    "text edit addresses the visible page after multiple deferred deletions");
                session.Undo();
                Check(session.Document.Count == 4 && Has(session.Document, 1, "FOXTROT"), "undo text edit preserves the previous deletion view");

                session.Change("note", 1, f =>
                {
                    using (var p = f.OpenPage(1)) p.AddNote(new Point(120, 120), "after delete");
                });
                string saved = Path.Combine(root, "delete-history-saved.pdf");
                session.Save(saved);
                using (var check = new PdfFile(File.ReadAllBytes(saved), null))
                using (var p = check.OpenPage(1))
                    Check(check.Count == 4 && Has(check, 1, "FOXTROT") && p.Reviews().Single().Content == "after delete",
                        "edit after delete materializes on the intended page");

                session.Undo();
                using (var p = session.Document.OpenPage(1))
                    Check(session.Document.Count == 4 && p.Reviews().Count == 0, "undo mixed edit after saving");
                session.Undo();
                Check(session.Document.Count == 6 && Has(session.Document, 1, "CHARLIE") && Has(session.Document, 2, "DELTA"),
                    "one undo restores the entire range while keeping the earlier delete");
                session.Undo();
                Check(session.Document.Count == 8 && Has(session.Document, 4, "ECHO"), "restore original page order");
                session.Redo(); session.Redo(); session.Redo();
                using (var p = session.Document.OpenPage(1))
                    Check(!session.IsDirty && p.Reviews().Single().Content == "after delete", "redo delete/edit chain reaches saved checkpoint");
                session.Undo();
                session.DeletePages(new[] { 3 }, 2);
                Check(!session.CanRedo && session.Document.Count == 3 && Has(session.Document, 2, "GOLF"), "new deletion replaces redo branch");
                Check(File.ReadAllBytes(source).SequenceEqual(original), "source preserved through mixed deletion history");
            }
        }

        private static void TestPasswords(string root, string fixtureDirectory)
        {
            var source = Path.Combine(fixtureDirectory, "protected.pdf");
            var bytes = File.ReadAllBytes(source);
            try { using (new PdfFile(bytes, "wrong")) { } throw new Exception("accepted wrong password"); }
            catch (PasswordNeeded) { Check(true, "password prompt for protected file"); }
            using (var doc = new DocumentSession(source, bytes, "read"))
            {
                var inkFile = Path.Combine(root, "ink-protected.pdf");
                doc.DrawInk(0, new[] { new Point(70, 40), new Point(130, 80) },
                    new ReviewStyle(System.Windows.Media.Colors.Blue, 2));
                doc.Save(inkFile);
                using (var reopened = new PdfFile(File.ReadAllBytes(inkFile), "read"))
                using (var page = reopened.OpenPage(0))
                    Check(reopened.IsEncrypted && page.ErasableInk().Count == 1, "encrypted ink is readable with the password");
                try { using (new PdfFile(File.ReadAllBytes(inkFile), "wrong")) { } throw new Exception("ink removed password protection"); }
                catch (PasswordNeeded) { Check(true, "ink retains the document password"); }
                doc.Change("Edit text", 0, f =>
                {
                    using (var p = f.OpenPage(0)) p.ReplaceText(Target(p, "ALPHA"), "REVISED", true);
                });
                string editedText = Path.Combine(root, "text-edited-protected.pdf");
                doc.Save(editedText);
                var textBytes = File.ReadAllBytes(editedText);
                using (var reopened = new PdfFile(textBytes, "read"))
                    Check(reopened.IsEncrypted && Has(reopened, 0, "REVISED") && !Has(reopened, 0, "ALPHA"), "protected text replacement survives reopening with the password");
                try { using (new PdfFile(textBytes, "wrong")) { } throw new Exception("text edit removed password protection"); }
                catch (PasswordNeeded) { Check(true, "protected text edits still require the password"); }
                doc.DeletePages(new[] { 0 }, 0);
                string path = Path.Combine(root, "edited-protected.pdf");
                doc.Save(path);
                using (var reopened = new PdfFile(File.ReadAllBytes(path), "read"))
                    Check(reopened.IsEncrypted && reopened.Count == 2 && Has(reopened, 0, "BRAVO"), "protected edits retain password");
            }
            using (var doc = new PdfFile(File.ReadAllBytes(Path.Combine(fixtureDirectory, "readonly.pdf")), "read"))
            {
                Check(!doc.CanEdit && !doc.CanReview && !doc.CanAssemble, "honor restricted user permissions");
                using (var page = doc.OpenPage(0))
                {
                    try { page.AddInk(new[] { new Point(42, 10) }); Check(false, "accepted restricted ink"); }
                    catch (InvalidOperationException) { Check(page.Reviews().Count == 0, "reject ink on a restricted document"); }
                    if (!doc.CanCopy)
                    {
                        try { page.ExportImage(); Check(false, "accepted restricted export"); }
                        catch (InvalidOperationException) { Check(true, "block PNG export when copying is restricted"); }
                    }
                }
            }
        }

        private static void TestSuppliedChinese(string root, string path)
        {
            using (var doc = new DocumentSession(path, File.ReadAllBytes(path), null))
            {
                doc.Change("修改原有中文", 0, f =>
                {
                    using (var p = f.OpenPage(0))
                    {
                        var target = Target(p, "测试");
                        Check(target.Text.Contains("测试"), "locate subset-font original Chinese");
                        p.ReplaceText(target, "中文修订日期", true);
                    }
                });
                Check(Has(doc.Document, 0, "中文修订日期") && !Has(doc.Document, 0, "测试"), "replace original Chinese with new glyphs");
                doc.Save(Path.Combine(root, "edited-chinese.pdf"));
            }
        }
    }
}
