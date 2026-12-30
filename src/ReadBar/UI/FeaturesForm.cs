using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReadBar
{
    /// "Features" window: every extra feature can be switched on and off here (like CD-ORD's settings).
    class FeaturesForm : Form
    {
        readonly Settings st;
        readonly Action changed;
        public Action EditLexicon, SaveSound;
        public Action<string> Say;
        readonly FlowLayoutPanel body = new FlowLayoutPanel();
        static readonly string[] FontNames = { "Segoe UI", "Verdana", "Arial", "Calibri", "Tahoma", "Comic Sans MS" };
        static readonly string[] ThemeIds = { "cream", "yellow", "white", "blue", "dark" };
        static readonly string[] ThemeNames = { "Cream", "Yellow", "White", "Light blue", "Dark" };
        static readonly int[] Sizes = { 80, 100, 125, 150 };
        static readonly string[] SizeNames = { "Small", "Normal", "Large", "Extra large" };

        public FeaturesForm(Settings st, Action changed)
        {
            this.st = st; this.changed = changed;
            Text = "ReadBar - features";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = false; MinimizeBox = false;
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(680, Math.Min(860, Screen.PrimaryScreen.WorkingArea.Height - 40));

            body.Dock = DockStyle.Fill; body.FlowDirection = FlowDirection.TopDown; body.WrapContents = false;
            body.AutoScroll = true; body.Padding = new Padding(18, 8, 18, 8);

            Button readAll = Btn("▶  Read this window aloud", delegate { if (Say != null) Say(ReadableText.All(body)); });
            readAll.BackColor = Color.FromArgb(38, 132, 64); readAll.Margin = new Padding(0, 8, 0, 2);
            body.Controls.Add(readAll);
            Note("Tip: highlight any text here, or point at a choice with the mouse, and press F2 to hear it.");

            Head("Follow along (reading window)");
            Check("Show the reading window when ReadBar reads", st.ShowReader, delegate (bool v) { st.ShowReader = v; });
            Check("Highlight the word being read", st.HighlightWord, delegate (bool v) { st.HighlightWord = v; });
            Check("Highlight the whole sentence", st.HighlightSentence, delegate (bool v) { st.HighlightSentence = v; });
            Row("Text size", Slider(12, 60, st.ReaderFontSize, delegate (int v) { st.ReaderFontSize = v; }, " pt"));
            Row("Font", Combo(FontNames, Array.IndexOf(FontNames, st.ReaderFont), delegate (int i) { st.ReaderFont = FontNames[i]; }));
            Row("Colours", Combo(ThemeNames, Array.IndexOf(ThemeIds, st.ReaderTheme), delegate (int i) { st.ReaderTheme = ThemeIds[i]; }));
            Note("Click any word in the reading window to read from there.");

            Head("The bar");
            Check("Show back and forward buttons on the bar", st.NavButtons, delegate (bool v) { st.NavButtons = v; });
            Row("Bar size", Combo(SizeNames, Array.IndexOf(Sizes, st.BarSize), delegate (int i) { st.BarSize = Sizes[i]; }));

            Head("Read while typing");
            string[] modes = { "Off", "Letters (and the word when it is finished)", "Words", "Sentences", "Words and sentences" };
            for (int i = 0; i < modes.Length; i++)
            {
                int mode = i;
                RadioButton rb = new RadioButton();
                rb.Text = modes[i]; rb.AutoSize = true; rb.Checked = st.TypingMode == i; rb.Margin = new Padding(14, 2, 3, 2);
                rb.CheckedChanged += delegate { if (rb.Checked) { st.TypingMode = mode; Changed(); } };
                body.Controls.Add(rb);
            }
            Note("ReadBar never reads normal Windows password boxes. Turn this off when you type a password in a web browser.");

            Head("Read when copying");
            Check("Read text when I copy it (Ctrl + C)", st.ReadOnCopy, delegate (bool v) { st.ReadOnCopy = v; });

            Head("How words are said");
            Check("Use my pronunciation list", st.UseLexicon, delegate (bool v) { st.UseLexicon = v; });
            body.Controls.Add(Btn("Edit the list...", delegate { if (EditLexicon != null) EditLexicon(); }));

            Head("Sound files");
            body.Controls.Add(Btn("Save highlighted text as a sound file...", delegate { if (SaveSound != null) SaveSound(); }));
            Note("You can also use \"Save sound\" in the reading window. Files are saved as WAV, which plays on phones and computers.");

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(12, 8, 12, 8); bottom.FlowDirection = FlowDirection.RightToLeft;
            Button close = new Button(); close.Text = "Close"; close.FlatStyle = FlatStyle.Flat; close.FlatAppearance.BorderSize = 0;
            close.BackColor = Color.FromArgb(38, 132, 64); close.ForeColor = Color.White; close.Size = new Size(130, 40);
            close.Click += delegate { Close(); };
            bottom.Controls.Add(close);
            Controls.Add(body); Controls.Add(bottom);
        }

        void Changed() { st.Save(); if (changed != null) changed(); }

        void Head(string t)
        {
            SelectableLabel l = new SelectableLabel(t, new Font("Segoe UI", 12.5f, FontStyle.Bold), Color.FromArgb(120, 190, 255), BackColor, 600);
            l.Margin = new Padding(0, 16, 0, 4);
            body.Controls.Add(l);
        }
        void Note(string t)
        {
            SelectableLabel l = new SelectableLabel(t, new Font("Segoe UI", 10f), Color.FromArgb(170, 172, 190), BackColor, 580);
            l.Margin = new Padding(14, 2, 0, 4);
            body.Controls.Add(l);
        }
        void Check(string t, bool val, Action<bool> set)
        {
            CheckBox c = new CheckBox(); c.Text = t; c.AutoSize = true; c.Checked = val; c.Margin = new Padding(14, 3, 3, 3);
            c.CheckedChanged += delegate { set(c.Checked); Changed(); };
            body.Controls.Add(c);
        }
        void Row(string label, Control ctl)
        {
            FlowLayoutPanel r = new FlowLayoutPanel(); r.AutoSize = true; r.WrapContents = false; r.Margin = new Padding(14, 2, 0, 2);
            SelectableLabel l = new SelectableLabel(label, Font, Color.White, BackColor, 110);
            l.Margin = new Padding(3, 7, 3, 3);
            r.Controls.Add(l); r.Controls.Add(ctl);
            body.Controls.Add(r);
        }
        Control Slider(int min, int max, int val, Action<int> set, string unit)
        {
            FlowLayoutPanel p = new FlowLayoutPanel(); p.AutoSize = true; p.WrapContents = false; p.Margin = Padding.Empty;
            TrackBar t = new TrackBar(); t.Minimum = min; t.Maximum = max; t.Value = Math.Max(min, Math.Min(max, val));
            t.TickStyle = TickStyle.None; t.Width = 300; t.BackColor = BackColor;
            Label v = new Label(); v.Text = t.Value + unit; v.Width = 70; v.Height = 34; v.TextAlign = ContentAlignment.MiddleLeft;
            t.ValueChanged += delegate { v.Text = t.Value + unit; set(t.Value); Changed(); };
            p.Controls.Add(t); p.Controls.Add(v);
            return p;
        }
        Control Combo(string[] items, int sel, Action<int> set)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = 300;
            c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, sel);
            c.SelectedIndexChanged += delegate { if (c.SelectedIndex >= 0) { set(c.SelectedIndex); Changed(); } };
            return c;
        }
        Button Btn(string t, EventHandler click)
        {
            Button b = new Button(); b.Text = t; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0; b.AutoSize = true;
            b.Padding = new Padding(10, 4, 10, 4); b.BackColor = Color.FromArgb(52, 54, 70); b.ForeColor = Color.White; b.Margin = new Padding(14, 4, 3, 4);
            b.Click += click;
            return b;
        }
    }
}
