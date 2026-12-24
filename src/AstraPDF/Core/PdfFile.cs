using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed class PasswordNeeded : Exception
    {
        public PasswordNeeded() : base(Lang.T("Enter the password to open this PDF.", "此 PDF 需要正确的打开密码。")) { }
    }

    internal sealed class PdfFile : IDisposable
    {
        private GCHandle pinned, formCallbacks;
        private IntPtr form;
        private readonly string password;
        internal string Password => password;
        private List<PdfFile> retiredDocuments;
        private bool inputIsCurrent;
        internal void MarkNativeEdit() => inputIsCurrent = false;

        internal void UseEditedBytes(byte[] bytes)
        {
            var next = new PdfFile(bytes, password);
            // Open pages from the old revision retain their native document and pinned backing buffer.
            var oldHandle = Handle; Handle = next.Handle; next.Handle = oldHandle;
            var oldBuffer = pinned; pinned = next.pinned; next.pinned = oldBuffer;
            inputIsCurrent = true;
            next.form = form; form = IntPtr.Zero;
            next.formCallbacks = formCallbacks; formCallbacks = default;
            if (retiredDocuments == null) retiredDocuments = new List<PdfFile>();
            retiredDocuments.Add(next);
        }
        // Non-null only on a session's read view. Each entry is an index into the unmodified native PDF.
        internal int[] VisiblePages { get; private set; }
        // Only working copies with a structural edit need this map. Each slot names
        // the input page it came from, or -1 for a newly inserted page.
        internal int[] PageOrigins { get; private set; }
        internal IntPtr Handle { get; private set; }
        public int Count => VisiblePages?.Length ?? FPDF_GetPageCount(Handle);
        private uint Permissions => FPDF_GetDocPermissions(Handle);
        public bool CanEdit => (Permissions & 8) != 0;
        public bool CanReview => (Permissions & 32) != 0;
        public bool CanAssemble => CanEdit || (Permissions & 1024) != 0;
        public bool CanCopy => (Permissions & 16) != 0;
        public bool IsEncrypted => FPDF_GetSecurityHandlerRevision(Handle) >= 0;

        private PdfFile() { Handle = Require(FPDF_CreateNewDocument(), Lang.T("Could not create the PDF.", "无法创建 PDF。")); }

        public PdfFile(byte[] data, string password)
        {
            this.password = password;
            inputIsCurrent = true;
            if (data.Length == 0) throw new InvalidDataException(Lang.T("The file is empty.", "文件为空。"));
            pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var key = password == null ? null : Encoding.UTF8.GetBytes(password + "\0");
                Handle = FPDF_LoadMemDocument64(pinned.AddrOfPinnedObject(), (UIntPtr)data.Length, key);
                if (Handle == IntPtr.Zero)
                {
                    uint error = FPDF_GetLastError();
                    if (error == 4) throw new PasswordNeeded();
                    throw new InvalidDataException(Lang.T("Could not open the PDF. Its file format or encryption method is unsupported.", "无法打开 PDF，文件格式或加密方式无法识别。"));
                }
                if (Count == 0) throw new InvalidDataException(Lang.T("This PDF has no pages to display.", "此 PDF 没有可显示的页面。"));
            }
            catch { Dispose(); throw; }
        }

        public int PhysicalPageIndex(int index)
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return VisiblePages == null ? index : VisiblePages[index];
        }

        public PdfPage OpenPage(int index) => new PdfPage(this, PhysicalPageIndex(index));

        public System.Windows.Size PageSize(int index)
        {
            if (FPDF_GetPageSizeByIndex(Handle, PhysicalPageIndex(index), out double w, out double h) != 0 &&
                w > 0 && h > 0 && !double.IsInfinity(w + h)) return new System.Windows.Size(w, h);
            return System.Windows.Size.Empty;
        }

        internal void ShowPages(int[] physicalIndices) => VisiblePages = physicalIndices;

        internal int[] ViewAfterDeleting(int[] pages)
        {
            ValidateDeletion(pages);
            // Keep native page objects, annotations and links intact until a write is needed.
            int count = Count;
            var removed = new HashSet<int>(pages);
            var visible = new int[count - pages.Length];
            int next = 0;
            for (int i = 0; i < count; i++)
                if (!removed.Contains(i)) visible[next++] = VisiblePages == null ? i : VisiblePages[i];
            return visible;
        }

        internal PdfFile OpenSnapshotForEditing(InkEdit ink = null)
        {
            // A pending ink history can be replayed on the independent handle without
            // serializing the live document. Apply it before changing physical page numbers.
            var copy = new PdfFile(ink != null ? (byte[])pinned.Target : NativeBytes(), password);
            try
            {
                ink?.Replay(copy);
                if (VisiblePages != null)
                {
                    copy.MarkNativeEdit();
                    int kept = VisiblePages.Length - 1;
                    for (int i = copy.Count - 1; i >= 0; i--)
                    {
                        if (kept >= 0 && VisiblePages[kept] == i) kept--;
                        else FPDFPage_Delete(copy.Handle, i);
                    }
                    if (kept != -1 || copy.Count != VisiblePages.Length)
                        throw new InvalidDataException(Lang.T("Could not delete the selected pages.", "删除页面失败。"));
                }
                return copy;
            }
            catch { copy.Dispose(); throw; }
        }

        internal void DrawFormFields(IntPtr bitmap, IntPtr page, int width, int height)
        {
            if (FPDF_GetFormType(Handle) == 0) return;
            if (form == IntPtr.Zero)
            {
                if (!formCallbacks.IsAllocated) formCallbacks = GCHandle.Alloc(new FormInfo { Version = 1 }, GCHandleType.Pinned);
                form = Require(FPDFDOC_InitFormFillEnvironment(Handle, formCallbacks.AddrOfPinnedObject()), Lang.T("Could not display the form fields.", "无法显示表单字段。"));
            }
            FORM_OnAfterLoadPage(page, form);
            try { FPDF_FFLDraw(form, bitmap, page, 0, 0, width, height, 0, 1); }
            finally { FORM_OnBeforeClosePage(page, form); }
        }

        public byte[] Serialize()
        {
            if (VisiblePages != null)
                using (var working = OpenSnapshotForEditing()) return working.Serialize();
            return NativeBytes();
        }

        internal byte[] NativeBytes()
        {
            if (inputIsCurrent) return (byte[])pinned.Target;
            using (var output = new MemoryStream())
            {
                Exception failure = null;
                var buffer = new byte[65536];
                var writer = new FileWriter { Version = 1, Write = (self, data, size) =>
                {
                    try
                    {
                        int length = checked((int)size);
                        for (int offset = 0; offset < length;)
                        {
                            int chunk = Math.Min(buffer.Length, length - offset);
                            Marshal.Copy(IntPtr.Add(data, offset), buffer, 0, chunk);
                            output.Write(buffer, 0, chunk);
                            offset += chunk;
                        }
                        return 1;
                    }
                    catch (Exception ex) { failure = ex; return 0; }
                }};
                int result = FPDF_SaveAsCopy(Handle, ref writer, 2); // Full rewrite, retaining encryption.
                GC.KeepAlive(writer.Write);
                if (failure != null) throw new IOException(Lang.T("Could not write the PDF data.", "无法写入 PDF 数据。"), failure);
                Require(result, Lang.T("Could not write the PDF.", "PDF 写入失败。"));
                return output.ToArray();
            }
        }

        private void CheckPages(IReadOnlyList<int> pages)
        {
            int count = Count;
            if (pages.Count == 0 || pages.Any(i => i < 0 || i >= count) || pages.Distinct().Count() != pages.Count)
                throw new ArgumentException(Lang.T("The selected page numbers are invalid.", "选择的页码无效。"));
        }

        internal void RequireAssembly()
        {
            if (!CanAssemble) throw new InvalidOperationException(Lang.T("This PDF restricts page organization.", "此 PDF 的权限限制了页面整理。"));
        }

        private void ValidateDeletion(int[] pages)
        {
            RequireAssembly();
            CheckPages(pages);
            if (pages.Length == Count) throw new InvalidOperationException(Lang.T("The document must contain at least one page.", "文档至少需要保留一页。"));
        }

        private void ReorderOrigins(int[] pages, int destination)
        {
            var order = PageOrigins ?? Enumerable.Range(0, Count).ToArray();
            var selected = new HashSet<int>(pages);
            var remaining = order.Where((_, i) => !selected.Contains(i)).ToList();
            if (destination >= 0) remaining.InsertRange(destination, pages.Select(i => order[i]));
            PageOrigins = remaining.ToArray();
        }

        // Physical mutation on an editable working copy.
        public void DeletePages(int[] pages)
        {
            ValidateDeletion(pages);
            MarkNativeEdit();
            ReorderOrigins(pages, -1);
            int expected = Count - pages.Length;
            foreach (int index in pages.OrderByDescending(p => p)) FPDFPage_Delete(Handle, index);
            if (Count != expected) throw new InvalidOperationException(Lang.T("Could not delete the selected pages.", "删除页面失败。"));
        }

        // Destination is the new zero-based index after the selected pages are removed.
        public void MovePages(int[] pages, int destination)
        {
            RequireAssembly();
            CheckPages(pages);
            if (destination < 0 || destination > Count - pages.Length) throw new ArgumentOutOfRangeException(nameof(destination));
            MarkNativeEdit();
            Require(FPDF_MovePages(Handle, pages, (uint)pages.Length, destination), Lang.T("Could not move the selected pages.", "移动页面失败。"));
            ReorderOrigins(pages, destination);
        }

        public void RotatePages(int[] pages)
        {
            RequireAssembly();
            CheckPages(pages);
            MarkNativeEdit();
            foreach (int index in pages)
                using (var page = OpenPage(index))
                    FPDFPage_SetRotation(page.Handle, (FPDFPage_GetRotation(page.Handle) + 1) % 4);
        }

        public void InsertDocument(PdfFile source, int index)
        {
            RequireAssembly();
            source.RequireAssembly();
            var order = (PageOrigins ?? Enumerable.Range(0, Count)).ToList();
            Import(source, Enumerable.Range(0, source.Count).ToArray(), index);
            order.InsertRange(index, Enumerable.Repeat(-1, source.Count));
            PageOrigins = order.ToArray();
        }

        private void Import(PdfFile source, int[] pages, int index)
        {
            MarkNativeEdit();
            int expected = Count + pages.Length;
            var physical = source.VisiblePages == null ? pages : pages.Select(source.PhysicalPageIndex).ToArray();
            Require(FPDF_ImportPagesByIndex(Handle, source.Handle, physical, (uint)physical.Length, index), Lang.T("Could not import the pages.", "导入页面失败。"));
            if (Count != expected) throw new InvalidDataException(Lang.T("The imported page count does not match the selection.", "导入后的页数不一致。"));
        }

        public byte[] Extract(int[] pages)
        {
            RequireAssembly();
            CheckPages(pages);
            using (var output = new PdfFile())
            {
                output.Import(this, pages, 0);
                return output.Serialize();
            }
        }

        public void Dispose()
        {
            if (form != IntPtr.Zero) { FPDFDOC_ExitFormFillEnvironment(form); form = IntPtr.Zero; }
            if (formCallbacks.IsAllocated) formCallbacks.Free();
            if (Handle != IntPtr.Zero) { FPDF_CloseDocument(Handle); Handle = IntPtr.Zero; }
            if (pinned.IsAllocated) pinned.Free();
            if (retiredDocuments != null)
            {
                foreach (var previous in retiredDocuments) previous.Dispose();
                retiredDocuments.Clear();
            }
        }
    }
}
