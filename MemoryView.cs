using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed class MemorySymbol
    {
        public string Name { get; set; }
        public string Address { get; set; }
        public long? FileOffset { get; set; }
    }

    public sealed partial class MainForm
    {
        private const int MemoryResultLimit = 200;
        private const int MemoryPreviewLimit = 96;
        private int memoryPageIndex, analystPageIndex;
        private string memoryAnalystQuestion;
        private TextBox memoryQuery;
        private ComboBox memoryMode;
        private DataGridView memoryGrid;
        private RichTextBox memoryPreview;
        private Label memoryStatus, memoryHeading;
        private Button memorySearch;
        private AnalysisModel memoryModel;

        private sealed class MemoryMatch
        {
            public string Kind;
            public string Name;
            public string Address;
            public long? Offset;
            public SectionInfo Region;
        }

        private Panel CreateMemoryPage()
        {
            var page = Page("Memory");
            var bar = Bar();
            memoryQuery = Input(255);
            memoryQuery.MaxLength = 8192;
            memoryQuery.AccessibleName = "Memory query";
            memoryQuery.KeyDown += (sender, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                SearchMemory();
            };
            memoryMode = ThemeCombo(154, new Padding(6, 9, 3, 0));
            memoryMode.Items.AddRange(new object[] { "Name or string", "Virtual address", "File offset", "Hex byte sequence" });
            memoryMode.SelectedIndex = 0;
            memorySearch = MakeButton("Find", Mint, Background, SearchMemory);
            bar.Controls.Add(memoryQuery);
            bar.Controls.Add(memoryMode);
            bar.Controls.Add(memorySearch);
            ActionButton(bar, "Show map", ShowMemoryMap);

            memoryStatus = ViewLabel("Search by name, address, file offset, or exact bytes.", 28);
            var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(760, 430),
                Orientation = Orientation.Horizontal, SplitterDistance = 246, SplitterWidth = 8 };
            memoryGrid = MakeGrid();
            memoryGrid.SelectionChanged += (sender, e) => ShowMemoryPreview();
            memoryGrid.CellDoubleClick += (sender, e) => { if (e.RowIndex >= 0) OpenMemoryLocation(HexPage); };
            split.Panel1.Controls.Add(memoryGrid);
            memoryHeading = ViewLabel("Selected location", 28);
            memoryPreview = Editor(true);
            var inspect = Bar();
            ActionButton(inspect, "Open hex", () => OpenMemoryLocation(HexPage));
            ActionButton(inspect, "References", () => OpenMemoryLocation(XrefPage));
            ActionButton(inspect, "Ask AI analyst", AskAboutMemory);
            split.Panel2.Controls.Add(memoryPreview);
            split.Panel2.Controls.Add(inspect);
            split.Panel2.Controls.Add(memoryHeading);
            page.Controls.Add(split);
            page.Controls.Add(memoryStatus);
            page.Controls.Add(bar);
            return page;
        }

        private static SectionInfo RegionAtAddress(AnalysisModel source, ulong address)
        {
            return source.Sections.Concat(source.Segments)
                .FirstOrDefault(r => address >= r.Address && Math.Max(r.VirtualSize, r.FileSize) > 0
                    && address - r.Address < (ulong)Math.Max(r.VirtualSize, r.FileSize));
        }

        private static SectionInfo RegionAtOffset(AnalysisModel source, long offset)
        {
            return source.Sections.Concat(source.Segments).FirstOrDefault(r =>
                r.Offset >= 0 && offset >= r.Offset && offset - r.Offset < r.FileSize);
        }

        private static long? MappedOffset(AnalysisModel source, SectionInfo region, ulong address)
        {
            if (region == null || region.Offset < 0 || region.Offset >= source.Size || address < region.Address) return null;
            ulong relative = address - region.Address;
            long available = Math.Min(region.FileSize, source.Size - region.Offset);
            return available > 0 && relative < (ulong)available ? region.Offset + (long)relative : (long?)null;
        }

        private MemoryMatch AtAddress(AnalysisModel source, string kind, string name, string address, long? offset)
        {
            ulong value;
            var region = Number(address, out value) ? RegionAtAddress(source, value) : null;
            if (offset.HasValue && (offset < 0 || offset >= source.Size)) offset = null;
            return new MemoryMatch { Kind = kind, Name = name, Address = address, Region = region,
                Offset = offset ?? MappedOffset(source, region, value) };
        }

        private MemoryMatch AtOffset(AnalysisModel source, string kind, string name, long offset)
        {
            var region = RegionAtOffset(source, offset);
            return new MemoryMatch { Kind = kind, Name = name, Offset = offset, Region = region,
                Address = region == null ? null : Hex(region.Address + (ulong)(offset - region.Offset)) };
        }

        private IEnumerable<MemoryMatch> MemoryRegions(AnalysisModel source)
        {
            foreach (var region in source.Sections.Concat(source.Segments))
            {
                if (Math.Max(region.VirtualSize, region.FileSize) <= 0) continue;
                yield return new MemoryMatch { Kind = region.Kind, Name = region.Name, Region = region,
                    Address = Hex(region.Address), Offset = MappedOffset(source, region, region.Address) };
            }
            if (source.Sections.Count == 0 && source.Segments.Count == 0 && source.Size > 0)
                yield return AtOffset(source, "File", "Raw file bytes", 0);
        }

        private void ShowMemoryMap()
        {
            if (model == null) { memoryStatus.Text = "Open a binary to inspect its memory map."; return; }
            if (!memorySearch.Enabled) return;
            memoryModel = model;
            var matches = MemoryRegions(model).ToList();
            BindMemory(matches);
            memoryStatus.Text = matches.Count + " regions · R/W/X and addresses come from the file's static layout.";
        }

        private void EnsureMemoryMap()
        {
            if (memoryModel != model) ShowMemoryMap();
        }

        private static bool Includes(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private IEnumerable<MemoryMatch> MatchNames(AnalysisModel source, string query)
        {
            foreach (var item in MemoryRegions(source))
                if (Includes(item.Name, query)) yield return item;
            foreach (var item in source.Functions)
                if (Includes(FunctionName(item), query) || Includes(item.Name, query))
                    yield return AtAddress(source, "Function", FunctionName(item), item.Address, null);
            foreach (var item in source.MemorySymbols)
                if (Includes(item.Name, query)) yield return AtAddress(source, "Label", item.Name, item.Address, item.FileOffset);
            foreach (var item in source.Strings)
                if (Includes(item.Value, query))
                    yield return AtAddress(source, "String", Bound(item.Value, 220), item.Address.HasValue ? Hex(item.Address.Value) : null, item.Offset);
        }

        private async void SearchMemory()
        {
            if (!memorySearch.Enabled) return;
            var source = model;
            if (source == null) { memoryStatus.Text = "Open a binary before searching."; return; }
            string query = memoryQuery.Text.Trim();
            if (query.Length == 0) { ShowMemoryMap(); return; }
            memorySearch.Enabled = false;
            try
            {
                var matches = new List<MemoryMatch>();
                ulong value;
                switch (memoryMode.SelectedIndex)
                {
                    case 0:
                        matches.AddRange(MatchNames(source, query).Take(MemoryResultLimit + 1));
                        break;
                    case 1:
                        var symbol = source.MemorySymbols.FirstOrDefault(s => Key(s.Address) == Key(query));
                        bool numeric = Number(query, out value);
                        if (!numeric && symbol == null && !instructionIndex.ContainsKey(Key(query)) && !functionIndex.ContainsKey(Key(query)))
                            throw new ArgumentException("Enter a hexadecimal virtual address.");
                        if ((numeric && RegionAtAddress(source, value) != null) || instructionIndex.ContainsKey(Key(query))
                            || functionIndex.ContainsKey(Key(query)) || symbol != null)
                        {
                            InstructionInfo instruction;
                            long? mapped = instructionIndex.TryGetValue(Key(query), out instruction) ? instruction.FileOffset
                                : symbol == null ? null : symbol.FileOffset;
                            matches.Add(AtAddress(source, "Address", symbol == null ? query : symbol.Name, query, mapped));
                        }
                        break;
                    case 2:
                        if (!Number(query, out value) || value >= (ulong)source.Size)
                            throw new ArgumentException("Enter a hexadecimal file offset within the binary.");
                        matches.Add(AtOffset(source, "File offset", Hex(value), (long)value));
                        break;
                    case 3:
                        if (String.IsNullOrEmpty(source.Path)) throw new IOException("Locate the original binary to search its bytes.");
                        byte[] bytes = ParseHexQuery(query);
                        memoryStatus.Text = "Searching the binary’s bytes…";
                        var offsets = await Task.Run(() => FindBytes(source.Path, bytes));
                        if (IsDisposed || source != model) return;
                        foreach (long offset in offsets.Take(MemoryResultLimit + 1))
                            matches.Add(AtOffset(source, "Bytes", Bound(query, 120), offset));
                        break;
                }
                memoryModel = source;
                BindMemory(matches.Take(MemoryResultLimit));
                memoryStatus.Text = matches.Count > MemoryResultLimit ? "Showing the first " + MemoryResultLimit + " matches."
                    : matches.Count == 0 ? "No matches in the available memory map and analysis. Try a different name or search by address."
                    : matches.Count + " matches · Double-click a row to inspect its bytes.";
            }
            catch (Exception ex)
            {
                if (!IsDisposed && source == model)
                {
                    BindMemory(new MemoryMatch[0]);
                    memoryStatus.Text = ex.GetBaseException().Message;
                }
            }
            finally { if (!IsDisposed) memorySearch.Enabled = true; }
        }

        private static byte[] ParseHexQuery(string query)
        {
            string hex = Regex.Replace(query, @"\s+", "");
            if (hex.Length < 2 || hex.Length > 8192 || hex.Length % 2 != 0 || !Regex.IsMatch(hex, @"\A[0-9A-Fa-f]+\z"))
                throw new ArgumentException("Enter up to 4096 bytes as hex pairs, for example 4D 5A.");
            return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
        }

        private void BindMemory(IEnumerable<MemoryMatch> matches)
        {
            var table = Table(new[] { "Kind", "Name", "Address", "File offset", "Region", "R/W/X" });
            table.Columns.Add("Match", typeof(MemoryMatch));
            foreach (var match in matches)
                table.Rows.Add(match.Kind, match.Name, match.Address, match.Offset.HasValue ? Hex((ulong)match.Offset.Value) : "—",
                    match.Region == null ? "—" : match.Region.Name, match.Region == null ? "—" : match.Region.Permissions, match);
            memoryGrid.DataSource = table;
            memoryGrid.Columns["Match"].Visible = false;
            SetColumnWidth(memoryGrid, "Name", 200);
            ShowMemoryPreview();
        }

        private MemoryMatch SelectedMemory()
        {
            var row = memoryGrid.CurrentRow;
            var data = row == null ? null : row.DataBoundItem as DataRowView;
            return data == null ? null : data["Match"] as MemoryMatch;
        }

        private void ShowMemoryPreview()
        {
            var match = SelectedMemory();
            memoryHeading.Text = match == null ? "Selected location" : Bound(match.Kind + " · " + match.Name, 100);
            if (match == null || model == null) { memoryPreview.Clear(); return; }
            memoryPreview.Text = DescribeMemory(match);
        }

        private string DescribeMemory(MemoryMatch match)
        {
            var text = new StringBuilder();
            text.AppendLine("Match: " + match.Kind + " · " + match.Name);
            text.AppendLine("Virtual address: " + (match.Address ?? "Unmapped"));
            text.AppendLine("File offset: " + (match.Offset.HasValue ? Hex((ulong)match.Offset.Value) : "None"));
            if (match.Region != null)
                text.AppendLine("Region: " + match.Region.Name + " | Address: " + Hex(match.Region.Address) + " | Size: "
                    + FormatSize(match.Region.VirtualSize) + " | " + match.Region.Permissions);
            if (!match.Offset.HasValue) return text.AppendLine("This location has no known backing bytes in the file.").ToString();
            if (String.IsNullOrEmpty(model.Path)) return text.AppendLine("Locate the original binary to read bytes.").ToString();
            try
            {
                using (var input = new BinaryInput(model.Path))
                {
                    long offset = match.Offset.Value;
                    if (input.Length != model.Size || offset >= input.Length)
                        return text.AppendLine("The original file is unavailable or its size changed.").ToString();
                    var buffer = new byte[MemoryPreviewLimit];
                    int length = input.Read(offset, buffer, buffer.Length);
                    text.AppendLine().AppendLine("File bytes");
                    for (int i = 0; i < length; i += 16)
                        text.AppendLine(Hex((ulong)(offset + i)) + "  "
                            + BitConverter.ToString(buffer, i, Math.Min(16, length - i)).Replace('-', ' '));
                }
            }
            catch (IOException) { text.AppendLine("File bytes could not be read."); }
            catch (UnauthorizedAccessException) { text.AppendLine("File bytes could not be read."); }
            return text.ToString();
        }

        private void OpenMemoryLocation(int view)
        {
            var match = SelectedMemory();
            if (match == null) return;
            if (view == XrefPage && String.IsNullOrEmpty(match.Address)) { memoryStatus.Text = "This match has no mapped address."; return; }
            Jump(match.Address, match.Offset, view);
        }

        private void AskAboutMemory()
        {
            var match = SelectedMemory();
            if (match == null) { memoryStatus.Text = "Select a match before asking the analyst."; return; }
            if (match.Address != null || match.Offset.HasValue) SetLocation(match.Address, match.Offset);
            SelectTab(analystPageIndex);
            var excerpt = "Local memory search evidence (static file)" + Environment.NewLine + DescribeMemory(match);
            var hit = new EvidenceHit { Kind = "Memory " + match.Kind, Text = EvidenceExcerpt(match.Name ?? "", null),
                Address = match.Address, Offset = match.Offset, View = HexPage };
            CaptureAnalystSelection(hit, excerpt);
            analystQuestion.Text = String.IsNullOrWhiteSpace(memoryAnalystQuestion)
                ? "Explain this memory match, cite its virtual address and file offset when known, and describe what its references and bytes establish."
                : memoryAnalystQuestion;
            analystStatus.Text = "Review the selected memory preview before sending.";
            analystQuestion.Focus();
        }

        private void FindMemoryForQuestion()
        {
            if (model == null) { analystStatus.Text = "Open a binary first."; return; }
            if (!memorySearch.Enabled) { analystStatus.Text = "A memory search is already running."; return; }
            string question = analystQuestion.Text.Trim();
            memoryAnalystQuestion = question;
            SelectTab(memoryPageIndex);
            var address = Regex.Match(question, @"\b(file:)?0x[0-9a-fA-F]+\b", RegexOptions.IgnoreCase);
            var quoted = Regex.Match(question, "\"([^\"]+)\"");
            if (address.Success)
            {
                memoryMode.SelectedIndex = address.Groups[1].Success ? 2 : 1;
                memoryQuery.Text = address.Value.Substring(address.Groups[1].Length);
            }
            else if (quoted.Success)
            {
                memoryMode.SelectedIndex = 0;
                memoryQuery.Text = quoted.Groups[1].Value;
            }
            else
            {
                memoryQuery.Focus();
                memoryStatus.Text = "Enter a symbol or string to search, then select a match and choose Ask AI analyst.";
                return;
            }
            SearchMemory();
        }

        private Label ViewLabel(string text, int height)
        {
            return new Label { Text = text, Height = height, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Muted, Padding = new Padding(2, 0, 0, 0), AutoEllipsis = true };
        }

        private Control ViewPane(string title, Control content)
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = SurfaceColor, Padding = new Padding(8, 0, 8, 7) };
            var heading = ViewLabel(title, 34);
            heading.ForeColor = TextColor;
            heading.Font = new Font("Segoe UI Semibold", 10);
            panel.Controls.Add(content);
            panel.Controls.Add(heading);
            return panel;
        }

        private void AddGridView(Panel page, DataGridView grid, string hint)
        {
            page.Controls.Add(grid);
            page.Controls.Add(ViewLabel(hint, 30));
        }

        private static void SetColumnWidth(DataGridView grid, string name, float weight)
        {
            var column = grid.Columns[name];
            if (column != null) column.FillWeight = weight;
        }

        private void ResetMemory()
        {
            memoryModel = null;
            memoryAnalystQuestion = null;
            memoryQuery.Clear();
            BindMemory(new MemoryMatch[0]);
            memoryStatus.Text = "Search by name, address, file offset, or exact bytes.";
        }
    }
}
