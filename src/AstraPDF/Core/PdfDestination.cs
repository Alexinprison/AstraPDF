using System;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    // Native destinations belong to a document handle. Keep only the resolved values.
    internal sealed class PdfDestination
    {
        internal const uint GoTo = 1;
        internal int PhysicalIndex { get; }
        internal double? Left { get; private set; }
        internal double? Top { get; private set; }

        private PdfDestination(int index) { PhysicalIndex = index; }

        internal static PdfDestination Read(IntPtr document, IntPtr dest, int pageCount)
        {
            if (dest == IntPtr.Zero) return null;
            int index = FPDFDest_GetDestPageIndex(document, dest);
            if (index < 0 || index >= pageCount) return null;
            var target = new PdfDestination(index);
            if (FPDFDest_GetLocationInPage(dest, out int hasX, out int hasY, out _, out float x, out float y, out _) != 0)
            {
                if (hasX != 0) target.Left = x;
                if (hasY != 0) target.Top = y;
                return target;
            }
            var values = new float[4];
            uint view = FPDFDest_GetView(dest, out uint count, values);
            if ((view == 3 || view == 7) && count >= 1) target.Top = values[0]; // FitH / FitBH
            if ((view == 4 || view == 8) && count >= 1) target.Left = values[0]; // FitV / FitBV
            if (view == 5 && count == 4) { target.Left = values[0]; target.Top = values[3]; } // FitR
            return target;
        }

        // A deferred deletion changes only the sorted list of visible physical pages.
        internal int? VisibleNumber(int[] visible)
        {
            int index = visible == null ? PhysicalIndex : Array.BinarySearch(visible, PhysicalIndex);
            return index < 0 ? (int?)null : index + 1;
        }
    }
}
