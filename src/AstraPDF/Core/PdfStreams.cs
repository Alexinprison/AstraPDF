using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AstraPDF.Core
{
    // qpdf owns the object handles and the output buffer. Its input remains pinned until cleanup.
    internal sealed partial class PdfStreams : IDisposable
    {
        internal static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        private const string Dll = "qpdf30.dll";
        private IntPtr doc;
        private GCHandle input;

        internal PdfStreams(byte[] data = null, string password = null)
        {
            doc = qpdf_init();
            if (doc == IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                qpdf_silence_errors(doc);
                qpdf_set_suppress_warnings(doc, 1);
                if (data == null) Check(qpdf_empty_pdf(doc));
                else
                {
                    input = GCHandle.Alloc(data, GCHandleType.Pinned);
                    var key = password == null ? null : Encoding.UTF8.GetBytes(password + "\0");
                    Check(qpdf_read_memory(doc, "document", input.AddrOfPinnedObject(), (ulong)data.LongLength, key));
                }
            }
            catch { Dispose(); throw; }
        }

        private void Check(int status = 0)
        {
            if ((status & 2) != 0 || qpdf_has_error(doc) != 0)
            {
                var error = qpdf_get_error(doc);
                var detail = error == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(qpdf_get_error_full_text(doc, error));
                throw new InvalidDataException(Lang.T("Could not update the PDF content stream. ", "无法更新 PDF 内容流。") + detail);
            }
        }

        internal uint Page(int index)
        {
            uint page = qpdf_get_page_n(doc, (UIntPtr)index);
            Check();
            return page;
        }

        internal void CopyPage(PdfStreams source, uint page)
        {
            Check(qpdf_add_page(doc, source.doc, page, 0));
        }

        // Background saves use a private qpdf handle so that PDFium remains exclusively
        // on the reader's thread. Removing pages in the source retains catalog-level data.
        internal static byte[] WriteChanges(byte[] bytes, string password, int[] visiblePages, InkEdit ink)
        {
            bool encrypted;
            int expected;
            byte[] output;
            using (var source = new PdfStreams(bytes, password))
            {
                encrypted = qpdf_is_encrypted(source.doc) != 0;
                source.Check();
                int count = qpdf_get_num_pages(source.doc);
                source.Check();
                expected = visiblePages?.Length ?? count;
                if (ink != null) source.ApplyInk(ink);
                if (visiblePages != null)
                {
                    int kept = visiblePages.Length - 1;
                    for (int i = count - 1; i >= 0; i--)
                    {
                        if (kept >= 0 && i == visiblePages[kept]) kept--;
                        else source.Check(qpdf_remove_page(source.doc, source.Page(i)));
                    }
                    if (kept != -1) throw new InvalidDataException(Lang.T("Could not delete the selected pages.", "删除页面失败。"));
                }
                output = source.Write();
            }
            using (var check = new PdfStreams(output, password))
            {
                int count = qpdf_get_num_pages(check.doc);
                check.Check();
                bool stillEncrypted = qpdf_is_encrypted(check.doc) != 0;
                check.Check();
                if (count != expected || stillEncrypted != encrypted)
                    throw new InvalidDataException(Lang.T("The edited PDF failed its integrity check.", "编辑结果未通过完整性检查。"));
            }
            return output;
        }

        internal string Contents(uint page)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                Check(qpdf_oh_get_page_content_data(doc, page, out buffer, out var length));
                var bytes = new byte[checked((int)length.ToUInt64())];
                if (bytes.Length > 0) Marshal.Copy(buffer, bytes, 0, bytes.Length);
                return Bytes.GetString(bytes);
            }
            finally { if (buffer != IntPtr.Zero) qpdf_oh_free_buffer(ref buffer); }
        }

        internal void SetContents(uint page, string contents)
        {
            var data = Bytes.GetBytes(contents);
            uint stream = qpdf_oh_new_stream(doc);
            uint nil = qpdf_oh_new_null(doc);
            qpdf_oh_replace_stream_data(doc, stream, data, (UIntPtr)data.Length, nil, nil);
            qpdf_oh_replace_key(doc, page, "/Contents", stream);
            Check();
        }

        private uint Resources(uint page)
        {
            for (int i = 0; i < 1024 && qpdf_oh_is_dictionary(doc, page) != 0; i++)
            {
                if (qpdf_oh_has_key(doc, page, "/Resources") != 0) return qpdf_oh_get_key(doc, page, "/Resources");
                page = qpdf_oh_get_key(doc, page, "/Parent");
            }
            throw new InvalidDataException(Lang.T("The page has no font resources.", "此页缺少字体资源。"));
        }

        private uint CopyDictionary(uint source)
        {
            uint copy = qpdf_oh_new_dictionary(doc);
            if (qpdf_oh_is_dictionary(doc, source) == 0) return copy;
            qpdf_oh_begin_dict_key_iter(doc, source);
            while (qpdf_oh_dict_more_keys(doc) != 0)
            {
                IntPtr key = qpdf_oh_dict_next_key(doc);
                qpdf_oh_replace_key_raw(doc, copy, key, qpdf_oh_get_key_raw(doc, source, key));
            }
            Check();
            return copy;
        }

        internal void AddFont(uint page, string alias, PdfStreams source, uint sourcePage, string sourceName)
        {
            var sourceFonts = qpdf_oh_get_key(source.doc, source.Resources(sourcePage), "/Font");
            var font = qpdf_oh_get_key(source.doc, sourceFonts, sourceName);
            if (qpdf_oh_is_dictionary(source.doc, font) == 0) throw PdfInstruction.BadStream();
            if (qpdf_oh_is_indirect(source.doc, font) == 0) font = qpdf_make_indirect_object(source.doc, font);
            SetFont(page, alias, qpdf_oh_copy_foreign_object(doc, source.doc, font));
        }

        private void SetFont(uint page, string alias, uint font)
        {
            // Both dictionaries may be inherited or shared, including by a sibling page or a Form.
            uint resources = CopyDictionary(Resources(page));
            uint fonts = CopyDictionary(qpdf_oh_get_key(doc, resources, "/Font"));
            qpdf_oh_replace_key(doc, fonts, alias, font);
            qpdf_oh_replace_key(doc, resources, "/Font", fonts);
            qpdf_oh_replace_key(doc, page, "/Resources", resources);
            Check();
        }

        internal bool GraphicsFont(uint page, string stateName, out double size, string alias = null)
        {
            uint states = qpdf_oh_get_key(doc, Resources(page), "/ExtGState");
            uint name = qpdf_oh_parse(doc, Bytes.GetBytes(stateName + "\0"));
            uint state = qpdf_oh_get_key_raw(doc, states, qpdf_oh_get_name(doc, name));
            uint array = qpdf_oh_get_key_if_dict(doc, state, "/Font");
            size = 0;
            if (qpdf_oh_is_array(doc, array) == 0) return false;
            uint font = qpdf_oh_get_array_item(doc, array, 0);
            if (qpdf_oh_is_dictionary(doc, font) == 0) throw PdfInstruction.BadStream();
            size = qpdf_oh_get_numeric_value(doc, qpdf_oh_get_array_item(doc, array, 1));
            if (alias != null) SetFont(page, alias, font);
            Check();
            return true;
        }

        internal byte[] Write()
        {
            Check(qpdf_init_write_memory(doc));
            qpdf_set_preserve_encryption(doc, 1);
            Check(qpdf_write(doc));
            var bytes = new byte[checked((int)qpdf_get_buffer_length(doc).ToUInt64())];
            Marshal.Copy(qpdf_get_buffer(doc), bytes, 0, bytes.Length);
            return bytes;
        }

        public void Dispose()
        {
            if (doc != IntPtr.Zero) qpdf_cleanup(ref doc);
            if (input.IsAllocated) input.Free();
        }

        [DllImport(Dll)] private static extern IntPtr qpdf_init();
        [DllImport(Dll)] private static extern void qpdf_cleanup(ref IntPtr doc);
        [DllImport(Dll)] private static extern void qpdf_silence_errors(IntPtr doc);
        [DllImport(Dll)] private static extern void qpdf_set_suppress_warnings(IntPtr doc, int value);
        [DllImport(Dll)] private static extern int qpdf_has_error(IntPtr doc);
        [DllImport(Dll)] private static extern IntPtr qpdf_get_error(IntPtr doc);
        [DllImport(Dll)] private static extern IntPtr qpdf_get_error_full_text(IntPtr doc, IntPtr e);
        [DllImport(Dll)] private static extern int qpdf_empty_pdf(IntPtr doc);
        [DllImport(Dll)] private static extern int qpdf_read_memory(IntPtr doc, string name, IntPtr data, ulong size, byte[] key);
        [DllImport(Dll)] private static extern uint qpdf_get_page_n(IntPtr doc, UIntPtr index);
        [DllImport(Dll)] private static extern int qpdf_get_num_pages(IntPtr doc);
        [DllImport(Dll)] private static extern int qpdf_is_encrypted(IntPtr doc);
        [DllImport(Dll)] private static extern int qpdf_remove_page(IntPtr doc, uint page);
        [DllImport(Dll)] private static extern int qpdf_add_page(IntPtr doc, IntPtr source, uint page, int first);
        [DllImport(Dll)] private static extern int qpdf_oh_get_page_content_data(IntPtr doc, uint page, out IntPtr data, out UIntPtr len);
        [DllImport(Dll)] private static extern void qpdf_oh_free_buffer(ref IntPtr data);
        [DllImport(Dll)] private static extern uint qpdf_oh_new_stream(IntPtr doc);
        [DllImport(Dll)] private static extern uint qpdf_oh_new_null(IntPtr doc);
        [DllImport(Dll)] private static extern void qpdf_oh_replace_stream_data(IntPtr doc, uint obj, byte[] bytes, UIntPtr len, uint filter, uint parameters);
        [DllImport(Dll)] private static extern void qpdf_oh_replace_key(IntPtr doc, uint obj, string key, uint value);
        [DllImport(Dll, EntryPoint = "qpdf_oh_replace_key")] private static extern void qpdf_oh_replace_key_raw(IntPtr doc, uint obj, IntPtr key, uint value);
        [DllImport(Dll)] private static extern uint qpdf_oh_get_key(IntPtr doc, uint obj, string key);
        [DllImport(Dll, EntryPoint = "qpdf_oh_get_key")] private static extern uint qpdf_oh_get_key_raw(IntPtr doc, uint obj, IntPtr key);
        [DllImport(Dll)] private static extern int qpdf_oh_has_key(IntPtr doc, uint obj, string key);
        [DllImport(Dll)] private static extern int qpdf_oh_is_dictionary(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern uint qpdf_oh_new_dictionary(IntPtr doc);
        [DllImport(Dll)] private static extern void qpdf_oh_begin_dict_key_iter(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern int qpdf_oh_dict_more_keys(IntPtr doc);
        [DllImport(Dll)] private static extern IntPtr qpdf_oh_dict_next_key(IntPtr doc);
        [DllImport(Dll)] private static extern uint qpdf_oh_parse(IntPtr doc, byte[] value);
        [DllImport(Dll)] private static extern IntPtr qpdf_oh_get_name(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern int qpdf_oh_is_array(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern uint qpdf_oh_get_array_item(IntPtr doc, uint obj, int index);
        [DllImport(Dll)] private static extern uint qpdf_oh_get_key_if_dict(IntPtr doc, uint obj, string key);
        [DllImport(Dll)] private static extern double qpdf_oh_get_numeric_value(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern int qpdf_oh_is_indirect(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern uint qpdf_make_indirect_object(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern uint qpdf_oh_copy_foreign_object(IntPtr doc, IntPtr source, uint obj);
        [DllImport(Dll)] private static extern int qpdf_init_write_memory(IntPtr doc);
        [DllImport(Dll)] private static extern void qpdf_set_preserve_encryption(IntPtr doc, int flag);
        [DllImport(Dll)] private static extern int qpdf_write(IntPtr doc);
        [DllImport(Dll)] private static extern IntPtr qpdf_get_buffer(IntPtr doc);
        [DllImport(Dll)] private static extern UIntPtr qpdf_get_buffer_length(IntPtr doc);
    }
}
