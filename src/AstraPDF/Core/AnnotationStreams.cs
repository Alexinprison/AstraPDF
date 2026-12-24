using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using static AstraPDF.Core.ReviewStyle;

namespace AstraPDF.Core
{
    internal sealed partial class PdfStreams
    {
        // Only constants and invariant numeric operands from the gesture enter these
        // dictionaries. Comment text always goes through PDFium's Unicode string API.
        private uint Parse(string tokens) => qpdf_oh_parse(doc, Bytes.GetBytes(tokens + "\0"));

        internal void AddLine(int index, Point a, Point b, bool arrow, ReviewStyle style, PdfBox bounds, string path)
        {
            string end = arrow ? "/OpenArrow" : "/None";
            string geometry = $"/Subtype /Line /L [{XY(a)} {XY(b)}] /LE [/None {end}]" + (arrow ? " /Subj (Arrow)" : "");
            AppendStroke(CopyAnnotations(index), geometry, style, bounds, path, DateTime.UtcNow);
        }

        // The background writer works only with immutable gesture data and a private qpdf
        // handle. It must never call into the live PDFium instance on the UI thread.
        private void ApplyInk(InkEdit ink)
        {
            foreach (var batch in ink.ByPage())
            {
                uint annotations = CopyAnnotations(batch.Key);
                foreach (var change in batch)
                {
                    if (change.Removed != null)
                    {
                        foreach (int index in change.Removed)
                        {
                            uint item = qpdf_oh_get_array_item(doc, annotations, index);
                            uint kind = qpdf_oh_get_key_if_dict(doc, item, "/Subtype");
                            if (Marshal.PtrToStringAnsi(qpdf_oh_get_name(doc, kind)) != "/Ink" ||
                                (qpdf_oh_has_key(doc, item, "/F") != 0 &&
                                 ((int)qpdf_oh_get_numeric_value(doc, qpdf_oh_get_key(doc, item, "/F")) & (64 | 128 | 512)) != 0))
                                throw new InvalidDataException(Lang.T("Could not verify the erased ink.", "无法验证已擦除的笔迹。"));
                            qpdf_oh_erase_item(doc, annotations, index);
                            Check();
                        }
                    }
                    else
                    {
                        string points = string.Join(" ", change.Stroke.Select(XY));
                        AppendStroke(annotations, $"/Subtype /Ink /InkList [[{points}]]", change.Style,
                            PdfPage.StrokeBounds(change.Stroke, change.Style.Width),
                            PdfPage.PathCommands(change.Stroke), change.Created);
                    }
                }
            }
        }

        private void AppendStroke(uint annotations, string geometry, ReviewStyle style, PdfBox bounds, string path, DateTime created)
        {
            string box = $"[{N(bounds.Left)} {N(bounds.Bottom)} {N(bounds.Right)} {N(bounds.Top)}]";
            string date = created.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture);
            uint annotation = Parse($"<< /Type /Annot {geometry} /F 4 /Rect {box} /Border [0 0 {N(style.Width)}] " +
                $"/C [{style.Rgb}] /BS << /S /S /W {N(style.Width)} >> /M ({date}) >>");
            uint stream = qpdf_oh_new_stream(doc);
            uint nil = qpdf_oh_new_null(doc);
            byte[] data = Bytes.GetBytes(style.Stroke + path + " S Q");
            qpdf_oh_replace_stream_data(doc, stream, data, (UIntPtr)data.Length, nil, nil);
            uint dict = qpdf_oh_get_dict(doc, stream);
            qpdf_oh_replace_key(doc, dict, "/Type", Parse("/XObject"));
            qpdf_oh_replace_key(doc, dict, "/Subtype", Parse("/Form"));
            qpdf_oh_replace_key(doc, dict, "/BBox", Parse(box));
            uint appearance = qpdf_oh_new_dictionary(doc);
            qpdf_oh_replace_key(doc, appearance, "/N", stream);
            qpdf_oh_replace_key(doc, annotation, "/AP", appearance);
            qpdf_oh_append_item(doc, annotations, qpdf_make_indirect_object(doc, annotation));
            Check();
        }

        private uint CopyAnnotations(int index)
        {
            // The existing array may be indirect and shared. Retain every link, form and comment.
            uint page = Page(index);
            uint previous = qpdf_oh_get_key(doc, page, "/Annots");
            uint annotations = qpdf_oh_new_array(doc);
            if (qpdf_oh_is_array(doc, previous) != 0)
            {
                int count = qpdf_oh_get_array_n_items(doc, previous);
                for (int i = 0; i < count; ++i)
                    qpdf_oh_append_item(doc, annotations, qpdf_oh_get_array_item(doc, previous, i));
            }
            qpdf_oh_replace_key(doc, page, "/Annots", annotations);
            Check();
            return annotations;
        }

        [DllImport(Dll)] private static extern uint qpdf_oh_get_dict(IntPtr doc, uint stream);
        [DllImport(Dll)] private static extern uint qpdf_oh_new_array(IntPtr doc);
        [DllImport(Dll)] private static extern int qpdf_oh_get_array_n_items(IntPtr doc, uint obj);
        [DllImport(Dll)] private static extern void qpdf_oh_append_item(IntPtr doc, uint obj, uint item);
        [DllImport(Dll)] private static extern void qpdf_oh_erase_item(IntPtr doc, uint obj, int index);
    }
}
