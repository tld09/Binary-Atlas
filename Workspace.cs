using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed class CodeLine
    {
        public int Line { get; set; }
        public string Address { get; set; }
    }

    public sealed class CrossReference
    {
        public string From { get; set; }
        public string To { get; set; }
        public string Kind { get; set; }
        public string Function { get; set; }
    }

    public sealed class CodeBlockInfo
    {
        public string Address { get; set; }
        public string End { get; set; }
        public string FunctionAddress { get; set; }
        public List<string> Targets { get; set; }
    }

    public sealed class WorkspaceEdits
    {
        public string Declarations { get; set; }
        public Dictionary<string, string> Names { get; set; }
        public Dictionary<string, string> Comments { get; set; }
        public Dictionary<string, string> Signatures { get; set; }
        public List<string> Bookmarks { get; set; }

        public WorkspaceEdits()
        {
            Names = new Dictionary<string, string>();
            Comments = new Dictionary<string, string>();
            Signatures = new Dictionary<string, string>();
            Bookmarks = new List<string>();
        }

        internal void WriteBridgeInput(string types, string edits)
        {
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(types, Declarations ?? "", utf8);
            using (var writer = new StreamWriter(edits, false, utf8))
            {
                WriteRows(writer, "signature", Signatures);
                WriteRows(writer, "name", Names);
                WriteRows(writer, "comment", Comments);
            }
        }

        private static void WriteRows(TextWriter writer, string kind, Dictionary<string, string> rows)
        {
            foreach (var row in rows)
                writer.WriteLine(kind + "\t" + row.Key + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(row.Value)));
        }
    }

    public sealed class SavedWorkspace
    {
        public int Version { get; set; }
        public AnalysisModel Analysis { get; set; }
        public WorkspaceEdits Edits { get; set; }
        public string Notes { get; set; }
        public string Address { get; set; }
        public long? FileOffset { get; set; }
        public int View { get; set; }
    }

    public sealed partial class MainForm
    {
        private const int HexPage = 9, XrefPage = 10, SearchPage = 11, FlowPage = 12, TypesPage = 13;
        private WorkspaceEdits workspaceEdits = new WorkspaceEdits();
        private string projectPath, currentAddress;
        private long? currentOffset;
        private int visibleView;
        private bool syncing;
        private TextBox addressBox, signatureBox;
        private RichTextBox hexBox, typeBox;
        private Label hexLabel, signatureLabel;
        private DataGridView xrefGrid;
        private WorkspaceGraph callGraph, flowGraph;
        private readonly Stack<WorkspaceLocation> back = new Stack<WorkspaceLocation>(), forward = new Stack<WorkspaceLocation>();
        private Dictionary<string, InstructionInfo> instructionIndex = new Dictionary<string, InstructionInfo>();
        private Dictionary<string, int> functionIndex = new Dictionary<string, int>();
        private ILookup<string, CrossReference> incoming, outgoing;

        private sealed class WorkspaceLocation
        {
            internal string Address;
            internal long? Offset;
            internal int View;
        }

        private static string Key(string address)
        {
            string value = (address ?? "").Trim();
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value.Substring(2);
            ulong number;
            return UInt64.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number)
                ? number.ToString("x", CultureInfo.InvariantCulture) : value.ToLowerInvariant();
        }

        private static bool Number(string text, out ulong number)
        {
            return UInt64.TryParse(Key(text), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number);
        }

        private FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, Height = 43, WrapContents = false, AutoScroll = true };
        }

        private void ActionButton(FlowLayoutPanel bar, string label, Action action)
        {
            bar.Controls.Add(MakeButton(label, PanelLight, TextColor, action));
        }

        private TextBox Input(int width)
        {
            return new TextBox { Width = width, BackColor = SurfaceColor, ForeColor = TextColor,
                Font = new Font("Consolas", 10), Margin = new Padding(4, 9, 3, 0) };
        }

        private RichTextBox Editor(bool readOnly)
        {
            return new RichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, WordWrap = false,
                DetectUrls = false, ReadOnly = readOnly, BackColor = SurfaceColor, ForeColor = TextColor,
                Font = new Font("Consolas", 10), AcceptsTab = !readOnly };
        }

        private void AddWorkspaceViews()
        {
            var page = Page("Hex");
            hexBox = Editor(true);
            var bar = Bar();
            ActionButton(bar, "Previous", () => MoveHex(-256));
            ActionButton(bar, "Next", () => MoveHex(256));
            hexLabel = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(8, 12, 0, 0) };
            bar.Controls.Add(hexLabel);
            page.Controls.Add(hexBox);
            page.Controls.Add(bar);
            views.Add(page);

            page = Page("Cross-references");
            xrefGrid = MakeGrid();
            xrefGrid.CellDoubleClick += (sender, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = xrefGrid.Rows[e.RowIndex];
                bool isIncoming = Convert.ToString(row.Cells[0].Value) == "To selection";
                var address = Convert.ToString(row.Cells[isIncoming ? 1 : 2].Value);
                Jump(address, null, ViewForAddress(address));
            };
            page.Controls.Add(xrefGrid);
            views.Add(page);

            views.Add(CreateEvidenceSearch());

            page = Page("Control flow");
            flowGraph = NewGraph();
            page.Controls.Add(flowGraph);
            views.Add(page);
            views.Add(CreateTypesPage());

            instructionGrid.CellEnter += (sender, e) =>
            {
                if (syncing || !instructionGrid.ContainsFocus || e.RowIndex < 0) return;
                SetLocation(Convert.ToString(instructionGrid.Rows[e.RowIndex].Cells[0].Value), null);
                visibleView = 1;
                SyncWorkbenchCompanions();
            };
            instructionGrid.CellDoubleClick += (sender, e) =>
            {
                if (e.RowIndex >= 0) Jump(Convert.ToString(instructionGrid.Rows[e.RowIndex].Cells[0].Value), null, XrefPage);
            };
            stringGrid.CellDoubleClick += (sender, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = stringGrid.Rows[e.RowIndex];
                string address = Convert.ToString(row.Cells[1].Value);
                ulong offset;
                if (Number(Convert.ToString(row.Cells[0].Value), out offset))
                    Jump(address == "—" ? null : address, (long)offset, address == "—" ? HexPage : XrefPage);
            };
            edgeGrid.CellDoubleClick += (sender, e) =>
            {
                if (e.RowIndex >= 0) Jump(Convert.ToString(edgeGrid.Rows[e.RowIndex].Cells[2].Value), null, 1);
            };
            pseudocode.WordWrap = false;
            pseudocode.SelectionChanged += (sender, e) =>
            {
                if (syncing || !pseudocode.ContainsFocus) return;
                var line = PseudocodeLocation();
                if (line == null) return;
                SetLocation(line.Address, null);
                visibleView = 2;
                syncing = true;
                try { AlignListing(); }
                finally { syncing = false; }
            };
            pseudocode.DoubleClick += (sender, e) =>
            {
                var line = PseudocodeLocation();
                if (line != null) Jump(line.Address, null, 1);
            };
        }

        private Panel CreateTypesPage()
        {
            var page = Page("Types & signatures");
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 81 };
            signatureLabel = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Muted };
            var bar = Bar();
            signatureBox = Input(345);
            bar.Controls.Add(signatureBox);
            ActionButton(bar, "Set signature", SetSignature);
            ActionButton(bar, "Apply in Ghidra", () =>
            {
                if (!CanEdit()) return;
                if (CurrentFunction() != null) SetSignature();
                RunFullGhidra();
            });
            footer.Controls.Add(bar);
            footer.Controls.Add(signatureLabel);
            typeBox = Editor(false);
            typeBox.AccessibleName = "C struct, enum, and typedef declarations";
            var hint = new Label { Text = "Enter C struct, enum, or typedef declarations. Apply in Ghidra to refresh pseudocode.",
                Dock = DockStyle.Top, Height = 25, ForeColor = Muted };
            page.Controls.Add(typeBox);
            page.Controls.Add(footer);
            page.Controls.Add(hint);
            return page;
        }

        private void ResetWorkspace()
        {
            projectPath = null;
            workspaceEdits = new WorkspaceEdits();
            try { if (File.Exists(BookmarkPath())) workspaceEdits.Bookmarks.AddRange(File.ReadAllLines(BookmarkPath())); }
            catch (IOException) { }
            ResetLocation();
        }

        private void ResetLocation()
        {
            analysisFailure = null;
            analysisRevision = new object();
            back.Clear();
            forward.Clear();
            SetLocation(model.EntryPoint.HasValue ? Hex(model.EntryPoint.Value) : null,
                !model.EntryPoint.HasValue && model.Size > 0 ? (long?)0 : null);
            functionIndex.Clear();
            instructionIndex.Clear();
            functionFilter.Clear();
            ClearEvidenceSearch();
            typeBox.Text = workspaceEdits.Declarations ?? "";
            ResetAnalyst();
            ResetMemory();
        }

        private void RefreshWorkspaceViews()
        {
            ClearEvidenceSearch();
            instructionIndex = model.Instructions.GroupBy(item => Key(item.Address)).ToDictionary(g => g.Key, g => g.First());
            functionIndex = model.Functions.Select((f, i) => new { f, i })
                .GroupBy(item => Key(item.f.Address)).ToDictionary(g => g.Key, g => g.First().i);
            incoming = model.References.ToLookup(item => Key(item.To));
            outgoing = model.References.ToLookup(item => Key(item.From));
            RefreshFunctionBrowser();
            SyncVisibleView(visibleView);
        }

        private string DisplayName(string address, string fallback)
        {
            string name;
            return workspaceEdits.Names.TryGetValue(Key(address), out name) ? name : fallback;
        }

        private string FunctionName(FunctionInfo function) { return DisplayName(function.Address, function.Name); }

        private void SetLocation(string address, long? offset)
        {
            currentAddress = String.IsNullOrWhiteSpace(address) ? null : address;
            if (String.IsNullOrEmpty(currentAddress) && offset.HasValue && model != null)
            {
                // A file offset can be shared by several mapped regions. Prefer the first
                // file-backed section, then fall back to the loader's segments.
                foreach (var section in model.Sections.Concat(model.Segments))
                {
                    if (section.FileSize <= 0 || section.Offset < 0 || offset.Value < section.Offset
                        || offset.Value - section.Offset >= section.FileSize) continue;
                    currentAddress = Hex(section.Address + (ulong)(offset.Value - section.Offset));
                    break;
                }
            }
            currentOffset = offset;
            addressBox.Text = currentAddress ?? (offset.HasValue ? "file:" + Hex((ulong)offset.Value) : "");
        }

        private WorkspaceLocation Here()
        {
            return new WorkspaceLocation { Address = currentAddress, Offset = currentOffset, View = visibleView };
        }

        private void Jump(string address, long? offset, int view)
        {
            if (model == null || (String.IsNullOrWhiteSpace(address) && !offset.HasValue)) return;
            if (Key(address) != Key(currentAddress) || offset != currentOffset || view != visibleView)
            {
                back.Push(Here());
                forward.Clear();
            }
            SetLocation(address, offset);
            SelectTab(view);
        }

        private int ViewForAddress(string address)
        {
            return instructionIndex.ContainsKey(Key(address)) ? 1 : functionIndex.ContainsKey(Key(address)) ? 2 : HexPage;
        }

        private void History(Stack<WorkspaceLocation> source, Stack<WorkspaceLocation> target)
        {
            if (source.Count == 0) return;
            target.Push(Here());
            WorkspaceLocation location = source.Pop();
            SetLocation(location.Address, location.Offset);
            SelectTab(location.View);
        }

        private void GoTo()
        {
            string value = addressBox.Text.Trim();
            ulong number;
            if (model == null) return;
            if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                && Number(value.Substring(5), out number) && number < (ulong)model.Size)
                Jump(null, (long)number, HexPage);
            else if (instructionIndex.ContainsKey(Key(value)) || functionIndex.ContainsKey(Key(value)) || Number(value, out number))
                Jump(value, null, ViewForAddress(value));
            else SetStatus("Enter a hexadecimal address or a file offset like file:0x200.");
        }

        private FunctionInfo SelectedFunction()
        {
            int index = functionList.SelectedIndex;
            return model == null || index < 0 || index >= visibleFunctions.Count ? null : model.Functions[visibleFunctions[index]];
        }

        private FunctionInfo CurrentFunction()
        {
            string address = Key(currentAddress);
            InstructionInfo instruction;
            int index;
            if (functionIndex.TryGetValue(address, out index)) return model.Functions[index];
            if (instructionIndex.TryGetValue(address, out instruction)
                && functionIndex.TryGetValue(Key(instruction.FunctionAddress), out index)) return model.Functions[index];
            return null;
        }

        private CodeLine PseudocodeLocation()
        {
            var function = SelectedFunction();
            if (function == null || function.Lines == null) return null;
            int line = pseudocode.GetLineFromCharIndex(pseudocode.SelectionStart) + 1;
            return function.Lines.FirstOrDefault(item => item.Line == line);
        }

        private void ShowSelectedFunction()
        {
            var function = SelectedFunction();
            if (function == null || syncing) return;
            SelectTab(2);
            Jump(function.Address, null, 1);
        }

        private void DisplayPseudocode(FunctionInfo function)
        {
            string code = function.Pseudocode;
            if (!String.IsNullOrEmpty(code) && FunctionName(function) != function.Name)
                code = Regex.Replace(code, @"\b" + Regex.Escape(function.Name) + @"\b", m => FunctionName(function));
            string display = String.IsNullOrEmpty(code) ? "No pseudocode was exported for this function."
                + (model.EngineMessage != null && model.EngineMessage.Contains("Fast pseudocode preview") && !function.External
                    ? " Use Analysis → Full Ghidra analysis for wider coverage." : "") : code;
            if (pseudocode.Text != display) pseudocode.Text = display;
        }

        private void AlignListing()
        {
            string key = Key(currentAddress);
            if (key.Length == 0 || !instructionIndex.ContainsKey(key))
            {
                instructionGrid.ClearSelection();
                return;
            }
            if (instructionGrid.CurrentCell != null && Key(Convert.ToString(
                instructionGrid.Rows[instructionGrid.CurrentCell.RowIndex].Cells[0].Value)) == key)
            {
                instructionGrid.CurrentRow.Selected = true;
                return;
            }
            foreach (DataGridViewRow row in instructionGrid.Rows)
            {
                if (Key(Convert.ToString(row.Cells[0].Value)) != key) continue;
                instructionGrid.CurrentCell = row.Cells[0];
                if (instructionGrid.Visible) instructionGrid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
        }

        private void SyncWorkbenchCompanions()
        {
            syncing = true;
            try
            {
                if (detailTabs.SelectedTab == decompilerTab) UpdateDecompiler();
                else if (detailTabs.SelectedTab.Tag is int && (int)detailTabs.SelectedTab.Tag == XrefPage)
                    RenderReferences();
            }
            finally { syncing = false; }
        }

        private void SyncVisibleView(int index)
        {
            visibleView = index;
            if (model == null || syncing) return;
            syncing = true;
            try
            {
                if (index == memoryPageIndex) EnsureMemoryMap();
                switch (index)
                {
                    case 1:
                        AlignListing();
                        if (detailTabs.SelectedTab == decompilerTab) UpdateDecompiler();
                        else if (detailTabs.SelectedTab.Tag is int && (int)detailTabs.SelectedTab.Tag == XrefPage) RenderReferences();
                        break;
                    case 2:
                        UpdateDecompiler();
                        break;
                    case 6: RenderCallGraph(); break;
                    case HexPage: RenderHex(); break;
                    case XrefPage: RenderReferences(); break;
                    case FlowPage: RenderFlowGraph(); break;
                    case TypesPage: ShowSignature(); break;
                }
            }
            finally { syncing = false; }
        }

        private long? FileOffset()
        {
            if (currentOffset.HasValue) return currentOffset;
            InstructionInfo instruction;
            if (instructionIndex.TryGetValue(Key(currentAddress), out instruction) && instruction.FileOffset.HasValue)
                return instruction.FileOffset;
            ulong address;
            if (!Number(currentAddress, out address)) return null;
            foreach (var section in model.Sections.Concat(model.Segments))
            {
                if (section.FileSize <= 0 || section.Offset < 0 || section.Offset >= model.Size || address < section.Address)
                    continue;
                ulong displacement = address - section.Address;
                if (displacement < (ulong)Math.Min(section.FileSize, model.Size - section.Offset))
                    return section.Offset + (long)displacement;
            }
            return model.Format == "Raw binary" && address < (ulong)model.Size ? (long?)address : null;
        }

        private void MoveHex(int delta)
        {
            if (model == null || model.Size == 0) return;
            Jump(null, Math.Max(0, Math.Min(model.Size - 1, (FileOffset() ?? 0) + delta)), HexPage);
        }

        private void RenderHex()
        {
            long? offset = FileOffset();
            hexLabel.Text = offset.HasValue ? "File offset " + Hex((ulong)offset.Value) : "No file offset for this address";
            hexBox.Clear();
            if (!offset.HasValue) return;
            if (String.IsNullOrEmpty(model.Path) || !File.Exists(model.Path))
            {
                hexBox.Text = "Locate the original binary when reopening the project to read its bytes.";
                return;
            }
            try
            {
                using (var input = new BinaryInput(model.Path))
                {
                    if (offset.Value >= input.Length) return;
                    long start = offset.Value / 16 * 16;
                    var bytes = new byte[256];
                    int count = input.Read(start, bytes, bytes.Length);
                    var text = new StringBuilder();
                    for (int i = 0; i < count; i += 16)
                    {
                        int length = Math.Min(16, count - i);
                        text.Append(i == 0 ? "> " : "  ").Append((start + i).ToString("X10")).Append("   ");
                        text.Append(BitConverter.ToString(bytes, i, length).Replace('-', ' ').PadRight(48)).Append("  ");
                        for (int j = i; j < i + length; j++)
                            text.Append(bytes[j] >= 32 && bytes[j] <= 126 ? (char)bytes[j] : '.');
                        text.AppendLine();
                    }
                    hexBox.Text = text.ToString();
                    hexBox.Select(15 + 3 * (int)(offset.Value - start), 2);
                }
            }
            catch (IOException ex) { hexBox.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { hexBox.Text = ex.Message; }
        }

        private void RenderReferences()
        {
            string key = Key(currentAddress);
            var table = Table(new[] { "Direction", "From", "To", "Kind", "Function" });
            if (incoming != null && key.Length != 0)
            {
                foreach (var item in incoming[key]) table.Rows.Add("To selection", item.From, item.To, item.Kind, item.Function);
                foreach (var item in outgoing[key]) table.Rows.Add("From selection", item.From, item.To, item.Kind, item.Function);
            }
            xrefGrid.DataSource = table;
            SetStatus(table.Rows.Count + " cross-references for " + (currentAddress ?? "the selected location")
                + (model.ResultsLimited ? " · export limits reached" : ""));
        }

        private static List<long> FindBytes(string path, byte[] pattern)
        {
            if (String.IsNullOrEmpty(path)) throw new IOException("Locate the original binary to search its bytes.");
            var result = new List<long>();
            var prefix = new int[pattern.Length];
            for (int i = 1, n = 0; i < pattern.Length; i++)
            {
                while (n > 0 && pattern[n] != pattern[i]) n = prefix[n - 1];
                if (pattern[n] == pattern[i]) n++;
                prefix[i] = n;
            }
            using (var input = new BinaryInput(path))
            {
                var buffer = new byte[1024 * 1024];
                int matched = 0;
                for (long position = 0; position < input.Length;)
                {
                    int length = input.Read(position, buffer, buffer.Length);
                    for (int i = 0; i < length; i++)
                    {
                        while (matched > 0 && pattern[matched] != buffer[i]) matched = prefix[matched - 1];
                        if (pattern[matched] == buffer[i]) matched++;
                        if (matched != pattern.Length) continue;
                        result.Add(position + i - pattern.Length + 1);
                        if (result.Count == 1000) return result;
                        matched = prefix[matched - 1];
                    }
                    position += length;
                }
            }
            return result;
        }

        private bool CanEdit()
        {
            if (model != null && !analysisRunning && !fileLoading) return true;
            SetStatus("Open a binary and wait for analysis to finish.");
            return false;
        }

        private string EditText(string title, string value)
        {
            using (var dialog = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, Size = new Size(480, 210),
                BackColor = Background, ForeColor = TextColor, Icon = Branding.AppIcon, MinimizeBox = false, MaximizeBox = false })
            {
                var editor = Editor(false);
                editor.Text = value ?? "";
                var button = MakeButton("Apply", Mint, Background, () => dialog.DialogResult = DialogResult.OK);
                button.Dock = DockStyle.Bottom;
                dialog.Controls.Add(editor);
                dialog.Controls.Add(button);
                return dialog.ShowDialog(this) == DialogResult.OK ? editor.Text : null;
            }
        }

        private void RenameFunction()
        {
            if (!CanEdit()) return;
            var function = CurrentFunction();
            if (function == null) { SetStatus("Select a function to rename."); return; }
            string value = EditText("Rename function at " + function.Address, FunctionName(function));
            if (value == null) return;
            value = value.Trim();
            if (!Regex.IsMatch(value, @"\A[A-Za-z_][A-Za-z0-9_]{0,255}\z"))
            {
                SetStatus("Use a C identifier of up to 256 characters.");
                return;
            }
            workspaceEdits.Names[Key(function.Address)] = value;
            RefreshViews();
        }

        private string CommentAt(string address)
        {
            string value;
            return workspaceEdits.Comments.TryGetValue(Key(address), out value) ? value : "";
        }

        private void EditComment()
        {
            if (!CanEdit() || currentAddress == null) return;
            string value = EditText("Comment at " + currentAddress, CommentAt(currentAddress));
            if (value == null) return;
            if (String.IsNullOrWhiteSpace(value)) workspaceEdits.Comments.Remove(Key(currentAddress));
            else workspaceEdits.Comments[Key(currentAddress)] = value;
            RefreshViews();
        }

        private void ShowSignature()
        {
            var function = CurrentFunction();
            signatureLabel.Text = function == null ? "Select a function to edit its C signature." : FunctionName(function) + " · " + function.Address;
            string signature;
            signatureBox.Text = function == null ? "" : workspaceEdits.Signatures.TryGetValue(Key(function.Address), out signature)
                ? signature : function.Signature ?? "";
        }

        private void SetSignature()
        {
            if (!CanEdit()) return;
            var function = CurrentFunction();
            if (function == null) { SetStatus("Select a function first."); return; }
            string value = signatureBox.Text.Trim();
            if (value.Length == 0) workspaceEdits.Signatures.Remove(Key(function.Address));
            else workspaceEdits.Signatures[Key(function.Address)] = value;
            SetStatus("Signature recorded. Apply in Ghidra to refresh pseudocode.");
        }

        private static JavaScriptSerializer ProjectSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        }

        private async void SaveProject()
        {
            if (!CanEdit()) return;
            using (var dialog = new SaveFileDialog { Filter = "Binary Atlas project (*.batlas)|*.batlas", DefaultExt = "batlas",
                FileName = projectPath == null ? model.Name + ".batlas" : Path.GetFileName(projectPath) })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                workspaceEdits.Declarations = typeBox.Text;
                var snapshot = new SavedWorkspace { Version = 1, Analysis = model, Edits = workspaceEdits,
                    Notes = notesBox.Text, Address = currentAddress, FileOffset = currentOffset, View = visibleView };
                string path = dialog.FileName;
                fileLoading = true;
                Enabled = false;
                try
                {
                    SetStatus("Saving project…");
                    await Task.Run(() =>
                    {
                        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(temporary, ProjectSerializer().Serialize(snapshot), new UTF8Encoding(false));
                            if (File.Exists(path)) File.Replace(temporary, path, null);
                            else File.Move(temporary, path);
                        }
                        finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    });
                    projectPath = path;
                    SetStatus("Saved " + Path.GetFileName(path));
                }
                catch (Exception ex) { SetStatus("Could not save project: " + ex.GetBaseException().Message); }
                finally { fileLoading = false; if (!IsDisposed) { Enabled = true; UpdateAnalysisButton(); } }
            }
        }

        private async void OpenProject()
        {
            if (analysisRunning || fileLoading) return;
            using (var dialog = new OpenFileDialog { Filter = "Binary Atlas project (*.batlas)|*.batlas" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string path = dialog.FileName;
                fileLoading = true;
                UpdateAnalysisButton();
                SetStatus("Opening project…");
                try
                {
                    var saved = await Task.Run(() => ProjectSerializer().Deserialize<SavedWorkspace>(File.ReadAllText(path)));
                    if (IsDisposed) return;
                    ValidateProject(saved);
                    string source = saved.Analysis.Path;
                    if (!await MatchesBinary(saved.Analysis, source))
                    {
                        if (IsDisposed) return;
                        using (var locate = new OpenFileDialog { Title = "Locate the original binary, or cancel to browse saved results",
                            FileName = Path.GetFileName(saved.Analysis.Name) })
                            source = locate.ShowDialog(this) == DialogResult.OK ? locate.FileName : null;
                        if (!await MatchesBinary(saved.Analysis, source)) source = null;
                    }
                    if (IsDisposed) return;
                    saved.Analysis.Path = source;
                    model = saved.Analysis;
                    workspaceEdits = saved.Edits;
                    projectPath = path;
                    notesBox.Text = saved.Notes ?? "";
                    ResetLocation();
                    SetLocation(saved.Address, saved.FileOffset);
                    RefreshViews();
                    SelectTab(saved.View >= 0 && saved.View < views.Count ? saved.View : 0);
                    SetStatus(source == null ? "Project opened · original binary unavailable" : "Opened " + Path.GetFileName(path));
                }
                catch (Exception ex) { if (!IsDisposed) SetStatus("Could not open project: " + ex.GetBaseException().Message); }
                finally { fileLoading = false; if (!IsDisposed) UpdateAnalysisButton(); }
            }
        }

        private static void ValidateProject(SavedWorkspace saved)
        {
            if (saved == null || saved.Version != 1 || saved.Analysis == null || saved.Edits == null)
                throw new InvalidDataException("This is not a supported Binary Atlas project.");
            var a = saved.Analysis;
            var e = saved.Edits;
            if (a.Size < 0 || a.Size > BinaryAnalyzer.MaxInputSize || !Regex.IsMatch(a.Hash ?? "", @"\A[0-9a-fA-F]{64}\z")
                || a.Sections == null || a.Segments == null || a.Strings == null || a.Imports == null || a.Exports == null
                || a.Functions == null || a.Instructions == null || a.CallEdges == null || a.References == null || a.Blocks == null
                || e.Names == null || e.Comments == null || e.Signatures == null || e.Bookmarks == null
                || (saved.FileOffset.HasValue && (saved.FileOffset.Value < 0 || saved.FileOffset.Value >= a.Size)))
                throw new InvalidDataException("The project contains incomplete analysis data.");
        }

        private static async Task<bool> MatchesBinary(AnalysisModel analysis, string path)
        {
            if (String.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"\A[A-Za-z]:[\\/]") || !File.Exists(path)) return false;
            return await Task.Run(() =>
            {
                using (var input = new BinaryInput(path))
                    return input.Length == analysis.Size && String.Equals(input.ComputeHash(), analysis.Hash, StringComparison.OrdinalIgnoreCase);
            });
        }

        private void ShowBookmarkList()
        {
            using (var dialog = new Form { Text = "Bookmarks", Size = new Size(420, 350), StartPosition = FormStartPosition.CenterParent,
                BackColor = Background, ForeColor = TextColor, Icon = Branding.AppIcon })
            {
                var list = new ListBox { Dock = DockStyle.Fill, BackColor = SurfaceColor, ForeColor = TextColor };
                list.Items.AddRange(workspaceEdits.Bookmarks.Distinct().Cast<object>().ToArray());
                list.DoubleClick += (sender, e) =>
                {
                    if (list.SelectedItem == null) return;
                    string bookmark = Convert.ToString(list.SelectedItem);
                    ulong offset;
                    if (bookmark.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Number(bookmark.Substring(5), out offset)
                        && offset < (ulong)model.Size) Jump(null, (long)offset, HexPage);
                    else Jump(bookmark, null, ViewForAddress(bookmark));
                    dialog.Close();
                };
                dialog.Controls.Add(list);
                dialog.ShowDialog(this);
            }
        }

        private WorkspaceGraph NewGraph()
        {
            var graph = new WorkspaceGraph { Dock = DockStyle.Fill, BackColor = SurfaceColor, ForeColor = TextColor };
            graph.SetPalette(Line, PanelLight, Mint);
            graph.Activated += address => Jump(address, null, ViewForAddress(address));
            return graph;
        }

        private Panel BuildCallGraphPage(Panel page)
        {
            callGraph = NewGraph();
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
                Size = new Size(700, 430), SplitterDistance = 285 };
            split.Panel1.Controls.Add(callGraph);
            split.Panel2.Controls.Add(edgeGrid);
            page.Controls.Add(split);
            return page;
        }

        private void RenderCallGraph()
        {
            var function = CurrentFunction();
            if (function == null)
            {
                callGraph.Display(new GraphNode[0], "Select a function to see callers and callees.");
                return;
            }
            string center = Key(function.Address);
            var callers = model.CallEdges.Where(e => Key(e.CalleeAddress) == center)
                .GroupBy(e => Key(e.CallerAddress)).Take(31).Select(g => g.First()).ToList();
            var callees = model.CallEdges.Where(e => Key(e.CallerAddress) == center)
                .GroupBy(e => Key(e.CalleeAddress)).Take(31).Select(g => g.First()).ToList();
            var nodes = new List<GraphNode>();
            nodes.AddRange(callers.Take(30).Select(e => new GraphNode("caller:" + Key(e.CallerAddress), e.CallerAddress,
                DisplayName(e.CallerAddress, e.Caller), 0, new[] { "center" })));
            nodes.Add(new GraphNode("center", function.Address, FunctionName(function), 1,
                callees.Take(30).Select(e => "callee:" + Key(e.CalleeAddress)).ToArray()));
            nodes.AddRange(callees.Take(30).Select(e => new GraphNode("callee:" + Key(e.CalleeAddress), e.CalleeAddress,
                DisplayName(e.CalleeAddress, e.Callee), 2, new string[0])));
            callGraph.Display(nodes, "Callers  →  Selected function  →  Callees"
                + (callers.Count > 30 || callees.Count > 30 ? " · Up to 30 per side" : ""));
        }

        private void RenderFlowGraph()
        {
            var function = CurrentFunction();
            if (function == null)
            {
                flowGraph.Display(new GraphNode[0], "Select a function to see its control flow.");
                return;
            }
            var blocks = model.Blocks.Where(b => Key(b.FunctionAddress) == Key(function.Address)).Take(301).ToList();
            var byAddress = blocks.Take(300).GroupBy(b => Key(b.Address)).ToDictionary(g => g.Key, g => g.First());
            var depth = new Dictionary<string, int>();
            var queue = new Queue<string>();
            string root = Key(function.Address);
            if (byAddress.ContainsKey(root)) { depth[root] = 0; queue.Enqueue(root); }
            while (queue.Count > 0)
            {
                string address = queue.Dequeue();
                foreach (string target in byAddress[address].Targets.Select(Key))
                {
                    if (!byAddress.ContainsKey(target) || depth.ContainsKey(target)) continue;
                    depth[target] = depth[address] + 1;
                    queue.Enqueue(target);
                }
            }
            var nodes = byAddress.Select(item =>
            {
                InstructionInfo first;
                int column;
                string text = instructionIndex.TryGetValue(item.Key, out first) ? first.Mnemonic + " " + first.Operands : "Basic block";
                return new GraphNode(item.Key, item.Value.Address, text,
                    depth.TryGetValue(item.Key, out column) ? Math.Min(column, 8) : 0, item.Value.Targets.Select(Key).ToArray());
            }).ToList();
            flowGraph.Display(nodes, nodes.Count == 0 ? "No basic blocks were exported for this function."
                : FunctionName(function) + " · Double-click a block to jump" + (blocks.Count > 300 ? " · First 300 blocks" : ""));
        }
    }

    internal sealed class GraphNode
    {
        internal readonly string Id, Address, Label;
        internal readonly int Column;
        internal readonly string[] Targets;
        internal Rectangle Bounds;

        internal GraphNode(string id, string address, string label, int column, string[] targets)
        {
            Id = id;
            Address = address;
            Label = label;
            Column = column;
            Targets = targets;
        }
    }

    internal sealed class WorkspaceGraph : ScrollableControl
    {
        private List<GraphNode> nodes = new List<GraphNode>();
        private Dictionary<string, GraphNode> byId = new Dictionary<string, GraphNode>();
        private string caption = "";
        private Color nodeBorder, nodeFill, accent;
        internal event Action<string> Activated;

        internal WorkspaceGraph()
        {
            AutoScroll = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.StandardDoubleClick, true);
        }

        internal void SetPalette(Color border, Color fill, Color highlight)
        {
            nodeBorder = border;
            nodeFill = fill;
            accent = highlight;
            Invalidate();
        }

        internal void Display(IEnumerable<GraphNode> items, string message)
        {
            nodes = items.ToList();
            byId = nodes.ToDictionary(node => node.Id);
            caption = message;
            var rows = new Dictionary<int, int>();
            foreach (var node in nodes)
            {
                int row;
                rows.TryGetValue(node.Column, out row);
                node.Bounds = new Rectangle(16 + 235 * node.Column, 46 + 72 * row, 194, 51);
                rows[node.Column] = row + 1;
            }
            AutoScrollPosition = Point.Empty;
            AutoScrollMinSize = nodes.Count == 0 ? Size.Empty
                : new Size(nodes.Max(n => n.Bounds.Right) + 38, nodes.Max(n => n.Bounds.Bottom) + 24);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var arrow = new AdjustableArrowCap(5, 6))
            using (var edge = new Pen(accent, 1.4f) { CustomEndCap = arrow })
            using (var border = new Pen(nodeBorder))
            using (var fill = new SolidBrush(nodeFill))
            using (var text = new SolidBrush(ForeColor))
            using (var mint = new SolidBrush(accent))
            using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(caption, Font, text, 14, 13);
                foreach (var node in nodes)
                    foreach (string id in node.Targets)
                    {
                        GraphNode target;
                        if (!byId.TryGetValue(id, out target)) continue;
                        int y = node.Bounds.Top + 20, toY = target.Bounds.Top + 20;
                        if (node.Column == target.Column)
                            g.DrawBezier(edge, node.Bounds.Right, y, node.Bounds.Right + 34, y - 10,
                                target.Bounds.Right + 34, toY + 22, target.Bounds.Right, toY + 12);
                        else
                        {
                            bool right = node.Column < target.Column;
                            int x = right ? node.Bounds.Right : node.Bounds.Left;
                            int toX = right ? target.Bounds.Left : target.Bounds.Right;
                            int middle = (x + toX) / 2;
                            g.DrawBezier(edge, x, y, middle, y, middle, toY, toX, toY);
                        }
                    }
                foreach (var node in nodes)
                {
                    g.FillRectangle(fill, node.Bounds);
                    g.DrawRectangle(border, node.Bounds);
                    var label = new RectangleF(node.Bounds.X + 7, node.Bounds.Y + 5, node.Bounds.Width - 14, 21);
                    g.DrawString(node.Label ?? "", Font, text, label, format);
                    label.Y += 21;
                    g.DrawString(node.Address ?? "", Font, mint, label, format);
                }
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var point = new Point(e.X - AutoScrollPosition.X, e.Y - AutoScrollPosition.Y);
            var node = nodes.FirstOrDefault(item => item.Bounds.Contains(point));
            if (node != null && !String.IsNullOrEmpty(node.Address) && Activated != null) Activated(node.Address);
        }
    }
}
