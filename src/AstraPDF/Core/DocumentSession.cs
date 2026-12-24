using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace AstraPDF.Core
{
    internal enum SourceFileState { Unchanged, Modified, Missing }

    internal sealed class DocumentSession : IDisposable
    {
        private sealed class Revision
        {
            public byte[] Bytes;
            public int[] VisiblePages;
            public InkEdit Ink;
            public int[] PageIds;
            public string Operation;
            public int Page;
            public long Id;
        }

        private readonly List<Revision> history = new List<Revision>();
        private readonly string password;
        private int position;
        private int nextPageId;
        // Reuse the verified output if the same deferred revision is saved twice or edited again.
        private byte[] savedViewBytes;
        private long nextId, savedId;
        private long fileSize;
        private Task<byte[]> fileDigest;
        private int saveInProgress;
        public event Action ReplacingDocument;
        public PdfFile Document { get; private set; }
        public string FilePath { get; private set; }
        public bool IsDirty => history[position].Id != savedId;
        public bool CanUndo => position > 0;
        public bool CanRedo => position + 1 < history.Count;
        public string UndoLabel => CanUndo ? history[position].Operation : "";
        public string RedoLabel => CanRedo ? history[position + 1].Operation : "";
        public int PageIndex
        {
            get => history[position].Page;
            set => history[position].Page = Math.Max(0, Math.Min(Document.Count - 1, value));
        }

        public DocumentSession(string path, byte[] bytes, string password)
        {
            FilePath = Path.GetFullPath(path);
            this.password = password;
            Document = new PdfFile(bytes, password);
            nextPageId = Document.Count;
            history.Add(new Revision { Bytes = bytes });
            fileSize = bytes.LongLength;
            // Hash the exact revision that was opened, without rereading the file or delaying the window.
            fileDigest = Task.Run(() => Digest(bytes));
        }

        // Reading locations identify the same page across edits and undo, even if
        // its page number changes. Initially the physical page index is its ID.
        internal int PageId(int index)
        {
            int physical = Document.PhysicalPageIndex(index);
            return history[position].PageIds?[physical] ?? physical;
        }

        internal int IndexOfPageId(int id)
        {
            var ids = history[position].PageIds;
            int physical = ids == null ? id : Array.IndexOf(ids, id);
            if (physical < 0) return -1;
            var visible = Document.VisiblePages;
            if (visible == null) return physical < Document.Count ? physical : -1;
            int index = Array.BinarySearch(visible, physical);
            return index >= 0 ? index : -1;
        }

        private int[] EditedPageIds(PdfFile working)
        {
            var ids = history[position].PageIds;
            var visible = Document.VisiblePages;
            if (visible != null) ids = ids == null ? visible : Array.ConvertAll(visible, i => ids[i]);
            if (working.PageOrigins == null) return ids;
            return Array.ConvertAll(working.PageOrigins, i => i < 0 ? nextPageId++ : ids?[i] ?? i);
        }

        private void SwitchTo(PdfFile next)
        {
            ReplacingDocument?.Invoke();
            Document.Dispose();
            Document = next;
        }

        public void Change(string label, int focusPage, Action<PdfFile> edit)
        {
            // PDFium can partially mutate a document on failure. Work on an independent handle.
            byte[] result;
            int[] pageIds;
            int expectedPages;
            using (var working = savedViewBytes == null ? Document.OpenSnapshotForEditing(history[position].Ink) : new PdfFile(savedViewBytes, password))
            {
                edit(working);
                expectedPages = working.Count;
                result = working.Serialize();
                pageIds = EditedPageIds(working);
            }
            var verified = VerifyOutput(result, expectedPages);
            SwitchTo(verified);
            Commit(new Revision { Bytes = result, PageIds = pageIds, Operation = label }, focusPage);
        }

        private PdfFile VerifyOutput(byte[] result, int expectedPages)
        {
            var verified = new PdfFile(result, password);
            if (verified.Count == expectedPages && verified.IsEncrypted == Document.IsEncrypted) return verified;
            verified.Dispose();
            throw new InvalidDataException(Lang.T("The edited PDF failed its integrity check.", "编辑结果未通过完整性检查。"));
        }

        internal void DrawInk(int index, IEnumerable<Point> points, ReviewStyle style) =>
            ApplyInk(index, new InkEdit(history[position].Ink, Document.PhysicalPageIndex(index), points, style));

        internal void EraseInk(int index, IEnumerable<ReviewItem> items) =>
            ApplyInk(index, new InkEdit(history[position].Ink, Document.PhysicalPageIndex(index), items));

        private void ApplyInk(int index, InkEdit edit)
        {
            if (!Document.CanReview) throw new InvalidOperationException(Lang.T("This PDF restricts annotations.", "此 PDF 的权限限制了批注。"));
            var current = history[position];
            // Drawing should not rewrite hundreds of pages. Apply to the live render handle
            // and reconstruct it from the last committed revision on a partial native failure.
            try { using (var page = Document.OpenPage(index)) edit.Apply(page); }
            catch { SwitchTo(Reopen(current)); throw; }
            Commit(new Revision { Bytes = current.Bytes, VisiblePages = current.VisiblePages,
                PageIds = current.PageIds, Ink = edit, Operation = edit.Removed == null ? "添加手写批注" : "擦除笔迹" }, index);
        }

        public void DeletePages(int[] pages, int focusPage)
        {
            var visible = Document.ViewAfterDeleting(pages);
            var current = history[position];
            var revision = new Revision { Bytes = current.Bytes, PageIds = current.PageIds, Ink = current.Ink, VisiblePages = visible, Operation = "删除页面" };
            Document.ShowPages(visible);
            Commit(revision, focusPage);
        }

        private void Commit(Revision revision, int focusPage)
        {
            savedViewBytes = null;
            if (CanRedo) history.RemoveRange(position + 1, history.Count - position - 1);
            revision.Id = ++nextId;
            history.Add(revision);
            position++;
            PageIndex = focusPage;
            // Sibling page removal and ink revisions share their base byte array.
            // Retain the most recent undo even when its base PDF exceeds the memory budget.
            while (history.Count > 2 && (history.Count > 32 || UndoStorageBytes() > 192L * 1024 * 1024))
            {
                history.RemoveAt(0);
                position--;
            }
        }

        private long UndoStorageBytes()
        {
            long bases = history.Select(r => r.Bytes).Distinct().Sum(b => b.LongLength);
            // A deferred history cannot free its single base: the viewer needs it even
            // with no undo entries. Mixed content snapshots retain their usual total budget.
            if (bases == history[position].Bytes.LongLength) bases = 0;
            return bases + history.SelectMany(r => new[] { r.VisiblePages, r.PageIds })
                .Distinct().Sum(pages => (pages?.LongLength ?? 0) * sizeof(int));
        }

        private PdfFile Reopen(Revision revision)
        {
            var next = new PdfFile(revision.Bytes, password);
            try
            {
                revision.Ink?.Replay(next);
                next.ShowPages(revision.VisiblePages);
                return next;
            }
            catch { next.Dispose(); throw; }
        }

        private void Restore(int index)
        {
            var revision = history[index];
            var current = history[position];
            if (revision.Bytes == current.Bytes && revision.Ink == current.Ink) Document.ShowPages(revision.VisiblePages);
            else SwitchTo(Reopen(revision));
            savedViewBytes = null;
            position = index;
        }
        public void Undo() { if (CanUndo) Restore(position - 1); }
        public void Redo() { if (CanRedo) Restore(position + 1); }

        private static byte[] Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        public bool SourceChanged() => CheckSource(FilePath, fileSize, fileDigest) != SourceFileState.Unchanged;

        private static SourceFileState CheckSource(string path, long size, Task<byte[]> digest)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
                {
                    if (stream.Length != size) return SourceFileState.Modified;
                    using (var sha = SHA256.Create())
                        return sha.ComputeHash(stream).SequenceEqual(digest.GetAwaiter().GetResult())
                            ? SourceFileState.Unchanged : SourceFileState.Modified;
                }
            }
            catch (FileNotFoundException) { return SourceFileState.Missing; }
            catch (DirectoryNotFoundException) { return SourceFileState.Missing; }
        }

        internal sealed class PendingSave
        {
            private readonly DocumentSession owner;
            private readonly long revisionId;
            private readonly byte[] bytes;
            private readonly int[] visiblePages;
            private readonly InkEdit ink;
            private readonly bool cacheOutput;
            private readonly string targetPath, sourcePath;
            private readonly long sourceSize;
            private readonly Task<byte[]> sourceDigest;

            internal PendingSave(DocumentSession owner, string path)
            {
                this.owner = owner;
                var revision = owner.history[owner.position];
                revisionId = revision.Id;
                // Committed byte buffers and deletion maps are never mutated in place.
                bytes = owner.savedViewBytes ?? revision.Bytes;
                visiblePages = owner.savedViewBytes == null ? revision.VisiblePages : null;
                ink = owner.savedViewBytes == null ? revision.Ink : null;
                cacheOutput = revision.VisiblePages != null || revision.Ink != null;
                targetPath = Path.GetFullPath(path);
                sourcePath = owner.FilePath;
                sourceSize = owner.fileSize;
                sourceDigest = owner.fileDigest;
            }

            public SourceFileState CheckSource() => DocumentSession.CheckSource(sourcePath, sourceSize, sourceDigest);
            public bool SourceChanged() => CheckSource() != SourceFileState.Unchanged;

            public Task WriteAsync() => WriteCoreAsync(true);
            internal void Write() => WriteCoreAsync(false).GetAwaiter().GetResult();

            private async Task WriteCoreAsync(bool background)
            {
                if (Interlocked.CompareExchange(ref owner.saveInProgress, 1, 0) != 0)
                    throw new InvalidOperationException(Lang.T("A save is already in progress.", "文件正在保存。"));
                try
                {
                    var result = background ? await Task.Run(WriteSnapshot) : WriteSnapshot();
                    // The await resumes on the initiating UI context. Later edits and navigation
                    // keep their history position, even when the original revision was discarded.
                    owner.FilePath = targetPath;
                    owner.savedId = revisionId;
                    owner.fileSize = result.Bytes.LongLength;
                    owner.fileDigest = Task.FromResult(result.Digest);
                    if (cacheOutput && owner.history.Count > 0 && owner.history[owner.position].Id == revisionId)
                        owner.savedViewBytes = result.Bytes;
                }
                finally { Interlocked.Exchange(ref owner.saveInProgress, 0); }
            }

            private (byte[] Bytes, byte[] Digest) WriteSnapshot()
            {
                byte[] output = visiblePages == null && ink == null ? bytes : PdfStreams.WriteChanges(bytes, owner.password, visiblePages, ink);
                var digest = DocumentSession.Digest(output);
                WriteAtomic(targetPath, output);
                return (output, digest);
            }
        }

        public PendingSave PrepareSave(string path) => new PendingSave(this, path);
        public Task SaveAsync(string path) => PrepareSave(path).WriteAsync();
        public void Save(string path) => PrepareSave(path).Write();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern bool MoveFileExW(string source, string destination, uint flags);

        private static void ReplaceExisting(string temp, string path)
        {
            try { File.Replace(temp, path, null); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 50 || (ex.HResult & 0xffff) == 1)
            {
                // Some file shares implement rename-with-replacement but not ReplaceFileW.
                if (!MoveFileExW(temp, path, 1 | 8)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        internal static void WriteAtomic(string path, byte[] bytes)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), ".astrapdf-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) ReplaceExisting(temp, path);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public string Split(string parent, int[] cutAfter)
        {
            int count = Document.Count;
            int[] cuts = cutAfter.Distinct().OrderBy(n => n).ToArray();
            if (cuts.Length == 0 || cuts[0] < 1 || cuts[cuts.Length - 1] >= count)
                throw new ArgumentException(Lang.T("Split points must be page numbers before the last page.", "分割点必须是最后一页之前的页码。"));
            string name = Path.GetFileNameWithoutExtension(FilePath);
            string folderName = name + Lang.T("-split", "-拆分");
            string destination = Path.Combine(parent, folderName);
            for (int suffix = 2; Directory.Exists(destination) || File.Exists(destination); suffix++)
                destination = Path.Combine(parent, folderName + "-" + suffix);
            string staging = Path.Combine(parent, ".astrapdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                int first = 0;
                foreach (int end in cuts.Concat(new[] { count }))
                {
                    int[] pages = Enumerable.Range(first, end - first).ToArray();
                    byte[] part = Document.Extract(pages);
                    using (var check = new PdfFile(part, null))
                        if (check.Count != pages.Length) throw new InvalidDataException(Lang.T("A split PDF contains an unexpected number of pages.", "拆分后页数不符。"));
                    string filename = $"{name}-{first + 1:D3}-{end:D3}.pdf";
                    File.WriteAllBytes(Path.Combine(staging, filename), part);
                    first = end;
                }
                Directory.Move(staging, destination);
                return destination;
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }

        public void Dispose() { ReplacingDocument?.Invoke(); Document.Dispose(); history.Clear(); savedViewBytes = null; }
    }
}
