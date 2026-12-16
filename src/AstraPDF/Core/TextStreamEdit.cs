using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using static AstraPDF.Core.Native;

namespace AstraPDF.Core
{
    internal sealed partial class PdfPage
    {
        public void ReplaceText(TextTarget target, string value, bool fitWidth)
        {
            if (!file.CanEdit) throw new InvalidOperationException(Lang.T("This PDF restricts text editing.", "此 PDF 的权限限制了文字编辑。"));
            if (value.Any(char.IsControl)) throw new ArgumentException(Lang.T("Edit one line of text at a time.", "每次编辑一段单行文字。"));
            IntPtr obj = FPDFPage_GetObject(Handle, target.Index);
            if (obj == IntPtr.Zero || FPDFPageObj_GetType(obj) != 1 || ObjectText(obj) != target.Text)
                throw new InvalidOperationException(Lang.T("The text position has changed. Select the text again.", "文字位置已变化，请重新选择。"));
            if (value == target.Text) return;
            string tag = "Astra" + Guid.NewGuid().ToString("N");
            using (var source = new PdfStreams(file.NativeBytes(), file.Password))
            using (var probe = new PdfStreams())
            {
                uint page = source.Page(physicalIndex);
                probe.CopyPage(source, page);
                uint probePage = probe.Page(0);
                string contents = source.Contents(page);
                var operations = PdfInstruction.Read(contents);

                // Transport a unique operator ID into PDFium via marked content. Text inside form
                // XObjects, empty TJ strings and missing fonts make ordinal-only matching unreliable.
                var marked = new StringBuilder(contents.Length);
                int copied = 0;
                for (int i = 0; i < operations.Count; i++)
                {
                    var op = operations[i];
                    if (!op.ShowsText) continue;
                    marked.Append(contents, copied, op.Start - copied).Append(" /").Append(tag).Append(i)
                        .Append(" BMC ").Append(contents, op.Start, op.End - op.Start).Append(" EMC ");
                    copied = op.End;
                }
                marked.Append(contents, copied, contents.Length - copied);
                probe.SetContents(probePage, marked.ToString());

                int index;
                double ratio = 1;
                bool embedded = false;
                byte[] generated = null;
                string encodedMark = tag + "Encoded";
                using (var encodingFile = new PdfFile(probe.Write(), null))
                using (var encodingPage = encodingFile.OpenPage(0))
                {
                    var markedObject = FPDFPage_GetObject(encodingPage.Handle, target.Index);
                    string label = MarkNames(markedObject).FirstOrDefault(n => n.StartsWith(tag, StringComparison.Ordinal));
                    if (label == null || !int.TryParse(label.Substring(tag.Length), out index) ||
                        index < 0 || index >= operations.Count || encodingPage.ObjectText(markedObject) != target.Text ||
                        FPDFPageObj_GetMatrix(obj, out var expectedMatrix) == 0 ||
                        FPDFPageObj_GetMatrix(markedObject, out var actualMatrix) == 0 || !actualMatrix.Equals(expectedMatrix))
                        throw PdfInstruction.BadStream();
                    if (value.Length > 0)
                    {
                        encodingPage.EncodeReplacement(target, value, fitWidth, encodedMark, out embedded, out ratio);
                        generated = encodingFile.Serialize();
                    }
                }

                var original = operations[index];
                string replaced = RewriteShow(probe, probePage, source, page, operations, index,
                    generated, encodedMark, embedded, ratio, tag);

                // Consecutive show operators can share a text cursor, even across content streams.
                // Measure the before/after cursor and restore its advance in the original font units.
                if (CursorUsedAgain(operations, index))
                {
                    var strings = original.Operator == "TJ" ? PdfInstruction.ArrayItems(original.Arguments.Last()) :
                        new List<string> { original.Arguments.Last() };
                    string sample = strings.First(s => (s.StartsWith("(") || s.StartsWith("<")) && s != "()" && s != "<>");
                    string marker = tag + "Cursor";
                    string suffix = " /" + marker + " BMC " + sample + " Tj EMC ";
                    Point Position(string operation)
                    {
                        probe.SetContents(probePage, original.Splice(contents, operation + suffix));
                        using (var doc = new PdfFile(probe.Write(), null))
                        using (var p = doc.OpenPage(0))
                        {
                            for (int i = 0; i < FPDFPage_CountObjects(p.Handle); i++)
                            {
                                var item = FPDFPage_GetObject(p.Handle, i);
                                if (MarkNames(item).Contains(marker) && FPDFPageObj_GetMatrix(item, out var matrix) != 0)
                                    return new Point(matrix.E, matrix.F);
                            }
                        }
                        throw PdfInstruction.BadStream();
                    }
                    var before = Position(contents.Substring(original.Start, original.End - original.Start));
                    var after = Position(replaced);
                    var delta = before - after;
                    if (delta.Length > 0.00005)
                    {
                        var axis = Position(replaced + " [<> -1000] TJ") - after;
                        if (axis.LengthSquared < 0.00000001) throw PdfInstruction.BadStream();
                        double ems = Vector.Multiply(delta, axis) / axis.LengthSquared;
                        if ((delta - ems * axis).Length > 0.002) throw PdfInstruction.BadStream();
                        replaced += " [<> " + PdfInstruction.Number(-1000 * ems) + "] TJ";
                    }
                }

                if (value.Length > 0)
                {
                    // Verify the actual font, marked-content context and searchable glyphs using the
                    // replacement in situ, before committing any document bytes.
                    string testMark = tag + "Check";
                    probe.SetContents(probePage, original.Splice(contents, "/" + testMark + " BMC " + replaced + " EMC"));
                    using (var check = new PdfFile(probe.Write(), null))
                    using (var p = check.OpenPage(0))
                    {
                        var item = FPDFPage_GetObject(p.Handle, target.Index);
                        if (!MarkNames(item).Contains(testMark) || p.ObjectText(item) != value)
                            throw PdfInstruction.BadStream();
                    }
                }
                source.SetContents(page, original.Splice(contents, replaced));
                file.UseEditedBytes(source.Write());
                ResetText();
                FPDF_ClosePage(Handle);
                Handle = Require(FPDF_LoadPage(file.Handle, physicalIndex), Lang.T("Could not open the edited page.", "无法打开编辑后的页面。"));
            }
        }

