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
    /// Settings window for keyboard shortcuts.
    class ShortcutsForm : Form
    {
        readonly Dictionary<string, int[]> keys = new Dictionary<string, int[]>();
        readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
        string capturing;
        readonly TextBox hint;

        public Dictionary<string, int[]> Keys2 { get { return keys; } }

        public ShortcutsForm(Dictionary<string, int[]> current, ICollection<string> failed)
        {
            foreach (KeyValuePair<string, int[]> kv in current) keys[kv.Key] = new int[] { kv.Value[0], kv.Value[1] };
            Text = "ReadBar - keyboard shortcuts";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50);
            ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;

            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 3; t.AutoSize = true; t.Padding = new Padding(16); t.Dock = DockStyle.Top;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            SelectableLabel head = new SelectableLabel("Click a shortcut, then press the new keys.", new Font("Segoe UI", 12f, FontStyle.Bold), Color.White, BackColor, 0);
            head.Margin = new Padding(3, 3, 3, 12);
            FlowLayoutPanel top = new FlowLayoutPanel(); top.AutoSize = true; top.FlowDirection = FlowDirection.TopDown; top.Margin = Padding.Empty;
            top.Controls.Add(ReadableText.ReadButton(t)); top.Controls.Add(head);
            t.Controls.Add(top, 0, 0); t.SetColumnSpan(top, 3);

            for (int i = 0; i < Shortcuts.Ids.Length; i++)
            {
                string id = Shortcuts.Ids[i];
                SelectableLabel l = new SelectableLabel(Shortcuts.Names[i], Font, Color.White, BackColor, 0);
                l.Anchor = AnchorStyles.Left; l.Margin = new Padding(3, 8, 16, 8);
                Button b = new Button();
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = Color.FromArgb(90, 94, 120);
                b.BackColor = Color.FromArgb(52, 54, 70); b.ForeColor = Color.White;
                b.Dock = DockStyle.Fill; b.Height = 38; b.Margin = new Padding(3, 4, 3, 4);
                b.Click += delegate { StartCapture(id); };
                buttons[id] = b;
                Button clear = new Button();
                clear.Text = "✕"; clear.FlatStyle = FlatStyle.Flat; clear.FlatAppearance.BorderSize = 0;
                clear.BackColor = Color.FromArgb(52, 54, 70); clear.ForeColor = Color.White;
                clear.Dock = DockStyle.Fill; clear.Margin = new Padding(3, 4, 3, 4);
                clear.Click += delegate { capturing = null; keys[id] = new int[] { 0, 0 }; Refresh2(); };
                new ToolTip().SetToolTip(clear, "No shortcut");
                t.Controls.Add(l, 0, i + 1); t.Controls.Add(b, 1, i + 1); t.Controls.Add(clear, 2, i + 1);
            }
            hint = new SelectableLabel("", Font, Color.FromArgb(255, 200, 80), BackColor, 560);
            hint.Height = 54; hint.Dock = DockStyle.Fill;
            t.Controls.Add(hint, 0, Shortcuts.Ids.Length + 1); t.SetColumnSpan(hint, 3);

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(12, 8, 12, 8);
            Button ok = MakeBottom("Save", Color.FromArgb(38, 132, 64)); ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Button cancel = MakeBottom("Cancel", Color.FromArgb(52, 54, 70)); cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Button reset = MakeBottom("Reset all", Color.FromArgb(52, 54, 70));
            reset.Click += delegate { capturing = null; foreach (string id in Shortcuts.Ids) keys[id] = Shortcuts.Default(id); Refresh2(); };
            bottom.Controls.Add(ok); bottom.Controls.Add(cancel); bottom.Controls.Add(reset);

            Controls.Add(t);
            Controls.Add(bottom);
            ClientSize = new Size(Math.Max(620, t.PreferredSize.Width), t.PreferredSize.Height + bottom.Height);
            if (failed != null && failed.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (string id in failed) names.Add(Shortcuts.Names[Array.IndexOf(Shortcuts.Ids, id)]);
                hint.Text = "These shortcuts are used by another program, so they don't work now: " + string.Join(", ", names.ToArray()) + ". Choose other keys.";
            }
            Refresh2();
        }

        Button MakeBottom(string text, Color c)
        {
            Button b = new Button();
            b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(120, 40); b.Margin = new Padding(6, 0, 0, 0);
            return b;
        }

        void StartCapture(string id)
        {
            capturing = id;
            Refresh2();
            hint.Text = "Press the new keys now (for example F2, or Ctrl + Shift + R).  Esc = cancel.";
        }

        void Refresh2()
        {
            foreach (string id in Shortcuts.Ids)
            {
                Button b = buttons[id];
                if (id == capturing) { b.Text = "Press keys..."; b.BackColor = Color.FromArgb(27, 120, 190); }
                else { b.Text = Shortcuts.Describe(keys[id][0], keys[id][1]); b.BackColor = Color.FromArgb(52, 54, 70); }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (capturing == null) return base.ProcessCmdKey(ref msg, keyData);
            Keys code = keyData & System.Windows.Forms.Keys.KeyCode;
            if (code == System.Windows.Forms.Keys.ShiftKey || code == System.Windows.Forms.Keys.ControlKey || code == System.Windows.Forms.Keys.Menu ||
                code == System.Windows.Forms.Keys.LWin || code == System.Windows.Forms.Keys.RWin) return true;   // wait for the real key
            if (code == System.Windows.Forms.Keys.Escape) { capturing = null; hint.Text = ""; Refresh2(); return true; }
            int mods = 0;
            if ((keyData & System.Windows.Forms.Keys.Control) != 0) mods |= Shortcuts.MOD_CTRL;
            if ((keyData & System.Windows.Forms.Keys.Alt) != 0) mods |= Shortcuts.MOD_ALT;
            if ((keyData & System.Windows.Forms.Keys.Shift) != 0) mods |= Shortcuts.MOD_SHIFT;
            int vk = (int)code;
            bool plainTyping = (mods == 0 || mods == Shortcuts.MOD_SHIFT) &&
                ((vk >= 0x30 && vk <= 0x5A) || code == System.Windows.Forms.Keys.Space || code == System.Windows.Forms.Keys.Return ||
                 code == System.Windows.Forms.Keys.Back || code == System.Windows.Forms.Keys.Tab || (vk >= 0xBA && vk <= 0xE2));
            if (plainTyping)
            {
                hint.Text = "That key is used for typing. Use an F-key (F1-F12), or add Ctrl or Alt.";
                return true;
            }
            string id = capturing;
            capturing = null;
            hint.Text = "";
            foreach (string other in Shortcuts.Ids)
                if (other != id && keys[other][0] == mods && keys[other][1] == vk)
                {
                    keys[other] = new int[] { 0, 0 };
                    hint.Text = Shortcuts.Describe(mods, vk) + " was used for \"" + Shortcuts.Names[Array.IndexOf(Shortcuts.Ids, other)] + "\". It now does this instead.";
                }
            keys[id] = new int[] { mods, vk };
            Refresh2();
            return true;
        }
    }
}
