using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed partial class MainForm
    {
        private TabControl codeTabs, detailTabs, browserTabs;
        private TabPage listingTab, decompilerTab;
        private TextBox functionFilter;
        private readonly List<int> visibleFunctions = new List<int>();
        private readonly Dictionary<int, TabPage> workbenchTabs = new Dictionary<int, TabPage>();
        private readonly HashSet<int> detailViews = new HashSet<int>();
        private bool switchingTabs;

        private void BuildUi()
        {
            views.AddRange(new[] { CreateOverview(), CreateDisassembly(), CreateFunctions(), CreateStrings(),
                CreateSections(), CreateImports(), CreateCallGraph(), CreateIndicators(), CreateNotes() });
            AddWorkspaceViews();
            analystPageIndex = views.Count;
            views.Add(CreateAnalystPage());
            memoryPageIndex = views.Count;
            views.Add(CreateMemoryPage());
            settingsPageIndex = views.Count;
            views.Add(CreateSettingsPage());
            guidePageIndex = views.Count;
            views.Add(CreateGuidePage());

            browserTabs = new DockTabs { Dock = DockStyle.Fill, Font = Font };
            codeTabs = new DockTabs { Dock = DockStyle.Fill, Font = Font };
            detailTabs = new DockTabs { Dock = DockStyle.Fill, Font = Font };
            browserTabs.TabPages.Add(MakeToolTab("Functions", CreateFunctionBrowser()));
            browserTabs.TabPages.Add(MakeViewTab(4, "Sections"));
            browserTabs.TabPages.Add(MakeViewTab(0, "Program"));
            listingTab = MakeViewTab(1, "Listing");
            codeTabs.TabPages.Add(listingTab);
            codeTabs.TabPages.Add(MakeViewTab(HexPage, "Hex"));
            codeTabs.TabPages.Add(MakeViewTab(FlowPage, "Control flow"));
            decompilerTab = MakeViewTab(2, "Decompiler");
            detailTabs.TabPages.Add(decompilerTab);
            foreach (int index in new[] { XrefPage, 3, memoryPageIndex, SearchPage, 5, 6, TypesPage, 7, 8, analystPageIndex, settingsPageIndex })
            {
                detailViews.Add(index);
                detailTabs.TabPages.Add(MakeViewTab(index, views[index].Text));
            }
            detailViews.Add(guidePageIndex);
            detailTabs.TabPages.Add(MakeViewTab(guidePageIndex, "Guide"));

            var editors = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1070, 720),
                Orientation = Orientation.Horizontal, SplitterWidth = 5, SplitterDistance = 365,
                Panel1MinSize = 160, Panel2MinSize = 165, BackColor = Line };
            editors.Panel1.Controls.Add(codeTabs);
            editors.Panel2.Controls.Add(detailTabs);
            var dock = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1300, 730), SplitterWidth = 5,
                SplitterDistance = 249, Panel1MinSize = 155, Panel2MinSize = 665, BackColor = Line };
            dock.Panel1.Controls.Add(browserTabs);
            dock.Panel2.Controls.Add(editors);

            var menu = CreateMenu();
            MainMenuStrip = menu;
            var toolbar = CreateWorkbenchToolbar();
            var statusStrip = new StatusStrip { BackColor = PanelLight, ForeColor = TextColor, SizingGrip = false };
            status = new ToolStripStatusLabel("Ready") { ForeColor = Muted, Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            fileTitle = new Label { Text = "No binary open", Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = TextColor,
                TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(7, 0, 0, 0) };
            statusStrip.Items.Add(status);
            var fileBar = new Panel { Dock = DockStyle.Top, Height = 24, BackColor = SurfaceColor };
            fileBar.Controls.Add(fileTitle);

            Controls.Add(dock);
            Controls.Add(fileBar);
            Controls.Add(toolbar);
            Controls.Add(menu);
            Controls.Add(statusStrip);

            foreach (var tabs in new[] { browserTabs, codeTabs, detailTabs })
                tabs.SelectedIndexChanged += (sender, e) =>
                {
                    if (switchingTabs || tabs.SelectedTab == null) return;
                    if (tabs.SelectedTab == decompilerTab) SyncVisibleView(2);
                    else if (tabs.SelectedTab.Tag is int) SyncVisibleView((int)tabs.SelectedTab.Tag);
                };
            SelectTab(1);
            UpdateDecompiler();
        }

        private TabPage MakeToolTab(string text, Control content)
        {
            var tab = new TabPage(text) { BackColor = Background, ForeColor = TextColor, Padding = new Padding(3) };
            content.Dock = DockStyle.Fill;
            tab.Controls.Add(content);
            return tab;
        }

        private TabPage MakeViewTab(int index, string title)
        {
            var tab = MakeToolTab(title, views[index]);
            tab.Tag = index;
            workbenchTabs.Add(index, tab);
            return tab;
        }

        private void SelectTab(int index)
        {
            if (index < 0 || index >= views.Count) return;
            switchingTabs = true;
            try
            {
                var tab = workbenchTabs[index];
                ((TabControl)tab.Parent).SelectedTab = tab;
                if (index == 1 && !detailViews.Contains(visibleView))
                    detailTabs.SelectedTab = decompilerTab;
            }
            finally { switchingTabs = false; }
            SyncVisibleView(index);
        }

        private Control CreateFunctionBrowser()
        {
            var pane = new Panel { BackColor = SurfaceColor };
            functionFilter = Input(180);
            functionFilter.Dock = DockStyle.Top;
            functionFilter.AccessibleName = "Filter functions";
            functionFilter.TextChanged += (sender, e) => RefreshFunctionBrowser();
            var filter = new Panel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(4, 0, 4, 2) };
            filter.Controls.Add(functionFilter);
            filter.Controls.Add(ViewLabel("Filter by address or name", 22));
            pane.Controls.Add(functionList);
            pane.Controls.Add(filter);
            return pane;
        }

        private void RefreshFunctionBrowser()
        {
            if (functionList == null || functionFilter == null) return;
            bool previous = syncing;
            syncing = true;
            functionList.BeginUpdate();
            try
            {
                visibleFunctions.Clear();
                functionList.Items.Clear();
                if (model == null) return;
                string filter = functionFilter.Text.Trim();
                for (int i = 0; i < model.Functions.Count; i++)
                {
                    var function = model.Functions[i];
                    string row = function.Address + "  " + FunctionName(function) + (function.External ? " [external]" : "");
                    if (row.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    visibleFunctions.Add(i);
                    functionList.Items.Add(row);
                }
                var selected = CurrentFunction();
                if (selected != null)
                {
                    int index;
                    if (functionIndex.TryGetValue(Key(selected.Address), out index))
                        functionList.SelectedIndex = visibleFunctions.IndexOf(index);
                }
            }
            finally
            {
                functionList.EndUpdate();
                syncing = previous;
            }
        }

        private MenuStrip CreateMenu()
        {
            var menu = new MenuStrip { Dock = DockStyle.Top, BackColor = PanelLight, ForeColor = TextColor };
            menu.Renderer = new WorkbenchMenuRenderer(this);
            var file = MenuGroup(menu, "&File");
            MenuAction(file, "Open binary…", OpenBinary, Keys.Control | Keys.O);
            MenuAction(file, "Open project…", OpenProject, Keys.Control | Keys.Shift | Keys.O);
            MenuAction(file, "Save project…", SaveProject, Keys.Control | Keys.S);
            MenuAction(file, "Compare earlier project…", CompareEarlierProject);
            MenuAction(file, "Export report…", ExportReport);
            file.DropDownItems.Add(new ToolStripSeparator());
            MenuAction(file, "Exit", Close);

            var analysis = MenuGroup(menu, "&Analysis");
            MenuAction(analysis, "Analyze with Ghidra", RunGhidra, Keys.F5);
            MenuAction(analysis, "Full Ghidra analysis", RunFullGhidra);
            MenuAction(analysis, "Rename function", RenameFunction, Keys.F2);
            MenuAction(analysis, "Comment at address", EditComment);
            MenuAction(analysis, "Types && signatures", () => SelectTab(TypesPage));

            var navigation = MenuGroup(menu, "&Navigation");
            MenuAction(navigation, "Go to address", () => addressBox.Focus(), Keys.Control | Keys.G);
            MenuAction(navigation, "Back", () => History(back, forward), Keys.Alt | Keys.Left);
            MenuAction(navigation, "Forward", () => History(forward, back), Keys.Alt | Keys.Right);
            MenuAction(navigation, "Bookmarks", ShowBookmarks);

            var search = MenuGroup(menu, "&Search");
            MenuAction(search, "Search project or bytes", () => { SelectTab(SearchPage); queryBox.Focus(); }, Keys.Control | Keys.F);
            MenuAction(search, "Memory search", () => SelectTab(memoryPageIndex));

            var graph = MenuGroup(menu, "&Graph");
            MenuAction(graph, "Control flow", () => SelectTab(FlowPage));
            MenuAction(graph, "Call graph", () => SelectTab(6));

            var view = MenuGroup(menu, "&Window");
            MenuAction(view, "Functions", () => browserTabs.SelectedIndex = 0);
            MenuAction(view, "Listing", () => SelectTab(1));
            MenuAction(view, "Decompiler", () => SelectTab(2));
            foreach (int index in new[] { HexPage, XrefPage, 3, 4, 5, 0, 7, 8 })
            {
                int target = index;
                MenuAction(view, views[target].Text.Replace("&", "&&"), () => SelectTab(target));
            }

            var tools = MenuGroup(menu, "&Tools");
            MenuAction(tools, "AI Analyst", () => SelectTab(analystPageIndex), Keys.Control | Keys.Shift | Keys.A);
            MenuAction(tools, "AI code overview", OpenAnalystOverview);
            var guide = MenuGroup(menu, "G&uide");
            guide.Click += (sender, e) => SelectTab(guidePageIndex);
            var settings = MenuGroup(menu, "Se&ttings");
            settings.Click += (sender, e) => SelectTab(settingsPageIndex);
            return menu;
        }

        private ToolStripMenuItem MenuGroup(MenuStrip menu, string label)
        {
            var group = new ToolStripMenuItem(label) { ForeColor = TextColor };
            group.DropDown.BackColor = SurfaceColor;
            group.DropDown.ForeColor = TextColor;
            menu.Items.Add(group);
            return group;
        }

        private void MenuAction(ToolStripMenuItem group, string label, Action action, Keys shortcut = Keys.None)
        {
            var item = new ToolStripMenuItem(label) { ForeColor = TextColor, ShortcutKeys = shortcut };
            item.Click += (sender, e) => action();
            group.DropDownItems.Add(item);
        }

        private Control CreateWorkbenchToolbar()
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 33, WrapContents = false,
                BackColor = PanelLight, Padding = new Padding(3, 0, 3, 0) };
            AddToolbarButton(bar, "Open", OpenBinary);
            AddToolbarButton(bar, "Save", SaveProject);
            analyzeButton = AddToolbarButton(bar, "Analyze", RunGhidra);
            AddToolbarButton(bar, "AI overview", OpenAnalystOverview, "AI code overview");
            AddToolbarButton(bar, "←", () => History(back, forward), "Back");
            AddToolbarButton(bar, "→", () => History(forward, back), "Forward");
            addressBox = Input(145);
            addressBox.Margin = new Padding(4, 5, 3, 0);
            addressBox.AccessibleName = "Address or file offset";
            addressBox.KeyDown += (sender, e) => { if (e.KeyCode == Keys.Enter) { GoTo(); e.SuppressKeyPress = true; } };
            bar.Controls.Add(addressBox);
            AddToolbarButton(bar, "Go to", GoTo);
            AddToolbarButton(bar, "References", () => SelectTab(XrefPage));
            AddToolbarButton(bar, "Decompiler", () => SelectTab(2));
            return bar;
        }

        private Button AddToolbarButton(FlowLayoutPanel bar, string text, Action action, string accessible = null)
        {
            var button = MakeButton(text, PanelLight, TextColor, action);
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(30, 25);
            button.Height = 25;
            button.Margin = new Padding(2, 3, 0, 1);
            button.Padding = new Padding(5, 0, 5, 0);
            button.AccessibleName = accessible ?? text;
            bar.Controls.Add(button);
            return button;
        }

        private void UpdateDecompiler()
        {
            var function = model == null ? null : CurrentFunction();
            int index = function == null ? -1 : visibleFunctions.IndexOf(functionIndex[Key(function.Address)]);
            if (functionList.SelectedIndex != index) functionList.SelectedIndex = index;
            if (model != null && model.Engine != "Ghidra")
            {
                pseudocode.Text = analysisRunning ? "Ghidra is analyzing this file. Pseudocode will appear when it is ready."
                    : String.IsNullOrEmpty(model.Path) ? "Locate the original binary to run Ghidra and generate pseudocode."
                    : GhidraSetupIssue() ?? analysisFailure ?? "Select Analyze (F5) to generate pseudocode with the bundled Ghidra engine.";
                return;
            }
            if (function == null)
            {
                pseudocode.Text = model == null ? "Open a binary to start a listing." : "Select a function or an instruction within it.";
                return;
            }
            DisplayPseudocode(function);
            var line = function.Lines == null ? null : function.Lines.FirstOrDefault(item => Key(item.Address) == Key(currentAddress));
            if (line == null || line.Line <= 0) return;
            int position = pseudocode.GetFirstCharIndexFromLine(line.Line - 1);
            if (position >= 0) { pseudocode.Select(position, 0); pseudocode.ScrollToCaret(); }
        }

        private sealed class WorkbenchMenuRenderer : ToolStripProfessionalRenderer
        {
            private readonly MainForm form;
            internal WorkbenchMenuRenderer(MainForm owner) : base(new WorkbenchMenuColors(owner)) { form = owner; RoundedEdges = false; }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? form.TextColor : form.Muted;
                base.OnRenderItemText(e);
            }
        }

        private sealed class WorkbenchMenuColors : ProfessionalColorTable
        {
            private readonly MainForm form;
            internal WorkbenchMenuColors(MainForm owner) { form = owner; }
            public override Color MenuStripGradientBegin { get { return form.PanelLight; } }
            public override Color MenuStripGradientEnd { get { return form.PanelLight; } }
            public override Color ToolStripDropDownBackground { get { return form.SurfaceColor; } }
            public override Color ImageMarginGradientBegin { get { return form.SurfaceColor; } }
            public override Color ImageMarginGradientMiddle { get { return form.SurfaceColor; } }
            public override Color ImageMarginGradientEnd { get { return form.SurfaceColor; } }
            public override Color MenuItemSelected { get { return form.theme.Colors[9]; } }
            public override Color MenuItemBorder { get { return form.Line; } }
            public override Color MenuBorder { get { return form.Line; } }
            public override Color MenuItemPressedGradientBegin { get { return form.SurfaceColor; } }
            public override Color MenuItemPressedGradientEnd { get { return form.SurfaceColor; } }
            public override Color MenuItemSelectedGradientBegin { get { return MenuItemSelected; } }
            public override Color MenuItemSelectedGradientEnd { get { return MenuItemSelected; } }
        }

        private sealed class DockTabs : TabControl
        {
            private const int WmPaint = 0x000F;
            private const int WmPrint = 0x0317;
            private const int WmPrintClient = 0x0318;

            internal DockTabs()
            {
                DrawMode = TabDrawMode.OwnerDrawFixed;
                Padding = new Point(9, 4);
                Multiline = false;
            }

            internal void UpdatePalette()
            {
                Invalidate(true);
            }

            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                var form = FindForm() as MainForm;
                if (form == null || !IsHandleCreated) return;
                if (message.Msg == WmPaint)
                {
                    using (Graphics graphics = Graphics.FromHwnd(Handle))
                        PaintTabFrame(graphics, form);
                }
                else if ((message.Msg == WmPrint || message.Msg == WmPrintClient) && message.WParam != IntPtr.Zero)
                {
                    using (Graphics graphics = Graphics.FromHdc(message.WParam))
                        PaintTabFrame(graphics, form);
                }
            }

            private void PaintTabFrame(Graphics graphics, MainForm form)
            {
                // Native WinForms paints its own frame even when individual tabs are owner drawn.
                // Preserve the page and tab labels while replacing that frame with themed chrome.
                using (var frame = new Region(ClientRectangle))
                using (var fill = new SolidBrush(form.PanelLight))
                {
                    frame.Exclude(DisplayRectangle);
                    for (int i = 0; i < TabCount; i++) frame.Exclude(GetTabRect(i));
                    graphics.FillRegion(fill, frame);
                }
            }

            protected override void OnDrawItem(DrawItemEventArgs e)
            {
                var form = FindForm() as MainForm;
                if (form == null || e.Index < 0 || e.Index >= TabPages.Count) return;
                Rectangle bounds = GetTabRect(e.Index);
                bool active = e.Index == SelectedIndex;
                using (var fill = new SolidBrush(active ? form.SurfaceColor : form.PanelLight))
                using (var rule = new Pen(active ? form.Mint : form.Line))
                {
                    e.Graphics.FillRectangle(fill, bounds);
                    e.Graphics.DrawLine(rule, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
                }
                TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, bounds, active ? form.Mint : form.TextColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
