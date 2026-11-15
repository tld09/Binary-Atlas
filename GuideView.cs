using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BinaryAtlas
{
    public sealed partial class MainForm
    {
        private int guidePageIndex;
        private readonly List<GuideTopic> guideTopics = new List<GuideTopic>();
        private ListBox guideContents;
        private TextBox guideQuery;
        private RichTextBox guideArticle;
        private Label guideCount;

        private sealed class GuideTopic
        {
            internal string Title;
            internal string Body;
            public override string ToString() { return Title; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                SelectTab(guidePageIndex);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private Panel CreateGuidePage()
        {
            var page = Page("Guide");
            using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("BinaryAtlas.Guide"))
            using (var reader = new StreamReader(stream))
            {
                string manual = reader.ReadToEnd();
                foreach (Match entry in Regex.Matches(manual, @"(?ms)^## ([^\r\n]+)\r?\n(.*?)(?=^## |\z)"))
                    guideTopics.Add(new GuideTopic { Title = entry.Groups[1].Value.Trim(), Body = entry.Groups[2].Value.Trim() });
            }
            using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("BinaryAtlas.License"))
            using (var reader = new StreamReader(stream))
            {
                string license = Regex.Replace(reader.ReadToEnd().Trim(), @"(?m)^#{1,2} ", "### ");
                guideTopics.Add(new GuideTopic { Title = "Software license", Body = license.Replace("*", "") });
            }

            guideQuery = Input(210);
            guideQuery.Dock = DockStyle.Fill;
            guideQuery.AccessibleName = "Search the guide";
            guideQuery.TextChanged += (sender, e) => FilterGuide();
            guideQuery.KeyDown += (sender, e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                guideQuery.Clear();
                e.SuppressKeyPress = true;
            };
            var search = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(7, 3, 7, 3) };
            search.Controls.Add(guideQuery);
            search.Controls.Add(ViewLabel("Search titles and articles", 20));
            guideContents = new ListBox { Dock = DockStyle.Fill, BackColor = SurfaceColor, ForeColor = TextColor,
                BorderStyle = BorderStyle.None, IntegralHeight = false, AccessibleName = "Guide topics" };
            guideContents.SelectedIndexChanged += (sender, e) => ShowGuideTopic();
            guideCount = ViewLabel("", 23);
            guideCount.Dock = DockStyle.Bottom;
            guideArticle = Editor(true);
            guideArticle.WordWrap = true;
            guideArticle.Font = Font;
            guideArticle.AccessibleName = "Guide article";

            var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(780, 380),
                SplitterDistance = 248, SplitterWidth = 5, Panel1MinSize = 175, Panel2MinSize = 250, BackColor = Line };
            split.Panel1.Controls.Add(guideContents);
            split.Panel1.Controls.Add(guideCount);
            split.Panel1.Controls.Add(search);
            split.Panel2.Controls.Add(guideArticle);
            page.Controls.Add(split);
            FilterGuide();
            return page;
        }

        private void FilterGuide()
        {
            var selected = guideContents.SelectedItem as GuideTopic;
            string[] words = guideQuery.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            guideContents.BeginUpdate();
            try
            {
                guideContents.Items.Clear();
                foreach (var topic in guideTopics)
                {
                    string text = topic.Title + " " + topic.Body;
                    if (Array.TrueForAll(words, word => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0))
                        guideContents.Items.Add(topic);
                }
                if (guideContents.Items.Count > 0)
                {
                    int index = guideContents.Items.IndexOf(selected ?? guideTopics[0]);
                    guideContents.SelectedIndex = Math.Max(0, index);
                }
            }
            finally { guideContents.EndUpdate(); }
            guideCount.Text = guideContents.Items.Count + " of " + guideTopics.Count + " topics";
            if (guideContents.Items.Count == 0) ShowGuideTopic();
        }

        private void ShowGuideTopic()
        {
            var topic = guideContents.SelectedItem as GuideTopic;
            if (topic == null)
            {
                guideArticle.Text = "No matching topics. Try a term such as address, strings, or project.";
                return;
            }
            string body = Regex.Replace(topic.Body, @"^### ", "", RegexOptions.Multiline);
            guideArticle.Text = topic.Title + Environment.NewLine + Environment.NewLine + body;
            using (var titleFont = new Font(Font.FontFamily, 14, FontStyle.Bold))
            using (var headingFont = new Font(Font, FontStyle.Bold))
            {
                guideArticle.Select(0, topic.Title.Length);
                guideArticle.SelectionFont = titleFont;
                foreach (Match heading in Regex.Matches(topic.Body, @"(?m)^### ([^\r\n]+)"))
                {
                    int start = guideArticle.Find(heading.Groups[1].Value, topic.Title.Length, RichTextBoxFinds.MatchCase);
                    if (start >= 0) guideArticle.SelectionFont = headingFont;
                }
            }
            guideArticle.Select(0, 0);
            guideArticle.ScrollToCaret();
        }
    }
}
