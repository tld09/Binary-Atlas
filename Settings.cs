using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace BinaryAtlas
{
    internal sealed class AtlasTheme
    {
        // Background, surface, raised surface, border, text, muted, accent, sidebar,
        // active navigation, selection, alternate row, code background/text, hover, accent hover, selection text.
        internal static readonly AtlasTheme[] Choices =
        {
            new AtlasTheme("Atlas Blue", 0x0A111C, 0x101A27, 0x142130, 0x253649, 0xE0EAF3, 0x8497AA, 0x71E0BD, 0x0D1622,
                0x173032, 0x243D49, 0x121D2B, 0x0C141E, 0xBED8CD, 0x243647, 0x90E8CD, 0xDCE5EF),
            new AtlasTheme("Graphite", 0x17191D, 0x202329, 0x292D35, 0x424751, 0xDDE0E5, 0xAEB5C1, 0xEBC17D, 0x1B1E23,
                0x3B3021, 0x493A27, 0x24272D, 0x1A1C20, 0xE3CEA9, 0x363C45, 0xF6D59E, 0xE6E1DA),
            new AtlasTheme("Daylight", 0xE1E6EB, 0xEDF0F2, 0xD6DFE5, 0xAEBBC6, 0x192A40, 0x47596A, 0x087264, 0xDAE2E8,
                0xC9DFDA, 0xCADFE7, 0xE6EBEE, 0xE8EEEF, 0x214F49, 0xC8D4DB, 0x0C6357, 0x14283D)
        };

        internal readonly string Name;
        internal readonly Color[] Colors;

        private AtlasTheme(string name, params int[] colors)
        {
            Name = name;
            Colors = Array.ConvertAll(colors, color => Color.FromArgb((color >> 16) & 255, (color >> 8) & 255, color & 255));
        }

        public override string ToString() { return Name + (this == Choices[0] ? " (default)" : ""); }

        internal static string PreferencesDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BinaryAtlas"); }
        }

        internal static AtlasTheme Load()
        {
            try
            {
                string path = Path.Combine(PreferencesDirectory, "theme.txt");
                if (File.Exists(path))
                {
                    string name = File.ReadAllText(path).Trim();
                    return Array.Find(Choices, item => item.Name == name) ?? Choices[0];
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Choices[0];
        }
    }

    public sealed partial class MainForm
    {
        private AtlasTheme theme = AtlasTheme.Load();
        private int settingsPageIndex;
        private Label keyState, themeState;
        private TextBox keyInput;
        private CheckBox rememberKey;
        private string savedApiKey;
        private string ThemePath { get { return Path.Combine(appData, "theme.txt"); } }
        private string CredentialPath { get { return Path.Combine(appData, "openai-key.dpapi"); } }

        private Color Background { get { return theme.Colors[0]; } }
        private Color SurfaceColor { get { return theme.Colors[1]; } }
        private Color PanelLight { get { return theme.Colors[2]; } }
        private Color Line { get { return theme.Colors[3]; } }
        private Color TextColor { get { return theme.Colors[4]; } }
        private Color Muted { get { return theme.Colors[5]; } }
        private Color Mint { get { return theme.Colors[6]; } }
        private Color SidebarColor { get { return theme.Colors[7]; } }
        private Color AccentText { get { return Background; } }

        private ComboBox ThemeCombo(int width, Padding margin)
        {
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed,
                FlatStyle = FlatStyle.Flat, Width = width, BackColor = SurfaceColor, ForeColor = TextColor, Margin = margin };
            combo.DrawItem += (sender, e) =>
            {
                bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var brush = new SolidBrush(selected ? theme.Colors[9] : SurfaceColor))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                if (e.Index < 0 || e.Index >= combo.Items.Count) return;
                var bounds = Rectangle.Inflate(e.Bounds, -4, 0);
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, bounds,
                    selected ? theme.Colors[15] : TextColor,
                    TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            return combo;
        }

        private void LoadSavedKey()
        {
            byte[] plain = null;
            try
            {
                if (!File.Exists(CredentialPath)) return;
                plain = ProtectedData.Unprotect(File.ReadAllBytes(CredentialPath), null, DataProtectionScope.CurrentUser);
                savedApiKey = Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException) { keyState.Text = "The saved key could not be unlocked by this Windows account."; }
            catch (IOException) { keyState.Text = "The saved key could not be read."; }
            catch (UnauthorizedAccessException) { keyState.Text = "The saved key could not be read."; }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        private string AnalystKey()
        {
            return sessionApiKey ?? savedApiKey ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        }

        private Panel CreateSettingsPage()
        {
            var page = Page("Settings");
            page.AutoScroll = true;
            var appearance = new Panel { Dock = DockStyle.Top, Height = 155, BackColor = SurfaceColor, Padding = new Padding(16, 4, 16, 8) };
            var themes = ThemeCombo(176, new Padding(0, 9, 6, 4));
            themes.Items.AddRange(AtlasTheme.Choices);
            themes.SelectedItem = theme;
            var options = Bar();
            options.Controls.Add(themes);
            ActionButton(options, "Reset to default", () => themes.SelectedIndex = 0);
            themeState = ViewLabel("", 26);
            themes.SelectedIndexChanged += (sender, args) => ApplyTheme((AtlasTheme)themes.SelectedItem);
            appearance.Controls.Add(themeState);
            appearance.Controls.Add(options);
            appearance.Controls.Add(ViewLabel("Choose the colors used throughout Binary Atlas.", 28));
            appearance.Controls.Add(SettingsHeading("Appearance"));

            var credentials = new Panel { Dock = DockStyle.Top, Height = 244, BackColor = SurfaceColor, Padding = new Padding(16, 4, 16, 8) };
            var buttons = Bar();
            ActionButton(buttons, "Use API key", UseSettingsKey);
            var test = MakeButton("Test connection", PanelLight, TextColor, () => { });
            test.Click += (sender, e) => TestSettingsKey(test);
            buttons.Controls.Add(test);
            ActionButton(buttons, "Forget key", ForgetSettingsKey);
            keyInput = Input(450);
            keyInput.UseSystemPasswordChar = true;
            keyInput.MaxLength = 1024;
            keyInput.Dock = DockStyle.Top;
            keyInput.AccessibleName = "OpenAI API key";
            rememberKey = new CheckBox { Text = "Remember on this Windows account", Dock = DockStyle.Top, Height = 30 };
            keyState = ViewLabel("", 52);
            credentials.Controls.Add(keyState);
            credentials.Controls.Add(buttons);
            credentials.Controls.Add(rememberKey);
            credentials.Controls.Add(keyInput);
            credentials.Controls.Add(ViewLabel("Enter your OpenAI API key, or launch with OPENAI_API_KEY already set.", 30));
            credentials.Controls.Add(SettingsHeading("AI Analyst"));

            page.Controls.Add(credentials);
            page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
            page.Controls.Add(appearance);
            UpdateKeyState();
            LoadSavedKey();
            rememberKey.Checked = savedApiKey != null;
            if (savedApiKey != null) UpdateKeyState();
            return page;
        }

        private Label SettingsHeading(string text)
        {
            var label = ViewLabel(text, 35);
            label.Font = new Font("Segoe UI Semibold", 12F);
            label.ForeColor = TextColor;
            return label;
        }

        private void UpdateKeyState()
        {
            keyState.Text = sessionApiKey != null ? "Key set for this session. Use Test connection to check it." : savedApiKey != null
                ? "Key saved for this Windows account. Use Test connection to check it."
                : !String.IsNullOrWhiteSpace(AnalystKey()) ? "Using OPENAI_API_KEY. Use Test connection to check it." : "No API key configured.";
        }

        private async void TestSettingsKey(Button test)
        {
            string active = AnalystKey();
            string entered = keyInput.Text.Trim();
            string key = entered.Length == 0 ? active : entered;
            if (String.IsNullOrWhiteSpace(key) || Array.Exists(key.ToCharArray(), c => Char.IsControl(c) || Char.IsWhiteSpace(c)))
            {
                keyState.Text = "Enter an OpenAI API key without spaces or line breaks.";
                return;
            }
            test.Enabled = false;
            keyState.Text = "Checking access to GPT-5 mini…";
            string result;
            try
            {
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    await AnalystClient.TestConnection(key, timeout.Token);
                result = entered.Length == 0 ? "Connection OK. OpenAI accepted the key and returned GPT-5 mini."
                    : "Connection OK for the pasted key. Click Use API key to activate it.";
            }
            catch (OperationCanceledException) { result = "The OpenAI connection test timed out."; }
            catch (System.Net.Http.HttpRequestException) { result = "Could not reach OpenAI. Check your internet connection or proxy."; }
            catch (InvalidOperationException ex) { result = ex.Message; }
            if (IsDisposed) return;
            test.Enabled = true;
            if (AnalystKey() == active && keyInput.Text.Trim() == entered) keyState.Text = result;
            else if (keyState.Text == "Checking access to GPT-5 mini…") UpdateKeyState();
        }

        private void UseSettingsKey()
        {
            string value = keyInput.Text.Trim();
            if (value.Length == 0 || Array.Exists(value.ToCharArray(), c => Char.IsControl(c) || Char.IsWhiteSpace(c)))
            {
                keyState.Text = "Enter an API key without spaces or line breaks.";
                return;
            }
            sessionApiKey = value;
            try
            {
                if (rememberKey.Checked)
                {
                    byte[] plain = Encoding.UTF8.GetBytes(value);
                    try { SavePreference(CredentialPath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)); }
                    finally { Array.Clear(plain, 0, plain.Length); }
                    savedApiKey = value;
                    sessionApiKey = null;
                }
                else
                {
                    if (File.Exists(CredentialPath)) File.Delete(CredentialPath);
                    savedApiKey = null;
                    sessionApiKey = value;
                }
                keyInput.Clear();
                UpdateKeyState();
            }
            catch (CryptographicException) { keyInput.Clear(); keyState.Text = "Windows could not encrypt the key. The key is active for this session."; }
            catch (IOException) { keyInput.Clear(); keyState.Text = "Could not update the saved key. The new key is active for this session."; }
            catch (UnauthorizedAccessException) { keyInput.Clear(); keyState.Text = "Windows denied access to the key file. The new key is active for this session."; }
        }

        private void ForgetSettingsKey()
        {
            try
            {
                if (File.Exists(CredentialPath)) File.Delete(CredentialPath);
                savedApiKey = sessionApiKey = null;
                keyInput.Clear();
                rememberKey.Checked = false;
                UpdateKeyState();
            }
            catch (IOException ex) { keyState.Text = "Could not remove the saved key. " + ex.Message; }
            catch (UnauthorizedAccessException) { keyState.Text = "Windows denied access to the key file."; }
        }

        private static void SavePreference(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private void ApplyTheme(AtlasTheme next)
        {
            if (next == null || next == theme) return;
            AtlasTheme previous = theme;
            theme = next;
            SuspendLayout();
            try
            {
                UpdateControlTheme(this, previous);
            }
            finally { ResumeLayout(true); }
            Invalidate(true);
            try
            {
                SavePreference(ThemePath, Encoding.UTF8.GetBytes(next.Name));
                themeState.Text = next.Name + " saved.";
            }
            catch (IOException) { themeState.Text = "Theme applied for this session. The preference could not be saved."; }
            catch (UnauthorizedAccessException) { themeState.Text = "Theme applied for this session. The preference could not be saved."; }
        }

        private Color Recolor(Color color, AtlasTheme previous)
        {
            int index = Array.IndexOf(previous.Colors, color);
            return index >= 0 ? theme.Colors[index] : color;
        }

        private void UpdateControlTheme(Control control, AtlasTheme previous)
        {
            var button = control as Button;
            if (button != null && button.Tag is bool)
                StyleActionButton(button, (bool)button.Tag);
            else
            {
                Color background = Recolor(control.BackColor, previous);
                Color foreground = Recolor(control.ForeColor, previous);
                if (background != control.BackColor) control.BackColor = background;
                if (foreground != control.ForeColor) control.ForeColor = foreground;
                if (button != null) button.FlatAppearance.MouseOverBackColor = PanelLight;
            }
            var grid = control as DataGridView;
            if (grid != null) StyleGrid(grid);
            var strip = control as StatusStrip;
            if (strip != null)
                foreach (ToolStripItem item in strip.Items) item.ForeColor = Muted;
            var graph = control as WorkspaceGraph;
            if (graph != null) graph.SetPalette(Line, PanelLight, Mint);
            foreach (Control child in control.Controls) UpdateControlTheme(child, previous);
            var tabs = control as DockTabs;
            if (tabs != null) tabs.UpdatePalette();
        }
    }
}
