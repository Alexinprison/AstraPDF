using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace AstraPDF.Core
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PdfBox
    {
        public float Left, Top, Right, Bottom;
        public PdfBox(double left, double top, double right, double bottom)
        {
            Left = (float)Math.Min(left, right);
            Right = (float)Math.Max(left, right);
            Top = (float)Math.Max(top, bottom);
            Bottom = (float)Math.Min(top, bottom);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdfQuad { public float X1, Y1, X2, Y2, X3, Y3, X4, Y4; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdfMatrix { public float A, B, C, D, E, F; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdfPoint
    {
        public float X, Y;
        public PdfPoint(Point p) { X = (float)p.X; Y = (float)p.Y; }
    }

    // PDFium's public C ABI. On Windows unsigned long is 32 bits, size_t is pointer-sized.
    internal static class Native
    {
        private const string Dll = "pdfium.dll";
        [DllImport(Dll)] internal static extern void FPDF_InitLibrary();
        [DllImport(Dll)] internal static extern void FPDF_DestroyLibrary();
        [DllImport(Dll)] internal static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, UIntPtr size, byte[] password);
        [DllImport(Dll)] internal static extern uint FPDF_GetLastError();
        [DllImport(Dll)] internal static extern uint FPDF_GetDocPermissions(IntPtr doc);
        [DllImport(Dll)] internal static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);
        [DllImport(Dll)] internal static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Dll)] internal static extern IntPtr FPDF_CreateNewDocument();
        [DllImport(Dll)] internal static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Dll)] internal static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc, IntPtr parent);
        [DllImport(Dll)] internal static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc, IntPtr bookmark);
        [DllImport(Dll)] internal static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, [Out] byte[] buffer, uint length);
        [DllImport(Dll)] internal static extern int FPDFBookmark_GetCount(IntPtr bookmark);
        [DllImport(Dll)] internal static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
        [DllImport(Dll)] internal static extern uint FPDFAction_GetType(IntPtr action);
        [DllImport(Dll)] internal static extern uint FPDFAction_GetURIPath(IntPtr doc, IntPtr action, [Out] byte[] buffer, uint length);
        [DllImport(Dll)] internal static extern IntPtr FPDFAnnot_GetLink(IntPtr annot);
        [DllImport(Dll)] internal static extern IntPtr FPDFLink_GetDest(IntPtr doc, IntPtr link);
        [DllImport(Dll)] internal static extern IntPtr FPDFLink_GetAction(IntPtr link);
        [DllImport(Dll)] internal static extern int FPDFLink_CountQuadPoints(IntPtr link);
        [DllImport(Dll)] internal static extern int FPDFLink_GetQuadPoints(IntPtr link, int index, out PdfQuad quad);
        [DllImport(Dll)] internal static extern IntPtr FPDFLink_LoadWebLinks(IntPtr text);
        [DllImport(Dll)] internal static extern void FPDFLink_CloseWebLinks(IntPtr links);
        [DllImport(Dll)] internal static extern int FPDFLink_CountWebLinks(IntPtr links);
        [DllImport(Dll)] internal static extern int FPDFLink_GetURL(IntPtr links, int index, [Out] byte[] buffer, int length);
        [DllImport(Dll)] internal static extern int FPDFLink_CountRects(IntPtr links, int index);
        [DllImport(Dll)] internal static extern int FPDFLink_GetRect(IntPtr links, int index, int rect, out double left, out double top,
            out double right, out double bottom);
        [DllImport(Dll)] internal static extern IntPtr FPDFBookmark_GetDest(IntPtr doc, IntPtr bookmark);
        [DllImport(Dll)] internal static extern int FPDFDest_GetDestPageIndex(IntPtr doc, IntPtr dest);
        [DllImport(Dll)] internal static extern uint FPDFDest_GetView(IntPtr dest, out uint count, [Out] float[] parameters);
        [DllImport(Dll)] internal static extern int FPDFDest_GetLocationInPage(IntPtr dest, out int hasX, out int hasY, out int hasZoom,
            out float x, out float y, out float zoom);
        [DllImport(Dll)] internal static extern int FPDF_GetPageSizeByIndex(IntPtr doc, int index, out double width, out double height);
        [DllImport(Dll)] internal static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Dll)] internal static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll)] internal static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Dll)] internal static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Dll)] internal static extern int FPDF_SaveAsCopy(IntPtr doc, ref FileWriter writer, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int WriteBlock(IntPtr writer, IntPtr data, uint size);
        [StructLayout(LayoutKind.Sequential)]
        internal struct FileWriter { public int Version; public WriteBlock Write; }

        [DllImport(Dll)] internal static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr data, int stride);
        [DllImport(Dll)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Dll)] internal static extern int FPDFBitmap_FillRect(IntPtr bitmap, int x, int y, int w, int h, uint color);
        [DllImport(Dll)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
        [DllImport(Dll)] internal static extern int FPDF_DeviceToPage(IntPtr page, int x, int y, int w, int h, int rotate, int dx, int dy, out double px, out double py);
        [DllImport(Dll)] internal static extern int FPDF_PageToDevice(IntPtr page, int x, int y, int w, int h, int rotate, double px, double py, out int dx, out int dy);

        [StructLayout(LayoutKind.Sequential)]
        internal struct FormInfo
        {
            public int Version;
            // Version 1 callbacks from fpdf_formfill.h. Static appearance rendering needs no host callbacks.
            public IntPtr Release, Invalidate, OutputSelectedRect, SetCursor, SetTimer, KillTimer, GetLocalTime, OnChange,
                GetPage, GetCurrentPage, GetRotation, ExecuteNamedAction, SetTextFieldFocus, DoUriAction, DoGoToAction, JsPlatform;
        }
        [DllImport(Dll)] internal static extern int FPDF_GetFormType(IntPtr doc);
        [DllImport(Dll)] internal static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr doc, IntPtr info);
        [DllImport(Dll)] internal static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
        [DllImport(Dll)] internal static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr form);
        [DllImport(Dll)] internal static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
        [DllImport(Dll)] internal static extern void FPDF_FFLDraw(IntPtr form, IntPtr bitmap, IntPtr page, int x, int y, int w, int h, int rotate, int flags);

        [DllImport(Dll)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll)] internal static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Dll)] internal static extern int FPDFText_GetCharIndexAtPos(IntPtr text, double x, double y, double xtol, double ytol);
        [DllImport(Dll)] internal static extern int FPDFText_CountRects(IntPtr text, int start, int count);
        [DllImport(Dll)] internal static extern int FPDFText_GetRect(IntPtr text, int index, out double left, out double top, out double right, out double bottom);
        [DllImport(Dll)] internal static extern int FPDFText_GetText(IntPtr text, int start, int count, [Out] ushort[] buffer);
        [DllImport(Dll)] internal static extern IntPtr FPDFText_GetTextObject(IntPtr text, int charIndex);
        [DllImport(Dll)] internal static extern IntPtr FPDFText_FindStart(IntPtr text, [MarshalAs(UnmanagedType.LPWStr)] string query, uint flags, int start);
        [DllImport(Dll)] internal static extern int FPDFText_FindNext(IntPtr search);
        [DllImport(Dll)] internal static extern int FPDFText_GetSchResultIndex(IntPtr search);
        [DllImport(Dll)] internal static extern int FPDFText_GetSchCount(IntPtr search);
        [DllImport(Dll)] internal static extern void FPDFText_FindClose(IntPtr search);

        [DllImport(Dll)] internal static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll)] internal static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Dll)] internal static extern int FPDFPageObj_CountMarks(IntPtr obj);
        [DllImport(Dll)] internal static extern IntPtr FPDFPageObj_GetMark(IntPtr obj, uint index);
        [DllImport(Dll)] internal static extern IntPtr FPDFPageObj_AddMark(IntPtr obj, string name);
        [DllImport(Dll)] internal static extern int FPDFPageObjMark_GetName(IntPtr mark, [Out] byte[] buffer, uint length, out uint size);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetRotatedBounds(IntPtr obj, out PdfQuad bounds);
        [DllImport(Dll)] internal static extern int FPDFText_CountChars(IntPtr text);
        [DllImport(Dll)] internal static extern int FPDFText_IsGenerated(IntPtr text, int index);
        [DllImport(Dll)] internal static extern uint FPDFText_GetUnicode(IntPtr text, int index);
        [DllImport(Dll)] internal static extern int FPDFText_SetText(IntPtr obj, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [DllImport(Dll)] internal static extern IntPtr FPDFTextObj_GetFont(IntPtr obj);
        [DllImport(Dll)] internal static extern UIntPtr FPDFFont_GetBaseFontName(IntPtr font, [Out] byte[] buffer, UIntPtr length);
        [DllImport(Dll)] internal static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);
        [DllImport(Dll)] internal static extern int FPDFTextObj_GetTextRenderMode(IntPtr obj);
        [DllImport(Dll)] internal static extern int FPDFTextObj_SetTextRenderMode(IntPtr obj, int mode);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetMatrix(IntPtr obj, out PdfMatrix matrix);
        [DllImport(Dll)] internal static extern int FPDFPageObj_SetMatrix(IntPtr obj, ref PdfMatrix matrix);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] internal static extern int FPDFPageObj_SetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetStrokeColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] internal static extern int FPDFPageObj_SetStrokeColor(IntPtr obj, uint r, uint g, uint b, uint a);
        [DllImport(Dll)] internal static extern int FPDFPageObj_GetStrokeWidth(IntPtr obj, out float width);
        [DllImport(Dll)] internal static extern int FPDFPageObj_SetStrokeWidth(IntPtr obj, float width);
        [DllImport(Dll)] internal static extern IntPtr FPDFText_LoadFont(IntPtr doc, byte[] data, uint size, int fontType, int cid);
        [DllImport(Dll)] internal static extern void FPDFFont_Close(IntPtr font);
        [DllImport(Dll)] internal static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr doc, IntPtr font, float size);
        [DllImport(Dll)] internal static extern int FPDFPage_InsertObjectAtIndex(IntPtr page, IntPtr obj, UIntPtr index);
        [DllImport(Dll)] internal static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
        [DllImport(Dll)] internal static extern void FPDFPageObj_Destroy(IntPtr obj);
        [DllImport(Dll)] internal static extern int FPDFPage_GenerateContent(IntPtr page);

        [DllImport(Dll)] internal static extern void FPDFPage_Delete(IntPtr doc, int index);
        [DllImport(Dll)] internal static extern int FPDF_MovePages(IntPtr doc, int[] pages, uint length, int destination);
        [DllImport(Dll)] internal static extern int FPDF_ImportPagesByIndex(IntPtr destination, IntPtr source, int[] pages, uint count, int index);
        [DllImport(Dll)] internal static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(Dll)] internal static extern void FPDFPage_SetRotation(IntPtr page, int rotation);

        [DllImport(Dll)] internal static extern int FPDFPage_GetAnnotCount(IntPtr page);
        [DllImport(Dll)] internal static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
        [DllImport(Dll)] internal static extern int FPDFAnnot_GetSubtype(IntPtr annot);
        [DllImport(Dll)] internal static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int subtype);
        [DllImport(Dll)] internal static extern void FPDFPage_CloseAnnot(IntPtr annot);
        [DllImport(Dll)] internal static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetRect(IntPtr annot, ref PdfBox box);
        [DllImport(Dll)] internal static extern int FPDFAnnot_GetRect(IntPtr annot, out PdfBox box);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetColor(IntPtr annot, int kind, uint r, uint g, uint b, uint a);
        [DllImport(Dll)] internal static extern int FPDFAnnot_AppendAttachmentPoints(IntPtr annot, ref PdfQuad quad);
        [DllImport(Dll)] internal static extern int FPDFAnnot_AddInkStroke(IntPtr annot, PdfPoint[] points, UIntPtr count);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetBorder(IntPtr annot, float rx, float ry, float width);
        [DllImport(Dll)] internal static extern int FPDFAnnot_GetBorder(IntPtr annot, out float rx, out float ry, out float width);
        [DllImport(Dll)] internal static extern uint FPDFAnnot_GetInkListCount(IntPtr annot);
        [DllImport(Dll)] internal static extern uint FPDFAnnot_GetInkListPath(IntPtr annot, uint index, [Out] PdfPoint[] points, uint length);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetAP(IntPtr annot, int mode, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetFlags(IntPtr annot, int flags);
        [DllImport(Dll)] internal static extern int FPDFAnnot_GetFlags(IntPtr annot);
        [DllImport(Dll)] internal static extern int FPDFAnnot_SetStringValue(IntPtr annot, string key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [DllImport(Dll)] internal static extern uint FPDFAnnot_GetStringValue(IntPtr annot, string key, [Out] byte[] buffer, uint length);

        internal static void Require(int result, string message)
        {
            if (result == 0) throw new InvalidOperationException(message);
        }
        internal static IntPtr Require(IntPtr result, string message)
        {
            if (result == IntPtr.Zero) throw new InvalidOperationException(message);
            return result;
        }
    }
}
