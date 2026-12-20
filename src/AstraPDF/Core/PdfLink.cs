using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    // Hit areas use the same normalized, rotated and cropped surface as the renderer.
    // No native page, annotation or action handle is retained by the viewer.
    internal sealed class PdfLink
    {
        internal Rect Bounds { get; }
        internal PdfDestination Destination { get; }
        internal Uri Address { get; }
        internal bool Unsupported { get; }

        internal PdfLink(Rect bounds, PdfDestination destination, Uri address, bool unsupported)
        {
            Bounds = bounds;
            Destination = destination;
            Address = address;
            Unsupported = unsupported;
        }

        internal static Uri WebAddress(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 || value.Contains("\\")) return null;
            foreach (char c in value)
                if (char.IsControl(c) || (c >= '\u202a' && c <= '\u202e') || (c >= '\u2066' && c <= '\u2069')) return null;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                uri.Host.Length == 0 || uri.UserInfo.Length != 0) return null;
            return uri;
        }
    }

    internal sealed partial class PdfPage
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal List<PdfLink> ReadLinks()
        {
            var items = new List<PdfLink>();
            int pages = FPDF_GetPageCount(file.Handle);
            // Later annotations are on top. Explicit actions also take priority over
            // a printed URL in the same place, even when the action is unsupported.
            for (int i = FPDFPage_GetAnnotCount(Handle) - 1; i >= 0; i--)
            {
                IntPtr annot = FPDFPage_GetAnnot(Handle, i);
                if (annot == IntPtr.Zero) continue;
                try
                {
                    const int linkType = 2, invisible = 1, hidden = 2, noView = 32;
                    if (FPDFAnnot_GetSubtype(annot) != linkType ||
                        (FPDFAnnot_GetFlags(annot) & (invisible | hidden | noView)) != 0 ||
                        FPDFAnnot_GetRect(annot, out var box) == 0) continue;
                    IntPtr link = FPDFAnnot_GetLink(annot);
                    if (link == IntPtr.Zero) continue;
                    Rect area = new Rect(ToView(box.Left, box.Top), ToView(box.Right, box.Bottom));
                    IntPtr action = FPDFLink_GetAction(link);
                    const uint uriAction = 3;
                    uint type = action == IntPtr.Zero ? PdfDestination.GoTo : FPDFAction_GetType(action);
                    PdfDestination destination = type == PdfDestination.GoTo
                        ? PdfDestination.Read(file.Handle, FPDFLink_GetDest(file.Handle, link), pages) : null;
                    Uri address = type == uriAction ? ReadUri(action) : null;
                    bool blocked = type != PdfDestination.GoTo && address == null;

                    // Links spanning several lines can have gaps inside their outer rectangle.
                    int before = items.Count;
                    int quads = FPDFLink_CountQuadPoints(link);
                    for (int j = 0; j < quads; j++)
                    {
                        if (FPDFLink_GetQuadPoints(link, j, out var quad) == 0) continue;
                        var bounds = new Rect(ToView(quad.X1, quad.Y1), ToView(quad.X2, quad.Y2));
                        bounds.Union(ToView(quad.X3, quad.Y3));
                        bounds.Union(ToView(quad.X4, quad.Y4));
                        bounds.Intersect(area);
                        if (bounds.Width > 0 && bounds.Height > 0)
                            items.Add(new PdfLink(bounds, destination, address, blocked));
                    }
                    if (before == items.Count && area.Width > 0 && area.Height > 0)
                        items.Add(new PdfLink(area, destination, address, blocked));
                }
                finally { FPDFPage_CloseAnnot(annot); }
            }
            if (file.CanCopy) ReadWebLinks(items);
            return items;
        }

        private Uri ReadUri(IntPtr action)
        {
            uint length = FPDFAction_GetURIPath(file.Handle, action, null, 0);
            if (length <= 1 || length > 32769) return null;
            var buffer = new byte[length];
            if (FPDFAction_GetURIPath(file.Handle, action, buffer, length) != length) return null;
            try { return PdfLink.WebAddress(StrictUtf8.GetString(buffer, 0, buffer.Length - 1)); }
            catch (DecoderFallbackException) { return null; }
        }

        private void ReadWebLinks(List<PdfLink> items)
        {
            // Plain URLs need a text layer. Failure to read one must not hide PDF annotations.
            if (text == IntPtr.Zero) text = FPDFText_LoadPage(Handle);
            if (text == IntPtr.Zero) return;
            var links = FPDFLink_LoadWebLinks(text);
            if (links == IntPtr.Zero) return;
            try
            {
                int count = FPDFLink_CountWebLinks(links);
                for (int i = 0; i < count; i++)
                {
                    int length = FPDFLink_GetURL(links, i, null, 0); // UTF-16 code units, including the terminator
                    if (length <= 1 || length > 8193) continue;
                    var buffer = new byte[length * 2];
                    if (FPDFLink_GetURL(links, i, buffer, length) != length) continue;
                    Uri address = PdfLink.WebAddress(Encoding.Unicode.GetString(buffer, 0, buffer.Length - 2));
                    if (address == null) continue;
                    int rects = FPDFLink_CountRects(links, i);
                    for (int j = 0; j < rects; j++)
                    {
                        if (FPDFLink_GetRect(links, i, j, out var left, out var top, out var right, out var bottom) == 0) continue;
                        var area = new Rect(ToView(left, top), ToView(right, bottom));
                        if (area.Width > 0 && area.Height > 0) items.Add(new PdfLink(area, null, address, false));
                    }
                }
            }
            finally { FPDFLink_CloseWebLinks(links); }
        }
    }
}
