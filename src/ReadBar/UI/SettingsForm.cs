using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ReadBar
{
    /// What the Settings window can ask the bar to do.
    class SettingsHooks
    {
        public Action Voices, Features, Shortcuts, Lexicon, CheckUpdates, Apply, ReaderChanged;
        public Action<string> Dock;            // "Left", "Right", "Top", "Bottom", "Float"
        public Action<string> Screen;          // device name
        public Func<bool> IsStartup;
        public Func<string> HideKey;           // e.g. "Ctrl + Alt + H"
        public Action<bool> SetStartup;
    }

    /// The gear button opens this window: every setting and action in one place, in big readable text.
    class SettingsForm : Form
    {
        readonly Settings st;

        readonly FlowLayoutPanel body = new FlowLayoutPanel();
        /// Set when the window was closed to do something on the bar: "picture", "save" or "exit".
        public string After;
        /// Reads text aloud (set by the bar).
        public Action<string> Say;

        static readonly Color Back = Color.FromArgb(36, 37, 50), Card = Color.FromArgb(52, 54, 70),
                              Green = Color.FromArgb(38, 132, 64), Red = Color.FromArgb(170, 44, 44), Blue = Color.FromArgb(120, 190, 255);

        public SettingsForm(Settings st, SettingsHooks h)
        {
            this.st = st;
            Text = "ReadBar - settings";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = false; MinimizeBox = false;
            TopMost = true;
            Font = new Font("Segoe UI", 12f);
            BackColor = Back; ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(700, Math.Min(900, Screen.PrimaryScreen.WorkingArea.Height - 40));
            KeyPreview = true;

            body.Dock = DockStyle.Fill; body.FlowDirection = FlowDirection.TopDown; body.WrapContents = false;
            body.AutoScroll = true; body.Padding = new Padding(20, 10, 20, 10);

            SelectableLabel title = new SelectableLabel("ReadBar  -  version " + App.Version, new Font("Segoe UI", 15f, FontStyle.Bold), Color.White, Back, 600);
            title.Margin = new Padding(0, 4, 0, 4);
            body.Controls.Add(title);
            body.Controls.Add(ReadableText.ReadButton(body));
            body.Controls.Add(new SelectableLabel("Tip: highlight any text here, or point at a button with the mouse, and press F2 to hear it.",
                new Font("Segoe UI", 10.5f), Color.FromArgb(170, 172, 190), Back, 600));

            Head("Voices and reading");
            ButtonRow(Btn("Voices and sound...", "Choose voices, pitch, treble, pauses and volume", delegate { h.Voices(); }),
                      Btn("How words are said...", "Teach ReadBar names and abbreviations", delegate { h.Lexicon(); }));
            ButtonRow(Btn("All features...", "Reading window, typing, copying, sound files", delegate { h.Features(); Refresh2(); }),
                      Btn("Keyboard shortcuts...", "Change the keys for every action", delegate { h.Shortcuts(); }));

            Head("Switch on or off");
            Check("Reading window (follow along with highlighted words)", st.ShowReader, delegate (bool v) { st.ShowReader = v; h.ReaderChanged(); });
            Check("Back and forward buttons on the bar", st.NavButtons, delegate (bool v) { st.NavButtons = v; h.Apply(); });
            Check("Read text when I copy it (Ctrl + C)", st.ReadOnCopy, delegate (bool v) { st.ReadOnCopy = v; h.Apply(); });
            Check("Use my pronunciation list", st.UseLexicon, delegate (bool v) { st.UseLexicon = v; h.Apply(); });
            Row("Read while typing", Combo(new string[] { "Off", "Letters", "Words", "Sentences", "Words and sentences" }, st.TypingMode,
                delegate (int i) { st.TypingMode = i; h.Apply(); }));

            Head("The bar");
            string[] edges = { "Top", "Bottom", "Left", "Right", "Float" };
            string[] edgeNames = { "Top of the screen", "Bottom of the screen", "Left side", "Right side", "Floating (not docked)" };
            Row("Position", Combo(edgeNames, Array.IndexOf(edges, st.Edge), delegate (int i) { h.Dock(edges[i]); }));
            if (System.Windows.Forms.Screen.AllScreens.Length > 1)
            {
                List<string> names = new List<string>(); int sel = 0, n = 0;
                foreach (Screen sc in System.Windows.Forms.Screen.AllScreens)
                {
                    names.Add("Screen " + (n + 1) + (sc.Primary ? " (main)" : ""));
                    if (sc.DeviceName == st.Monitor) sel = n;
                    n++;
                }
                Row("Screen", Combo(names.ToArray(), sel, delegate (int i) { h.Screen(System.Windows.Forms.Screen.AllScreens[i].DeviceName); }));
            }
            int[] sizes = { 80, 100, 125, 150 };
            Row("Bar size", Combo(new string[] { "Small", "Normal", "Large", "Extra large" }, Array.IndexOf(sizes, st.BarSize),
                delegate (int i) { st.BarSize = sizes[i]; h.Apply(); }));

            Head("Do it now");
            ButtonRow(Btn("Read text in a picture", "Draw a box around text in an image", delegate { After = "picture"; Close(); }),
                      Btn("Save as a sound file...", "Turn highlighted text into a WAV file", delegate { After = "save"; Close(); }));

            Head("Hide ReadBar");
            body.Controls.Add(Note("Hide the bar when you don't need it. Press " + h.HideKey() + " to hide it and to show it again. " +
                "You can also start ReadBar again to bring it back."));
            ButtonRow(Btn("Hide now", "Press " + h.HideKey() + " to show it again", delegate { After = "hide"; Close(); }),
                      Btn("Change the key...", "Pick another key for hiding (\"Show / hide ReadBar\")", delegate { h.Shortcuts(); }));

            Head("Start and updates");
            Check("Start ReadBar with Windows", h.IsStartup(), delegate (bool v) { h.SetStartup(v); });
            Check("Update automatically from GitHub", st.AutoUpdate, delegate (bool v) { st.AutoUpdate = v; st.Save(); });
            ButtonRow(Btn("Check for updates now", "Looks for a newer version on GitHub", delegate { h.CheckUpdates(); }));

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 66; bottom.Padding = new Padding(14, 10, 14, 10); bottom.FlowDirection = FlowDirection.RightToLeft;
            Button close = Plain("Close", Green, 150); close.Click += delegate { Close(); };
            Button exit = Plain("✕  Exit ReadBar", Red, 190); exit.Click += delegate { After = "exit"; Close(); };
            bottom.Controls.Add(close); bottom.Controls.Add(exit);

            Controls.Add(body); Controls.Add(bottom);
            ReadableText.Track(this);
        }

        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); base.OnKeyDown(e); }

        void Refresh2() { }   // the Features window may change settings shown here; reopening shows them

        void Head(string t)
        {
            SelectableLabel l = new SelectableLabel(t, new Font("Segoe UI", 13f, FontStyle.Bold), Blue, Back, 600);
            l.Margin = new Padding(0, 18, 0, 6);
            body.Controls.Add(l);
        }

        Control Note(string t)
        {
            SelectableLabel l = new SelectableLabel(t, new Font("Segoe UI", 11f), Color.FromArgb(185, 187, 205), Back, 600);
            l.Margin = new Padding(6, 2, 0, 4);
            return l;
        }

        void Check(string t, bool val, Action<bool> set)
        {
            CheckBox c = new CheckBox(); c.Checked = val;
            c.CheckedChanged += delegate { set(c.Checked); st.Save(); };
            body.Controls.Add(new ChoiceRow(c, t, Font, Color.White, Back, 0));
        }

        void Row(string label, Control ctl)
        {
            FlowLayoutPanel r = new FlowLayoutPanel(); r.AutoSize = true; r.WrapContents = false; r.Margin = new Padding(6, 3, 0, 3);
            SelectableLabel l = new SelectableLabel(label, Font, Color.White, Back, 190);
            l.Margin = new Padding(3, 8, 3, 3);
            r.Controls.Add(l); r.Controls.Add(ctl);
            body.Controls.Add(r);
        }

        ComboBox Combo(string[] items, int sel, Action<int> set)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = 330;
            c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, sel));
            c.SelectedIndexChanged += delegate { if (c.SelectedIndex >= 0) { set(c.SelectedIndex); st.Save(); } };
            return c;
        }

        void ButtonRow(params Control[] buttons)
        {
            FlowLayoutPanel r = new FlowLayoutPanel(); r.AutoSize = true; r.WrapContents = false; r.Margin = new Padding(0, 2, 0, 2);
            foreach (Control b in buttons) r.Controls.Add(b);
            body.Controls.Add(r);
        }

        /// A big button with its title, and a short explanation under it that can be highlighted.
        Control Btn(string title, string explain, EventHandler click)
        {
            FlowLayoutPanel p = new FlowLayoutPanel(); p.FlowDirection = FlowDirection.TopDown; p.WrapContents = false;
            p.AutoSize = true; p.Margin = new Padding(6, 4, 6, 6);
            Button b = new Button();
            b.Text = title;
            b.TextAlign = ContentAlignment.MiddleLeft;
            b.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = Card; b.ForeColor = Color.White;
            b.Size = new Size(300, 44); b.Margin = Padding.Empty; b.Padding = new Padding(10, 0, 6, 0);
            b.Click += click;
            SelectableLabel l = new SelectableLabel(explain, new Font("Segoe UI", 10.5f), Color.FromArgb(185, 187, 205), Back, 300);
            l.Margin = new Padding(2, 4, 0, 0);
            p.Controls.Add(b); p.Controls.Add(l);
            return p;
        }

        static Button Plain(string text, Color c, int w)
        {
            Button b = new Button(); b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(w, 44); b.Margin = new Padding(8, 0, 0, 0);
            b.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            return b;
        }
    }
}
