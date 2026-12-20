using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    // Only managed values survive the traversal. Undo and edits can close the native document.
    internal sealed class PdfBookmark : INotifyPropertyChanged
    {
        public string Title { get; private set; }
        public List<PdfBookmark> Children { get; } = new List<PdfBookmark>();
        public bool Expanded { get; set; }
        public int? PageNumber { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;
        internal PdfDestination Destination { get; private set; }

        internal static List<PdfBookmark> Read(PdfFile file)
        {
            var roots = new List<PdfBookmark>();
            var seen = new HashSet<IntPtr>();
            int pageCount = FPDF_GetPageCount(file.Handle);

            bool ReadChildren(IntPtr parent, List<PdfBookmark> items, int depth)
            {
                // A damaged outline can contain cycles, shared nodes or extreme nesting.
                bool hasTarget = false;
                if (depth >= 64) return false;
                for (var node = FPDFBookmark_GetFirstChild(file.Handle, parent);
                     node != IntPtr.Zero && seen.Count < 50000 && seen.Add(node);
                     node = FPDFBookmark_GetNextSibling(file.Handle, node))
                {
                    var item = new PdfBookmark { Title = ReadTitle(node) };
                    items.Add(item);
                    item.ReadDestination(file, node, pageCount);
                    bool reachableChild = ReadChildren(node, item.Children, depth + 1);
                    item.Expanded = reachableChild && FPDFBookmark_GetCount(node) > 0;
                    hasTarget |= reachableChild || item.PageNumber.HasValue;
                }
                return hasTarget;
            }

            ReadChildren(IntPtr.Zero, roots, 0);
            return roots;
        }

        private static string ReadTitle(IntPtr node)
        {
            uint length = FPDFBookmark_GetTitle(node, null, 0);
            if (length <= 2 || length > 65536) return "…";
            var bytes = new byte[length];
            if (FPDFBookmark_GetTitle(node, bytes, length) != length) return "…";
            string text = Encoding.Unicode.GetString(bytes, 0, bytes.Length - 2).Replace('\0', ' ').Trim();
            return text.Length > 0 ? text : "…";
        }

        private void ReadDestination(PdfFile file, IntPtr node, int pageCount)
        {
            // GetDest resolves named destinations as well as local GoTo actions. A remote
            // GoTo can contain a page number too, but it belongs to a different document.
            IntPtr action = FPDFBookmark_GetAction(node);
            if (action != IntPtr.Zero && FPDFAction_GetType(action) != PdfDestination.GoTo) return;
            Destination = PdfDestination.Read(file.Handle, FPDFBookmark_GetDest(file.Handle, node), pageCount);
            PageNumber = Destination?.VisibleNumber(file.VisiblePages);
        }

        internal void UpdatePageNumbers(int[] visible)
        {
            int? number = Destination?.VisibleNumber(visible);
            if (number != PageNumber)
            {
                PageNumber = number;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageNumber)));
            }
            foreach (var child in Children) child.UpdatePageNumbers(visible);
        }
    }
}