        private static IEnumerable<string> MarkNames(IntPtr obj)
        {
            if (obj == IntPtr.Zero) yield break;
            for (uint i = 0; i < FPDFPageObj_CountMarks(obj); i++)
            {
                var mark = FPDFPageObj_GetMark(obj, i);
                if (FPDFPageObjMark_GetName(mark, null, 0, out var size) == 0 || size < 2) continue;
                var bytes = new byte[size];
                if (FPDFPageObjMark_GetName(mark, bytes, size, out size) != 0)
                    yield return Encoding.Unicode.GetString(bytes, 0, (int)size - 2);
            }
        }

        private static bool CursorUsedAgain(List<PdfInstruction> operations, int index)
        {
            for (int i = index + 1; i < operations.Count; i++)
            {
                switch (operations[i].Operator)
                {
                    case "Tj": case "TJ": return true;
                    case "Td": case "TD": case "Tm": case "T*": case "ET": case "BT": case "'": case "\"": return false;
                }
            }
            return false;
        }

        private sealed class FontState
        {
            internal string Name, Size, GraphicsState;
            internal double Scale = 100;
            internal FontState Copy() => (FontState)MemberwiseClone();
        }

        private static string RewriteShow(PdfStreams probe, uint probePage, PdfStreams source, uint page,
            List<PdfInstruction> ops, int index, byte[] generated, string encodedMark, bool embedded, double ratio, string tag)
        {
            var text = ops[index];
            var output = new StringBuilder();
            if (text.Operator == "\"") output.Append(text.Arguments[0]).Append(" Tw ").Append(text.Arguments[1]).Append(" Tc ");
            if (text.Operator == "'" || text.Operator == "\"") output.Append("T* ");
            if (generated == null) return output.ToString();

            // Preserve TJ's displacement before its first glyph independently of the new font.
            if (text.Operator == "TJ")
            {
                double leading = 0;
                foreach (string item in PdfInstruction.ArrayItems(text.Arguments.Last()))
                {
                    if (item == "()" || item == "<>") continue;
                    if (item.StartsWith("(") || item.StartsWith("<")) break;
                    leading += PdfInstruction.ParseNumber(item);
                }
                if (leading != 0) output.Append("[<> ").Append(PdfInstruction.Number(leading)).Append("] TJ ");
            }
            var state = new FontState();
            var saved = new Stack<FontState>();
            for (int i = 0; i < index; i++)
            {
                var op = ops[i];
                switch (op.Operator)
                {
                    case "q": saved.Push(state.Copy()); break;
                    case "Q": if (saved.Count > 0) state = saved.Pop(); break;
                    case "Tf": state.Name = op.Arguments[0]; state.Size = op.Arguments[1]; state.GraphicsState = null; break;
                    case "gs":
                        if (embedded && source.GraphicsFont(page, op.Arguments[0], out double fontSize))
                        {
                            state.GraphicsState = op.Arguments[0];
                            state.Name = "/" + tag + "Previous";
                            state.Size = PdfInstruction.Number(fontSize);
                        }
                        break;
                    case "Tz": state.Scale = PdfInstruction.ParseNumber(op.Arguments[0]); break;
                }
            }

            using (var helper = new PdfStreams(generated))
            {
                uint samplePage = helper.Page(0);
                string encoded = helper.Contents(samplePage);
                string font = null;
                bool inside = false;
                foreach (var op in PdfInstruction.Read(encoded))
                {
                    if ((op.Operator == "BMC" || op.Operator == "BDC") && op.Arguments[0] == "/" + encodedMark) inside = true;
                    if (!inside) continue;
                    if (op.Operator == "Tf") font = op.Arguments[0];
                    if (!op.ShowsText) continue;
                    string alias = "/" + tag;
                    if (embedded)
                    {
                        if (state.Name == null || font == null) throw PdfInstruction.BadStream();
                        if (state.GraphicsState != null)
                        {
                            source.GraphicsFont(page, state.GraphicsState, out _, state.Name);
                            probe.GraphicsFont(probePage, state.GraphicsState, out _, state.Name);
                        }
                        probe.AddFont(probePage, alias, helper, samplePage, font);
                        source.AddFont(page, alias, helper, samplePage, font);
                        output.Append(alias).Append(' ').Append(state.Size).Append(" Tf ");
                    }
                    if (ratio < 1) output.Append(PdfInstruction.Number(state.Scale * ratio)).Append(" Tz ");
                    output.Append(encoded, op.Start, op.End - op.Start);
                    if (ratio < 1) output.Append(' ').Append(PdfInstruction.Number(state.Scale)).Append(" Tz");
                    if (embedded) output.Append(' ').Append(state.Name).Append(' ').Append(state.Size).Append(" Tf");
                    return output.ToString();
                }
            }
            throw PdfInstruction.BadStream();
        }
    }
}
