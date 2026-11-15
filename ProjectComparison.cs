using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed partial class MainForm
    {
        private sealed class FunctionBody
        {
            internal FunctionInfo Function;
            internal string Fingerprint;
            internal Dictionary<string, ulong> Sites = new Dictionary<string, ulong>();
            internal Dictionary<ulong, string> Addresses = new Dictionary<ulong, string>();
        }

        private sealed class FunctionMatch
        {
            internal FunctionBody Target;
            internal bool CanTransfer;
            internal string Status;
        }

        private sealed class AnnotationTransfer
        {
            internal string Kind, Source, Target, Value, Status;
        }

        private sealed class ComparisonResult
        {
            internal List<AnnotationTransfer> Rows = new List<AnnotationTransfer>();
            internal DataTable Functions = Table(new[] { "Function", "Earlier address", "Current address", "Comparison" });
            internal int Identical, Changed, Review;
        }

        private async void CompareEarlierProject()
        {
            if (!CanEdit()) return;
            using (var picker = new OpenFileDialog { Title = "Choose an earlier Binary Atlas project", Filter = "Binary Atlas project (*.batlas)|*.batlas" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string path = picker.FileName;
                var active = model;
                var edits = workspaceEdits;
                ComparisonResult result;
                fileLoading = true;
                Enabled = false;
                UpdateAnalysisButton();
                try
                {
                    SetStatus("Comparing project analyses…");
                    result = await Task.Run(() =>
                    {
                        var earlier = ProjectSerializer().Deserialize<SavedWorkspace>(File.ReadAllText(path));
                        ValidateProject(earlier);
                        return CompareAnnotations(earlier, active, edits);
                    });
                }
                catch (Exception ex)
                {
                    if (!IsDisposed) SetStatus("Could not compare projects: " + ex.GetBaseException().Message);
                    return;
                }
                finally
                {
                    fileLoading = false;
                    if (!IsDisposed) { Enabled = true; UpdateAnalysisButton(); }
                }
                if (!IsDisposed && model == active) ShowComparison(result, Path.GetFileName(path));
            }
        }

        private static Dictionary<string, FunctionBody> CollectBodies(AnalysisModel source)
        {
            var instructions = source.Instructions.ToLookup(i => Key(i.FunctionAddress));
            var bodies = new Dictionary<string, FunctionBody>(StringComparer.Ordinal);
            using (var sha = SHA256.Create())
            {
                foreach (var function in source.Functions)
                {
                    string key = Key(function.Address);
                    if (function.External || key.Length == 0 || bodies.ContainsKey(key)) continue;
                    var body = new FunctionBody { Function = function };
                    bodies.Add(key, body);
                    ulong entry;
                    if (function.Size <= 0 || !Number(function.Address, out entry)) continue;
                    var text = new StringBuilder();
                    long count = 0;
                    ulong end = 0;
                    foreach (var instruction in instructions[key])
                    {
                        ulong address;
                        string bytes = (instruction.Bytes ?? "").Replace(" ", "").ToUpperInvariant();
                        if (!Number(instruction.Address, out address) || address < entry || bytes.Length == 0
                            || bytes.Length % 2 != 0 || bytes.Any(ch => !Uri.IsHexDigit(ch))) break;
                        ulong relative = address - entry;
                        uint length = (uint)bytes.Length / 2;
                        if ((count == 0 && relative != 0) || relative < end || relative > UInt64.MaxValue - length) break;
                        end = relative + length;
                        count += length;
                        body.Sites.Add(Key(instruction.Address), relative);
                        body.Addresses.Add(relative, instruction.Address);
                        text.Append(relative.ToString("x", CultureInfo.InvariantCulture)).Append(':').Append(bytes).Append('\n');
                    }
                    // Size is Ghidra's number of addresses in the body. A partial export cannot establish equality.
                    if (count == function.Size && body.Sites.Count == instructions[key].Count())
                        body.Fingerprint = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(text.ToString())));
                }
            }
            return bodies;
        }

        private static Dictionary<string, FunctionMatch> MatchFunctions(Dictionary<string, FunctionBody> before,
            Dictionary<string, FunctionBody> after, bool sameBinary, bool comparable)
        {
            var results = new Dictionary<string, FunctionMatch>();
            var used = new HashSet<FunctionBody>();
            var oldFingerprints = before.Values.Where(b => b.Fingerprint != null).ToLookup(b => b.Fingerprint);
            var newFingerprints = after.Values.Where(b => b.Fingerprint != null).ToLookup(b => b.Fingerprint);
            foreach (var row in before)
            {
                var match = new FunctionMatch { Status = "Needs review · no unique byte match" };
                results.Add(row.Key, match);
                FunctionBody target;
                if (sameBinary && after.TryGetValue(row.Key, out target))
                {
                    match.Target = target;
                    match.CanTransfer = true;
                    match.Status = "Same binary and address";
                }
                else if (comparable && row.Value.Fingerprint != null && oldFingerprints[row.Value.Fingerprint].Count() == 1
                    && newFingerprints[row.Value.Fingerprint].Count() == 1)
                {
                    match.Target = newFingerprints[row.Value.Fingerprint].First();
                    match.CanTransfer = true;
                    match.Status = "Identical instruction bytes · unique match";
                }
                if (match.Target != null && !used.Add(match.Target))
                {
                    match.Target = null;
                    match.CanTransfer = false;
                    match.Status = "Needs review · destination already matched";
                }
            }
            if (!comparable) return results;
            var oldNames = before.Values.Where(b => NamedFunction(b.Function.Name)).ToLookup(b => b.Function.Name);
            var newNames = after.Values.Where(b => NamedFunction(b.Function.Name)).ToLookup(b => b.Function.Name);
            foreach (var row in before)
            {
                var match = results[row.Key];
                string name = row.Value.Function.Name;
                if (match.Target != null || !NamedFunction(name) || oldNames[name].Count() != 1 || newNames[name].Count() != 1) continue;
                var target = newNames[name].First();
                if (!used.Add(target)) continue;
                match.Target = target;
                match.Status = row.Value.Fingerprint != null && target.Fingerprint != null && row.Value.Fingerprint != target.Fingerprint
                    ? "Changed instruction bytes · same original symbol" : "Needs review · symbol match only";
            }
            return results;
        }

        private static bool NamedFunction(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && !Regex.IsMatch(name,
                @"\A(?:(?:FUN|LAB|SUB|UNK|THUNK)_|(?:sub|loc|fcn|func|thunk)[._]?(?:0x)?[0-9a-f]+\z)", RegexOptions.IgnoreCase);
        }

        private static ComparisonResult CompareAnnotations(SavedWorkspace earlier, AnalysisModel active, WorkspaceEdits edits)
        {
            var source = earlier.Analysis;
            bool sameBinary = String.Equals(source.Hash, active.Hash, StringComparison.OrdinalIgnoreCase);
            bool comparable = source.Engine == "Ghidra" && active.Engine == "Ghidra"
                && source.Architecture == active.Architecture && source.Endianness == active.Endianness;
            var before = CollectBodies(source);
            var after = CollectBodies(active);
            var matches = MatchFunctions(before, after, sameBinary, comparable && !sameBinary);
            var sites = source.Instructions.Where(i => !String.IsNullOrEmpty(i.FunctionAddress))
                .GroupBy(i => Key(i.Address)).ToDictionary(g => g.Key, g => Key(g.First().FunctionAddress));
            var result = new ComparisonResult();
            result.Identical = matches.Values.Count(m => m.CanTransfer);
            result.Changed = matches.Values.Count(m => m.Status.StartsWith("Changed", StringComparison.Ordinal));
            result.Review = matches.Count - result.Identical - result.Changed;
            foreach (var entry in matches.OrderBy(row => row.Value.CanTransfer).ThenBy(row => before[row.Key].Function.Name))
            {
                var origin = before[entry.Key].Function;
                var match = entry.Value;
                result.Functions.Rows.Add(origin.Name, origin.Address, match.Target == null ? null : match.Target.Function.Address, match.Status);
            }
            foreach (var name in earlier.Edits.Names)
                result.Rows.Add(MakeTransfer("Name", name.Key, name.Value, sameBinary, before, matches, sites, edits));
            foreach (var comment in earlier.Edits.Comments)
                result.Rows.Add(MakeTransfer("Comment", comment.Key, comment.Value, sameBinary, before, matches, sites, edits));
            foreach (string bookmark in earlier.Edits.Bookmarks.Where(value => !String.IsNullOrWhiteSpace(value)).Distinct())
                result.Rows.Add(MakeTransfer("Bookmark", bookmark, bookmark, sameBinary, before, matches, sites, edits));
            return result;
        }

        private static AnnotationTransfer MakeTransfer(string kind, string location, string value, bool sameBinary,
            Dictionary<string, FunctionBody> bodies, Dictionary<string, FunctionMatch> matches,
            Dictionary<string, string> sites, WorkspaceEdits edits)
        {
            var row = new AnnotationTransfer { Kind = kind, Source = location, Value = value, Status = "Needs review · location did not map" };
            string key = Key(location), owner;
            FunctionMatch match;
            if (sameBinary)
            {
                row.Target = location;
                row.Status = "Same binary and address";
            }
            else if (matches.TryGetValue(key, out match))
            {
                if (match.CanTransfer) row.Target = match.Target.Function.Address;
                row.Status = match.Target == null || match.CanTransfer ? match.Status : match.Status + " · candidate " + match.Target.Function.Address;
            }
            else if (kind != "Name" && sites.TryGetValue(key, out owner) && matches.TryGetValue(owner, out match))
            {
                ulong relative;
                string mapped;
                if (match.CanTransfer && bodies[owner].Sites.TryGetValue(key, out relative) && match.Target.Addresses.TryGetValue(relative, out mapped))
                    row.Target = mapped;
                row.Status = row.Target == null && match.CanTransfer ? "Needs review · no corresponding instruction" : match.Status;
            }
            if (row.Target == null) return row;
            string targetKey = Key(row.Target);
            string existing;
            var target = kind == "Name" ? edits.Names : edits.Comments;
            bool exists = kind == "Bookmark" ? edits.Bookmarks.Any(b => Key(b) == targetKey) : target.TryGetValue(targetKey, out existing);
            if (exists)
            {
                row.Target = null;
                row.Status = "Already annotated in the current project";
            }
            return row;
        }

        private void ShowComparison(ComparisonResult comparison, string earlierName)
        {
            using (var dialog = new Form { Text = "Compare projects · " + earlierName, Size = new Size(940, 550),
                MinimumSize = new Size(650, 350), StartPosition = FormStartPosition.CenterParent, BackColor = Background,
                ForeColor = TextColor, Font = Font, Icon = Branding.AppIcon })
            {
                var grid = MakeGrid();
                grid.ReadOnly = false;
                var table = new DataTable();
                table.Columns.Add("Apply", typeof(bool));
                foreach (string label in new[] { "Kind", "Earlier location", "Destination", "Annotation", "Comparison" }) table.Columns.Add(label);
                table.Columns.Add("Row index", typeof(int));
                for (int i = 0; i < comparison.Rows.Count; i++)
                {
                    var row = comparison.Rows[i];
                    table.Rows.Add(false, row.Kind, row.Source, row.Target, row.Value, row.Status, i);
                }
                grid.DataBindingComplete += (sender, e) =>
                {
                    grid.Columns["Row index"].Visible = false;
                    foreach (DataGridViewColumn column in grid.Columns) column.ReadOnly = column.Name != "Apply";
                    grid.Columns["Apply"].FillWeight = 40;
                    grid.Columns["Comparison"].FillWeight = 165;
                };
                grid.CellBeginEdit += (sender, e) =>
                {
                    var row = (DataRowView)grid.Rows[e.RowIndex].DataBoundItem;
                    e.Cancel = comparison.Rows[(int)row["Row index"]].Target == null;
                };
                grid.DataSource = table;
                var summary = ViewLabel(String.Format("Earlier functions · {0} byte or address matches · {1} changed · {2} need review\n"
                    + "Check the annotations you want to transfer. Existing annotations are preserved.", comparison.Identical, comparison.Changed, comparison.Review), 51);
                summary.Dock = DockStyle.Top;
                var actions = Bar();
                actions.Dock = DockStyle.Bottom;
                ActionButton(actions, "Apply selected", () =>
                {
                    grid.EndEdit();
                    ((CurrencyManager)dialog.BindingContext[table]).EndCurrentEdit();
                    int applied = 0;
                    foreach (DataRow row in table.Rows)
                    {
                        var item = comparison.Rows[(int)row["Row index"]];
                        if (!(bool)row["Apply"] || item.Target == null) continue;
                        string key = Key(item.Target);
                        if (item.Kind == "Bookmark")
                        {
                            if (workspaceEdits.Bookmarks.Any(b => Key(b) == key)) continue;
                            workspaceEdits.Bookmarks.Add(item.Target);
                        }
                        else
                        {
                            var target = item.Kind == "Name" ? workspaceEdits.Names : workspaceEdits.Comments;
                            if (target.ContainsKey(key)) continue;
                            target.Add(key, item.Value);
                        }
                        applied++;
                    }
                    if (applied == 0) { summary.Text = "Check at least one transferable annotation."; return; }
                    RefreshViews();
                    SetStatus("Transferred " + applied + " annotations. Save the project to keep them.");
                    dialog.DialogResult = DialogResult.OK;
                });
                ActionButton(actions, "Close", () => dialog.DialogResult = DialogResult.Cancel);
                var functions = MakeGrid();
                functions.DataSource = comparison.Functions;
                var tabs = new TabControl { Dock = DockStyle.Fill, Font = Font };
                tabs.TabPages.Add(MakeToolTab("Annotation transfer", grid));
                tabs.TabPages.Add(MakeToolTab("Earlier functions", functions));
                dialog.Controls.Add(tabs);
                dialog.Controls.Add(summary);
                dialog.Controls.Add(actions);
                if (dialog.ShowDialog(this) != DialogResult.OK) SetStatus("Project comparison closed.");
            }
        }
    }
}
