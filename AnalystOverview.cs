using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed partial class MainForm
    {
        private const int OverviewPageSize = 8;
        private const int OverviewFunctionLimit = 900;
        private const string OverviewQuestion = "Write a plain-language code overview for someone new to this program. "
            + "Explain its likely purpose, the roles of the key functions, what the libraries and regions suggest, and how the pieces fit together. "
            + "Cite the evidence IDs. Separate observations from inferences and describe the limits of this sample.";
        private const string FunctionPageQuestion = "For each function listed, write its name, evidence ID, and a short explanation of its likely purpose. "
            + "Describe any observed inputs, outputs or side effects when the excerpt supports them. "
            + "Cover every function in this group. State when there is too little evidence to infer a purpose.";

        private FlowLayoutPanel overviewBar, analystPresets;
        private Label overviewGroup;
        private Button overviewBack, overviewNext;
        private List<FunctionInfo> overviewFunctions;
        private ILookup<string, InstructionInfo> overviewInstructions;
        private ILookup<string, CallEdgeInfo> overviewCalls;
        private int overviewPage;

        private void AddOverviewControls(Control pane)
        {
            overviewBar = Bar();
            overviewBar.Dock = DockStyle.Fill;
            overviewBack = MakeButton("Previous", PanelLight, TextColor, () => ShowOverviewPage(overviewPage - 1));
            overviewNext = MakeButton("Next", PanelLight, TextColor, () => ShowOverviewPage(overviewPage + 1));
            overviewGroup = ViewLabel("", 31);
            overviewGroup.Dock = DockStyle.None;
            overviewGroup.AutoSize = true;
            overviewGroup.Margin = new Padding(4, 13, 2, 0);
            overviewBar.Controls.Add(overviewBack);
            overviewBar.Controls.Add(overviewNext);
            overviewBar.Controls.Add(overviewGroup);
            pane.Controls.Add(overviewBar);
            overviewBar.Visible = false;
        }

        private void OpenAnalystOverview()
        {
            if (model == null) { SetStatus("Open a binary or project to prepare an AI overview."); return; }
            if (analysisRunning || fileLoading) { SetStatus("Wait for the current analysis or file operation to finish."); return; }
            if (analystRequest != null) { SetStatus("Wait for the current AI request or cancel it in AI Analyst."); return; }
            overviewFunctions = model.Functions.Where(function => !function.External).ToList();
            overviewInstructions = model.Instructions.Where(row => !String.IsNullOrEmpty(row.FunctionAddress))
                .ToLookup(row => Key(row.FunctionAddress));
            overviewCalls = model.CallEdges.Where(row => !String.IsNullOrEmpty(row.CallerAddress))
                .ToLookup(row => Key(row.CallerAddress));
            SelectTab(analystPageIndex);
            ShowOverviewPage(0);
        }

        private void CloseAnalystOverview()
        {
            overviewBar.Visible = false;
            analystPresets.Visible = true;
            overviewFunctions = null;
            overviewInstructions = null;
            overviewCalls = null;
        }

        private void ShowOverviewPage(int page)
        {
            if (overviewFunctions == null) return;
            if (analystRequest != null) { analystStatus.Text = "Wait for the current answer or cancel the request before changing groups."; return; }
            int pages = (overviewFunctions.Count + OverviewPageSize - 1) / OverviewPageSize;
            if (page < 0 || page > pages) return;
            overviewPage = page;
            analystPresets.Visible = false;
            overviewBar.Visible = true;
            overviewBack.Enabled = page > 0;
            overviewNext.Enabled = page < pages;
            overviewGroup.Text = page == 0 ? "Program summary" : "Functions " + page + " of " + pages;

            var evidence = new List<EvidenceHit>();
            var context = new StringBuilder();
            context.AppendLine("Program: " + EvidenceExcerpt(model.Name ?? "", null));
            context.AppendLine("Format: " + model.Format + " | Architecture: " + model.Architecture + " | Engine: " + model.Engine);
            if (!String.IsNullOrWhiteSpace(model.EngineMessage)) context.AppendLine(model.EngineMessage);
            context.AppendLine("Exported: " + overviewFunctions.Count + " local functions, " + model.Imports.Count + " imports, "
                + model.Exports.Count + " exports, " + model.Strings.Count + " strings, " + (model.Sections.Count + model.Segments.Count) + " regions.");
            if (model.Engine != "Ghidra") context.AppendLine("Built-in preview only. Function boundaries are provisional.");
            if (model.ResultsLimited) context.AppendLine("Ghidra export limits were reached. Some functions or evidence may be missing.");
            if (page == 0) AppendProgramOverview(context, evidence);
            else
            {
                int start = (page - 1) * OverviewPageSize;
                context.AppendLine("Function group " + page + " of " + pages + " in export order.");
                foreach (var function in overviewFunctions.Skip(start).Take(OverviewPageSize)) AppendOverviewFunction(context, evidence, function);
            }

            analystAnswer.Text = "Review the context preview and choose Send to generate this overview.";
            analystHasAnswer = false;
            ClearAnalystCitations();
            SetAnalystEvidence(evidence, context.ToString(), true);
            SetAnalystQuestion(page == 0 ? OverviewQuestion : FunctionPageQuestion);
            analystStatus.Text = "Review the excerpt, then choose Send to share this group with OpenAI.";
        }

        private void AppendProgramOverview(StringBuilder context, List<EvidenceHit> evidence)
        {
            context.AppendLine("Program summary. The component lists and function bodies are samples.");
            var entry = model.EntryPoint.HasValue ? Hex(model.EntryPoint.Value) : null;
            if (entry != null) context.AppendLine("Executable entry point: " + entry);
            var selected = overviewFunctions.OrderByDescending(function => entry != null && Key(function.Address) == Key(entry))
                .ThenByDescending(function => model.Engine == "Ghidra" && !String.IsNullOrWhiteSpace(function.Pseudocode))
                .ThenByDescending(function => NamedFunction(FunctionName(function)))
                .ThenByDescending(function => overviewCalls[Key(function.Address)].Count()).Take(5).ToArray();
            foreach (var function in selected) AppendOverviewFunction(context, evidence, function);

            foreach (var group in model.Imports.GroupBy(item => item.Library, StringComparer.OrdinalIgnoreCase).OrderByDescending(group => group.Count()).Take(8))
            {
                var first = group.First();
                var names = group.Take(5).Select(item => item.Symbol);
                evidence.Add(new EvidenceHit { Kind = "Import library", View = 5,
                    Text = Bound((group.Key ?? "Unknown library") + " · " + group.Count() + " imports · " + String.Join(", ", names), 180),
                    SymbolText = first.Library + " · " + first.Symbol });
            }
            foreach (string symbol in model.Exports.Take(6))
                evidence.Add(new EvidenceHit { Kind = "Export", View = 5, Text = Bound(symbol ?? "", 140), SymbolText = symbol });
            foreach (var region in model.Sections.Concat(model.Segments).OrderByDescending(region => region.Executable).Take(8))
                evidence.Add(new EvidenceHit { Kind = "Region", View = HexPage, Address = Hex(region.Address),
                    Text = Bound(region.Name + " · " + region.Permissions + " · " + FormatSize(region.VirtualSize), 140) });
            var stringAddresses = new HashSet<string>(selected.SelectMany(function => overviewInstructions[Key(function.Address)].Take(32))
                .SelectMany(row => outgoing[Key(row.Address)]).Select(reference => Key(reference.To)));
            foreach (var item in model.Strings.Where(item => item.Address.HasValue && stringAddresses.Contains(Key(Hex(item.Address.Value)))).Take(6))
                evidence.Add(new EvidenceHit { Kind = "Referenced string", View = XrefPage, Address = Hex(item.Address.Value),
                    Offset = item.Offset, Text = Bound(item.Value ?? "", 180) });
        }

        private void AppendOverviewFunction(StringBuilder context, List<EvidenceHit> evidence, FunctionInfo function)
        {
            string key = Key(function.Address);
            var hit = new EvidenceHit { Kind = "Function", View = 2, Address = function.Address, Text = EvidenceExcerpt(FunctionName(function) ?? "", null) };
            var details = new StringBuilder();
            if (!String.IsNullOrWhiteSpace(function.Signature)) details.AppendLine(EvidenceExcerpt(function.Signature, null));
            var calls = overviewCalls[key].Take(6).Select(edge => DisplayName(edge.CalleeAddress, edge.Callee)).ToArray();
            if (calls.Length != 0) details.AppendLine("Calls: " + EvidenceExcerpt(String.Join(", ", calls), null));
            if (model.Engine == "Ghidra" && !String.IsNullOrWhiteSpace(function.Pseudocode))
                details.AppendLine("Pseudocode excerpt:").AppendLine(Bound(function.Pseudocode.Trim(), 650));
            else
            {
                var listing = overviewInstructions[key].Take(6).Select(row => EvidenceExcerpt(row.Mnemonic + " " + row.Operands, null)).ToArray();
                if (listing.Length != 0) details.AppendLine("Instructions: " + String.Join(" | ", listing));
                else details.AppendLine("No body excerpt available.");
            }
            evidence.Add(hit);
            context.AppendLine().Append("Function E").Append(evidence.Count).Append(" · ").AppendLine(hit.Text)
                .AppendLine(Bound(details.ToString().TrimEnd(), OverviewFunctionLimit));
        }
    }
}
