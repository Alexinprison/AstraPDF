using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AstraPDF.Tests
{
    internal static class Fixture
    {
        // A small independent PDF writer for predictable object positions, page order and rotation.
        internal static byte[] Create(params string[] pageLabels)
        {
            var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>" };
            var pageRefs = new List<string>();
            for (int i = 0; i < pageLabels.Length; i++)
            {
                int page = objects.Count + 1;
                pageRefs.Add(page + " 0 R");
                string rotation = i == 1 ? "/Rotate 90 /CropBox [10 10 390 310]" : "";
                objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 320] {rotation} /Contents {page + 1} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
                string stream = "q 0.90 0.95 0.92 rg 26 229 342 56 re f Q\n" +
                    $"BT /F1 18 Tf 1 0 0 1 40 250 Tm ({pageLabels[i]}) Tj ET\n" +
                    "BT /F1 12 Tf 1 0 0 1 242 250 Tm (NEIGHBOR) Tj ET\n" +
                    "BT /F1 14 Tf 1 0 0 1 40 195 Tm (Review selection) Tj ET\n" +
                    "BT /F1 14 Tf 1 0 0 1 40 170 Tm (Second line) Tj ET\n";
                objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}endstream");
            }
            objects[1] = $"<< /Type /Pages /Count {pageLabels.Length} /Kids [{string.Join(" ", pageRefs)}] >>";
            return Pack(objects);
        }

        internal static byte[] Bookmarks()
        {
            const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources <<>> >>";
            return Pack(new List<string> {
                "<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R /Names << /Dests << /Names [(appendix) [7 0 R /FitH 520]] >> >> >>",
                "<< /Type /Pages /Count 5 /Kids [3 0 R 4 0 R 5 0 R 6 0 R 7 0 R] >>",
                page, page, page, page, page,
                "<< /Type /Outlines /First 9 0 R /Last 13 0 R /Count 5 >>",
                "<< /Title <FEFF7B2C4E8C7AE0> /Parent 8 0 R /First 10 0 R /Last 11 0 R /Count 2 /Next 12 0 R /Dest [4 0 R /Fit] >>",
                "<< /Title (Details) /Parent 9 0 R /Next 11 0 R /Dest [6 0 R /XYZ 32 200 null] >>",
                "<< /Title (Appendix) /Parent 9 0 R /Prev 10 0 R /A << /S /GoTo /D (appendix) >> >>",
                "<< /Title (Remote) /Parent 8 0 R /Prev 9 0 R /Next 13 0 R /A << /S /GoToR /F (other.pdf) /D [0 /Fit] >> >>",
                "<< /Title (Missing) /Parent 8 0 R /Prev 12 0 R /Dest (missing) >>"
            });
        }

        internal static byte[] CircularBookmarks() => Pack(new List<string> {
            "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources <<>> >>",
            "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
            "<< /Title (Cycle) /First 5 0 R /Next 5 0 R /Parent 4 0 R /Dest [3 0 R /Fit] >>"
        });

        internal static byte[] Form()
        {
            var stream = "1 0 0 rg 0 0 90 50 re f";
            return Pack(new List<string> {
                "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources <<>> /Annots [4 0 R] >>",
                "<< /Type /Annot /Subtype /Widget /FT /Tx /T (field) /V (value) /Rect [40 40 130 90] /AP << /N 5 0 R >> /P 3 0 R /F 4 >>",
                $"<< /Type /XObject /Subtype /Form /BBox [0 0 90 50] /Resources <<>> /Length {stream.Length} >>\nstream\n{stream}\nendstream"
            });
        }

        internal static byte[] SharedShadedPages()
        {
            // Both pages inherit the same resources and share both content streams. The text
            // matrix remains active across the stream boundary and advances into the next run.
            string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 220] /Contents [8 0 R 9 0 R] >>";
            string prefix = "BT /F1 14 Tf 1 0 0 1 24 187 Tm (ORIGINAL) Tj\n";
            string suffix = "[-650 (NEXT) -180 (ENTRY)] TJ ET\n" +
                "q 30 26 210 110 re W n /Fade gs 0 0 .75 rg 5 12 262 140 re f Q\n" +
                "q 1 0 0 RG 2 w 35 30 m 250 136 l S Q\n";
            string shade = "/Gradient sh\n";
            return Pack(new List<string> {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /Resources 6 0 R >>",
                page, page,
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
                "<< /Font << /F1 5 0 R >> /ExtGState << /Fade 7 0 R >> >>",
                "<< /Type /ExtGState /SMask << /S /Luminosity /G 10 0 R >> >>",
                $"<< /Length {prefix.Length} >>\nstream\n{prefix}endstream",
                $"<< /Length {suffix.Length} >>\nstream\n{suffix}endstream",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 300 220] /Group << /S /Transparency /CS /DeviceGray >> " +
                    $"/Resources << /Shading << /Gradient 11 0 R >> >> /Length {shade.Length} >>\nstream\n{shade}endstream",
                "<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [30 0 240 0] /Extend [true true] " +
                    "/Function << /FunctionType 2 /Domain [0 1] /C0 [.15] /C1 [.8] /N 1 >> >>"
            });
        }

        private static byte[] Pack(List<string> objects)
        {
            var pdf = new StringBuilder("%PDF-1.7\n");
            var offsets = new List<int>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(pdf.Length);
                pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            int xref = pdf.Length;
            pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
            foreach (int offset in offsets) pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return Encoding.ASCII.GetBytes(pdf.ToString());
        }
    }
}
