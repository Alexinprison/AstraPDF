using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed partial class PdfPage
    {
        // PDFium's generator is used only on a disposable single-page copy to obtain font-encoded
        // replacement glyphs. The original page's drawing operators never pass through that generator.
        private void EncodeReplacement(TextTarget target, string value, bool fitWidth, string mark,
            out bool embedded, out double ratio)
        {
            IntPtr obj = FPDFPage_GetObject(Handle, target.Index);
            if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != 1 || ObjectText(obj) != target.Text)
                throw PdfInstruction.BadStream();
            file.MarkNativeEdit();
            double originalWidth = BaselineWidth(obj);
            ResetText();
            Require(FPDFText_SetText(obj, value), Lang.T("Could not set the text.", "无法设置文字。"));
            embedded = ObjectText(obj) != value;
            if (embedded)
            {
                ResetText();
                obj = ReplaceWithEmbeddedFont(obj, target.Index, target.Font, value);
                ResetText();
                if (ObjectText(obj) != value)
                    throw new InvalidOperationException(Lang.T("The current font cannot represent all these characters.", "当前字体无法完整保存这些字符。"));
            }
            double width = BaselineWidth(obj);
            ratio = fitWidth && originalWidth > 0 && width > originalWidth ? originalWidth / width : 1;
            Require(FPDFPageObj_AddMark(obj, mark), Lang.T("Could not identify the encoded text.", "无法识别编码后的文字。"));
            ResetText();
            Require(FPDFPage_GenerateContent(Handle), Lang.T("Could not encode the replacement text.", "无法对替换文字进行编码。"));
        }

        private void RemoveObject(IntPtr obj)
        {
            Require(FPDFPage_RemoveObject(Handle, obj), Lang.T("Could not remove the original text.", "无法移除原文字。"));
            FPDFPageObj_Destroy(obj); // Ownership passes to the caller on removal.
        }

        private static double BaselineWidth(IntPtr obj)
        {
            if (FPDFPageObj_GetRotatedBounds(obj, out var q) == 0) return 0;
            return new Vector(q.X2 - q.X1, q.Y2 - q.Y1).Length;
        }

        private IntPtr ReplaceWithEmbeddedFont(IntPtr original, int index, string originalFont, string value)
        {
            byte[] bytes = SubsetFont(originalFont, value);
            IntPtr font = Require(FPDFText_LoadFont(file.Handle, bytes, (uint)bytes.Length, 2, 1), Lang.T("Could not embed the replacement font.", "无法嵌入替代字体。"));
            IntPtr replacement = IntPtr.Zero;
            try
            {
                Require(FPDFTextObj_GetFontSize(original, out var size), Lang.T("Could not read the font size.", "无法读取字号。"));
                replacement = Require(FPDFPageObj_CreateTextObj(file.Handle, font, size), Lang.T("Could not create the text object.", "无法创建文字对象。"));
                Require(FPDFText_SetText(replacement, value), Lang.T("Could not encode the text in this font.", "字体编码失败。"));
                Require(FPDFPageObj_GetMatrix(original, out var matrix), Lang.T("Could not read the text position.", "无法读取文字位置。"));
                Require(FPDFPageObj_SetMatrix(replacement, ref matrix), Lang.T("Could not restore the text position.", "无法恢复文字位置。"));
                if (FPDFPageObj_GetFillColor(original, out var r, out var g, out var b, out var a) != 0)
                    Require(FPDFPageObj_SetFillColor(replacement, r, g, b, a), Lang.T("Could not set the text color.", "无法设置文字颜色。"));
                if (FPDFPageObj_GetStrokeColor(original, out r, out g, out b, out a) != 0)
                    FPDFPageObj_SetStrokeColor(replacement, r, g, b, a);
                if (FPDFPageObj_GetStrokeWidth(original, out var stroke) != 0)
                    FPDFPageObj_SetStrokeWidth(replacement, stroke);
                FPDFTextObj_SetTextRenderMode(replacement, FPDFTextObj_GetTextRenderMode(original));
                RemoveObject(original);
                Require(FPDFPage_InsertObjectAtIndex(Handle, replacement, (UIntPtr)index), Lang.T("Could not insert the text object.", "无法插入文字对象。"));
                IntPtr inserted = replacement;
                replacement = IntPtr.Zero;
                return inserted;
            }
            finally
            {
                if (replacement != IntPtr.Zero) FPDFPageObj_Destroy(replacement);
                FPDFFont_Close(font);
            }
        }

        private static byte[] SubsetFont(string original, string value)
        {
            string[] candidates = {original, "Segoe UI", "Microsoft YaHei", "DengXian", "SimSun", "Arial", "Segoe UI Symbol"};
            var style = original.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0 ? FontStyles.Italic : FontStyles.Normal;
            var weight = original.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0 ? FontWeights.Bold : FontWeights.Normal;
            foreach (string name in candidates.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
            {
                var typeface = new Typeface(new FontFamily(name), style, weight, FontStretches.Normal);
                if (!typeface.TryGetGlyphTypeface(out var face)) continue;
                int rights = (int)face.EmbeddingRights;
                if ((rights & 0x0202) != 0) continue;
                var glyphs = new HashSet<ushort> { 0 };
                bool complete = true;
                for (int i = 0; i < value.Length; i++)
                {
                    int code = char.ConvertToUtf32(value, i);
                    if (code > 0xffff) i++;
                    if (!face.CharacterToGlyphMap.TryGetValue(code, out var glyph) || glyph == 0) { complete = false; break; }
                    glyphs.Add(glyph);
                }
                if (!complete) continue;
                if ((rights & 0x0100) == 0) return face.ComputeSubset(glyphs);
                if (face.FontUri.IsFile && Path.GetExtension(face.FontUri.LocalPath).Equals(".ttf", StringComparison.OrdinalIgnoreCase))
                    return File.ReadAllBytes(face.FontUri.LocalPath);
            }
            throw new InvalidOperationException(Lang.T("No installed font can be embedded with all the characters in this text.", "已安装的字体中找不到能完整嵌入这段文字的字体。"));
        }
    }
}
