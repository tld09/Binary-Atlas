using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed partial class MainForm
    {
        private const int EvidenceLimit = 1000;
        private static readonly HashSet<string> SearchStopWords = new HashSet<string>(
            "a an and are at can could do does find for from how i in is it me my of on or program show that the this to was what when where which who will with would you".Split(' '),
            StringComparer.OrdinalIgnoreCase);
        private TextBox queryBox;
        private ComboBox searchMode;
        private DataGridView searchGrid;
        private ListBox evidenceDetails;
        private Label evidenceStatus;
        private string evidenceQuery;
        private object searchRequest;
        private object analysisRevision = new object();

        private sealed class EvidenceHit
        {
            internal string Kind, Text, Reason, Address, ReferenceAddress, SymbolText, NotesSnapshot;
            internal string MatchName;
            internal long? Offset;
            internal int View, Score, Line, NotePosition = -1;
            internal string Location { get { return Address ?? (Offset.HasValue ? "file:" + Hex((ulong)Offset.Value) : ""); } }
            public override string ToString() { return Kind + "  " + Location + "  " + Text; }
        }

        private Panel CreateEvidenceSearch()
        {
            var page = Page("Search");
            var bar = Bar();
            queryBox = Input(225);
            queryBox.MaxLength = 16384;
            queryBox.AccessibleName = "Search the project or enter a hex byte sequence";
            queryBox.KeyDown += (sender, e) => { if (e.KeyCode == Keys.Enter) { SearchWorkspace(); e.SuppressKeyPress = true; } };
            searchMode = ThemeCombo(132, new Padding(6, 9, 3, 0));
            searchMode.Items.AddRange(new object[] { "Project evidence", "Hex byte sequence" });
            searchMode.SelectedIndex = 0;
            bar.Controls.Add(queryBox);
            bar.Controls.Add(searchMode);
            ActionButton(bar, "Find", SearchWorkspace);
            ActionButton(bar, "Ask AI", AskAboutEvidence);
            ActionButton(bar, "Add to notes", AddEvidenceNote);

            searchGrid = MakeGrid();
            searchGrid.AccessibleName = "Ranked project search results";
            searchGrid.CurrentCellChanged += (sender, e) => ShowEvidenceDetails();
            searchGrid.CellDoubleClick += (sender, e) => { if (e.RowIndex >= 0) OpenEvidence(EvidenceAt(searchGrid.Rows[e.RowIndex])); };
            searchGrid.KeyDown += (sender, e) => { if (e.KeyCode == Keys.Enter) { OpenEvidence(SelectedEvidence()); e.SuppressKeyPress = true; } };
            evidenceDetails = new ListBox { Dock = DockStyle.Fill, BackColor = SurfaceColor, ForeColor = TextColor,
                HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "Related cross-references" };
            evidenceDetails.DoubleClick += (sender, e) => { if (evidenceDetails.IndexFromPoint(evidenceDetails.PointToClient(Cursor.Position)) >= 0) OpenEvidence(evidenceDetails.SelectedItem as EvidenceHit); };
            evidenceDetails.KeyDown += (sender, e) => { if (e.KeyCode == Keys.Enter) { OpenEvidence(evidenceDetails.SelectedItem as EvidenceHit); e.SuppressKeyPress = true; } };
            var details = ViewPane("Related cross-references and function", evidenceDetails);
            details.Dock = DockStyle.Bottom;
            details.Height = 95;
            evidenceStatus = ViewLabel("Search the loaded project. Double-click a result or reference to open it.", 24);
            evidenceStatus.Dock = DockStyle.Bottom;
            page.Controls.Add(searchGrid);
            page.Controls.Add(details);
            page.Controls.Add(evidenceStatus);
            page.Controls.Add(bar);
            return page;
        }

        private void ClearEvidenceSearch()
        {
            searchRequest = null;
            searchGrid.DataSource = null;
            searchGrid.Tag = null;
            evidenceDetails.Items.Clear();
            evidenceStatus.Text = "Search the loaded project. Double-click a result or reference to open it.";
        }

        private async void SearchWorkspace()
        {
            if (model == null) { evidenceStatus.Text = "Open a binary or project to search it."; return; }
            string query = queryBox.Text.Trim();
            if (searchRequest != null) return;
            if (query.Length == 0) { evidenceStatus.Text = "Enter a term, question, location, or hex sequence."; return; }
            var request = new object();
            searchRequest = request;
            var active = model;
            string path = active.Path;
            bool bytes = searchMode.SelectedIndex == 1;
            var names = new Dictionary<string, string>(workspaceEdits.Names);
            var comments = new Dictionary<string, string>(workspaceEdits.Comments);
            var bookmarks = workspaceEdits.Bookmarks.ToArray();
            string notes = notesBox.Text;
            searchGrid.DataSource = null;
            searchGrid.Tag = null;
            evidenceStatus.Text = bytes ? "Searching binary bytes…" : "Searching the project…";
            try
            {
                // Analysis replaces its collections on the UI thread. Capture the references before searching.
                var rows = EvidenceRows(active, names, comments, bookmarks, notes);
                List<EvidenceHit> results = await Task.Run(() => bytes ? ByteEvidence(path, query) : RankEvidence(rows, query));
                if (IsDisposed || model != active || searchRequest != request) return;
                var table = Table(new[] { "Kind", "Location", "Evidence", "Why it matched" });
                table.Columns.Add("Result index", typeof(int));
                for (int i = 0; i < results.Count; i++)
                {
                    var hit = results[i];
                    table.Rows.Add(hit.Kind, hit.Location, hit.Text, hit.Reason, i);
                }
                searchGrid.Tag = results;
                evidenceQuery = query;
                searchGrid.DataSource = table;
                searchGrid.Columns["Result index"].Visible = false;
                searchGrid.Columns["Evidence"].FillWeight = 210;
                evidenceStatus.Text = (results.Count == EvidenceLimit ? "Showing up to 1,000 results" : results.Count + " results")
                    + (active.ResultsLimited && !bytes ? " · Ghidra export limits reached" : "");
            }
            catch (Exception ex) { if (!IsDisposed && model == active && searchRequest == request) evidenceStatus.Text = ex.GetBaseException().Message; }
            finally { if (searchRequest == request) searchRequest = null; }
        }

        private static List<EvidenceHit> ByteEvidence(string path, string query)
        {
            byte[] pattern = ParseHexQuery(query);
            string hex = BitConverter.ToString(pattern).Replace('-', ' ');
            return FindBytes(path, pattern).Select(offset => new EvidenceHit { Kind = "Bytes", Offset = offset,
                Text = hex, View = HexPage, Reason = "Exact byte sequence" }).ToList();
        }

        private static List<EvidenceHit> RankEvidence(IEnumerable<EvidenceHit> rows, string query)
        {
            var words = Regex.Matches(query, @"[\p{L}\p{N}_]+(?:[.:-][\p{L}\p{N}_]+)*").Cast<Match>()
                .Select(m => m.Value).Where(word => !SearchStopWords.Contains(word)).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
            if (words.Length == 0) words = new[] { query };
            ulong address, offset;
            bool hasAddress = Number(query, out address);
            bool hasOffset = Number(query.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? query.Substring(5) : "", out offset);
            return rows.Where(hit => ScoreEvidence(hit, query, words, hasAddress ? (ulong?)address : null, hasOffset ? (ulong?)offset : null))
                .OrderByDescending(hit => hit.Score).Take(EvidenceLimit).ToList();
        }

        private static bool ScoreEvidence(EvidenceHit hit, string query, string[] words, ulong? address, ulong? offset)
        {
            string text = hit.Text ?? "";
            ulong number;
            if ((address.HasValue && hit.Address != null && Number(hit.Address, out number) && number == address.Value)
                || (offset.HasValue && hit.Offset.HasValue && offset.Value == (ulong)hit.Offset.Value))
            {
                hit.Score = 200;
                hit.Reason = "Exact location";
            }
            else if (String.Equals(text, query, StringComparison.OrdinalIgnoreCase) || String.Equals(hit.MatchName, query, StringComparison.OrdinalIgnoreCase))
            {
                hit.Score = 160;
                hit.Reason = "Exact text";
            }
            else if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hit.Score = 110;
                hit.Reason = "Full query in text";
            }
            else
            {
                string location = hit.Location;
                var matched = words.Where(word => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0
                    || (word.Length > 1 && location.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
                if (matched.Length == 0) return false;
                hit.Score = Math.Min(80, 70 * matched.Length / words.Length + matched.Length);
                hit.Reason = "Terms: " + EvidenceExcerpt(String.Join(", ", matched), null);
            }
            hit.Text = EvidenceExcerpt(text, hit.Score >= 110 ? query : words.FirstOrDefault(word => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0));
            return true;
        }

        private static string EvidenceExcerpt(string text, string term)
        {
            int match = String.IsNullOrEmpty(term) ? -1 : text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            int start = Math.Max(0, match - 65);
            if (start > 0 && Char.IsLowSurrogate(text[start])) start--;
            return (start > 0 ? "…" : "") + Bound(text.Substring(start), 360).Replace('\r', ' ').Replace('\n', ' ');
        }

        private static IEnumerable<EvidenceHit> EvidenceRows(AnalysisModel source, Dictionary<string, string> names,
            Dictionary<string, string> comments, string[] bookmarks, string notes)
        {
            var functions = source.Functions;
            var instructions = source.Instructions;
            var symbols = source.MemorySymbols;
            return EnumerateEvidence(source, functions, instructions, symbols, names, comments, bookmarks, notes);
        }

        private static IEnumerable<EvidenceHit> EnumerateEvidence(AnalysisModel source, List<FunctionInfo> functions,
            List<InstructionInfo> instructions, List<MemorySymbol> symbols, Dictionary<string, string> names,
            Dictionary<string, string> comments, string[] bookmarks, string notes)
        {
            foreach (var function in functions)
            {
                string alias;
                string name = names.TryGetValue(Key(function.Address), out alias) ? alias : function.Name;
                yield return new EvidenceHit { Kind = "Function", Text = name, Address = function.Address, View = 2 };
                if (name != function.Name)
                    yield return new EvidenceHit { Kind = "Original name", Text = function.Name, Address = function.Address, View = 2 };
                if (String.IsNullOrEmpty(function.Pseudocode)) continue;
                string[] lines = function.Pseudocode.Replace("\r\n", "\n").Split('\n');
                var mappedLines = (function.Lines ?? Enumerable.Empty<CodeLine>()).ToLookup(line => line.Line);
                for (int i = 0; i < lines.Length; i++)
                    if (!String.IsNullOrWhiteSpace(lines[i]))
                    {
                        var mapped = mappedLines[i + 1].FirstOrDefault();
                        yield return new EvidenceHit { Kind = "Pseudocode", Text = lines[i].Trim(), Address = function.Address,
                            ReferenceAddress = mapped == null ? null : mapped.Address, View = 2, Line = i + 1 };
                    }
            }
            foreach (var item in source.Strings)
                yield return new EvidenceHit { Kind = "String", Text = item.Value, Address = item.Address.HasValue ? Hex(item.Address.Value) : null,
                    Offset = item.Offset, View = item.Address.HasValue ? XrefPage : HexPage };
            foreach (var item in source.Imports)
                yield return new EvidenceHit { Kind = "Import", Text = item.Library + " · " + item.Symbol, SymbolText = item.Library + " · " + item.Symbol,
                    MatchName = item.Symbol, View = 5 };
            foreach (string item in source.Exports)
                yield return new EvidenceHit { Kind = "Export", Text = item, SymbolText = item, View = 5 };
            foreach (var item in source.Sections.Concat(source.Segments))
                yield return new EvidenceHit { Kind = "Region", Text = item.Name + " · " + item.Kind + " · " + item.Permissions, MatchName = item.Name, Address = Hex(item.Address),
                    Offset = item.FileSize > 0 && item.Offset >= 0 && item.Offset < source.Size ? (long?)item.Offset : null, View = HexPage };
            foreach (var item in symbols ?? Enumerable.Empty<MemorySymbol>())
                yield return new EvidenceHit { Kind = "Symbol", Text = item.Name, Address = item.Address, Offset = item.FileOffset, View = -1 };
            foreach (var item in instructions)
                yield return new EvidenceHit { Kind = "Instruction", Text = item.Mnemonic + " " + item.Operands, Address = item.Address, Offset = item.FileOffset, View = 1 };
            foreach (var item in comments)
                yield return new EvidenceHit { Kind = "Comment", Text = item.Value, Address = item.Key, View = -1 };
            foreach (string bookmark in bookmarks)
            {
                ulong offset;
                if (bookmark == null) continue;
                if (bookmark.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Number(bookmark.Substring(5), out offset) && offset < (ulong)source.Size)
                    yield return new EvidenceHit { Kind = "Bookmark", Text = bookmark, Offset = (long)offset, View = HexPage };
                else
                    yield return new EvidenceHit { Kind = "Bookmark", Text = bookmark, Address = bookmark, View = -1 };
            }
            foreach (Match line in Regex.Matches(notes, @"[^\r\n]+"))
                yield return new EvidenceHit { Kind = "Note", Text = line.Value, View = 8, NotePosition = line.Index, NotesSnapshot = notes };
        }

        private EvidenceHit SelectedEvidence()
        {
            return EvidenceAt(searchGrid.CurrentRow);
        }

        private EvidenceHit EvidenceAt(DataGridViewRow item)
        {
            var row = item == null ? null : item.DataBoundItem as DataRowView;
            var results = searchGrid.Tag as List<EvidenceHit>;
            return row == null || results == null || !row.Row.Table.Columns.Contains("Result index") ? null : results[(int)row["Result index"]];
        }

        private IEnumerable<EvidenceHit> RelatedEvidence(EvidenceHit hit)
        {
            string key = Key(hit.ReferenceAddress ?? hit.Address);
            if (key.Length == 0 || incoming == null || outgoing == null) yield break;
            foreach (var reference in incoming[key].Take(6))
            {
                InstructionInfo source;
                string listing = instructionIndex.TryGetValue(Key(reference.From), out source)
                    ? " · " + source.Mnemonic + " " + source.Operands : "";
                yield return new EvidenceHit { Kind = "Incoming", Address = reference.From, View = -1,
                    Text = EvidenceExcerpt(reference.Kind + " from " + reference.Function + " to " + reference.To + listing, null) };
            }
            foreach (var reference in outgoing[key].Take(6))
                yield return new EvidenceHit { Kind = "Outgoing", Address = reference.To, View = -1,
                    Text = reference.Kind + " from " + reference.From };
            InstructionInfo instruction;
            int index;
            if (instructionIndex.TryGetValue(key, out instruction) && functionIndex.TryGetValue(Key(instruction.FunctionAddress), out index))
            {
                var function = model.Functions[index];
                yield return new EvidenceHit { Kind = "Containing function", Address = function.Address, View = 2, Text = FunctionName(function) };
            }
        }

        private void ShowEvidenceDetails()
        {
            evidenceDetails.Items.Clear();
            var hit = SelectedEvidence();
            if (hit != null) evidenceDetails.Items.AddRange(RelatedEvidence(hit).Cast<object>().ToArray());
        }

        private void OpenEvidence(EvidenceHit hit)
        {
            if (model == null || hit == null) return;
            int view = hit.View < 0 ? ViewForAddress(hit.Address) : hit.View;
            if (hit.Address != null || hit.Offset.HasValue) Jump(hit.Address, hit.Offset, view);
            else SelectTab(view);
            if (hit.Line > 0)
            {
                int start = pseudocode.GetFirstCharIndexFromLine(hit.Line - 1);
                if (start >= 0)
                {
                    pseudocode.Focus();
                    pseudocode.Select(start, 0);
                    pseudocode.ScrollToCaret();
                }
            }
            if (hit.NotePosition >= 0 && hit.NotePosition < notesBox.TextLength && notesBox.Text == hit.NotesSnapshot)
            {
                notesBox.Focus();
                notesBox.Select(hit.NotePosition, 0);
                notesBox.ScrollToCaret();
            }
            if (hit.View == 5 && hit.SymbolText != null) FocusSymbolResult(hit);
        }

        private void FocusSymbolResult(EvidenceHit hit)
        {
            var grid = hit.Kind == "Export" ? exportGrid : importGrid;
            foreach (DataGridViewRow row in grid.Rows)
            {
                string value = grid == importGrid ? row.Cells[0].Value + " · " + row.Cells[1].Value : Convert.ToString(row.Cells[0].Value);
                if (value != hit.SymbolText) continue;
                grid.CurrentCell = row.Cells[0];
                if (grid.Visible) grid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
        }

        private void AddEvidenceNote()
        {
            var hit = SelectedEvidence();
            if (hit == null) { evidenceStatus.Text = "Select a result to add it to notes."; return; }
            if (notesBox.TextLength > 0) notesBox.AppendText(Environment.NewLine + Environment.NewLine);
            var note = new List<string> { "Search evidence", hit.ToString(), hit.Reason };
            note.AddRange(RelatedEvidence(hit).Take(6).Select(reference => reference.ToString()));
            notesBox.AppendText(String.Join(Environment.NewLine, note));
            SelectTab(8);
            SetStatus("Evidence added. Save notes or save the project to keep it.");
        }

        private void AskAboutEvidence()
        {
            var selected = SelectedEvidence();
            if (selected == null) { evidenceStatus.Text = "Select a result to include in the analyst preview."; return; }
            var hits = (List<EvidenceHit>)searchGrid.Tag;
            var evidence = new List<EvidenceHit> { selected };
            evidence.AddRange(RelatedEvidence(selected).Take(5));
            var relatedFunctions = evidence.Skip(1).SelectMany(RelatedEvidence).Where(hit => hit.Kind == "Containing function")
                .GroupBy(hit => Key(hit.Address)).Select(group => group.First()).Take(3).ToList();
            foreach (var hit in relatedFunctions)
            {
                var function = model.Functions[functionIndex[Key(hit.Address)]];
                if (!String.IsNullOrWhiteSpace(function.Signature)) hit.Text += " · " + EvidenceExcerpt(function.Signature, null);
                evidence.Add(hit);
            }
            foreach (var hit in hits.Where(hit => hit != selected).Take(4))
            {
                evidence.Add(hit);
                evidence.AddRange(RelatedEvidence(hit).Take(2));
            }
            AttachSearchEvidence(evidence, evidenceQuery);
        }

        private void SearchAnalystQuestion()
        {
            string question = analystQuestion.Text.Trim();
            if (question.Length == 0) { analystStatus.Text = "Enter a question to search the project."; return; }
            SelectTab(SearchPage);
            queryBox.Text = question;
            searchMode.SelectedIndex = 0;
            SearchWorkspace();
        }
    }
}
