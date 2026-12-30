using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ReadBar
{
    /// Text in ReadBar's own windows that you can highlight with the mouse (and then read with F2),
    /// looking just like a normal label.
    class SelectableLabel : TextBox
    {
        public SelectableLabel(string text, Font font, Color fore, Color back, int width)
        {
            ReadOnly = true; BorderStyle = BorderStyle.None; Multiline = true; WordWrap = true;
            TabStop = false; Cursor = Cursors.IBeam; ShortcutsEnabled = true;
            Font = font; ForeColor = fore; BackColor = back;
            Text = text;
            if (width <= 0)   // as wide as the text, on one line
            {
                Size one = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.TextBoxControl);
                Width = one.Width + 8; Height = one.Height + 4;
            }
            else
            {
                Width = width;
                Height = TextRenderer.MeasureText(text, font, new Size(width - 4, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 4;
            }
        }

        public void Fit() { Size one = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.TextBoxControl); Width = Math.Max(Width, one.Width + 8); }
    }

    /// A checkbox or round choice button whose text can be highlighted (the box is clicked, the text is selectable).
    class ChoiceRow : FlowLayoutPanel
    {
        public readonly ButtonBase Box;
        public readonly SelectableLabel Label;

        public ChoiceRow(ButtonBase box, string text, Font font, Color fore, Color back, int textWidth)
        {
            Box = box;
            AutoSize = true; WrapContents = false; Margin = new Padding(6, 2, 3, 2); BackColor = back;
            box.Text = ""; box.AutoSize = true; box.Margin = new Padding(0, 4, 0, 0);
            Label = new SelectableLabel(text, font, fore, back, textWidth);
            Label.Margin = new Padding(2, 4, 0, 0);
            Controls.Add(box); Controls.Add(Label);
        }

        public bool On { get { CheckBox c = Box as CheckBox; if (c != null) return c.Checked; return ((RadioButton)Box).Checked; } }
        public bool IsRadio { get { return Box is RadioButton; } }
    }

    /// Turns the controls in a window into text that can be read aloud.
    static class ReadableText
    {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref Point p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);

        /// Reads text aloud (set by the bar when it starts).
        public static Action<string> Say;
        static ComboBox openCombo;

        /// The green "Read this window aloud" button.
        public static Button ReadButton(Control root)
        {
            Button b = new Button();
            b.Text = "▶  Read this window aloud";
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.FromArgb(38, 132, 64); b.ForeColor = Color.White;
            b.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
            b.AutoSize = true; b.Padding = new Padding(10, 4, 10, 4); b.Margin = new Padding(3, 6, 3, 4);
            b.Click += delegate { if (Say != null) Say(All(root)); };
            return b;
        }

        /// Lets F2 read the choices of drop-down lists while they are open.
        public static void Track(Control root)
        {
            foreach (Control c in root.Controls)
            {
                ComboBox cb = c as ComboBox;
                if (cb != null)
                {
                    cb.DropDown += delegate { openCombo = cb; };
                    cb.DropDownClosed += delegate { if (openCombo == cb) openCombo = null; };
                }
                Track(c);
            }
        }

        /// If a drop-down list is open: the choice under the mouse.
        public static string OpenListItem()
        {
            ComboBox cb = openCombo;
            if (cb == null || !cb.DroppedDown) return null;
            IntPtr h = WindowFromPoint(Cursor.Position);
            StringBuilder cls = new StringBuilder(32); GetClassName(h, cls, 32);
            if (cls.ToString() != "ComboLBox") return Of(cb);
            Point p = Cursor.Position; ScreenToClient(h, ref p);
            int r = SendMessage(h, 0x01A9 /*LB_ITEMFROMPOINT*/, IntPtr.Zero, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF))).ToInt32();
            int index = r & 0xFFFF;
            if ((r >> 16) != 0 || index < 0 || index >= cb.Items.Count) return Of(cb);
            return Clean(cb.Items[index].ToString()) + ".";
        }

        /// What a single control says, e.g. "Read when I copy it, off."
        public static string Of(Control c)
        {
            if (c == null || !c.Visible) return "";
            ChoiceRow row = c as ChoiceRow;
            if (row != null) return Clean(row.Label.Text) + (row.On ? (row.IsRadio ? ", chosen." : ", on.") : (row.IsRadio ? "." : ", off."));
            CheckBox cb = c as CheckBox;
            if (cb != null) return Clean(cb.Text) + (cb.Checked ? ", on." : ", off.");
            RadioButton rb = c as RadioButton;
            if (rb != null) return Clean(rb.Text) + (rb.Checked ? ", chosen." : ".");
            ComboBox co = c as ComboBox;
            if (co != null) return Clean(co.Text) + ".";
            TrackBar tb = c as TrackBar;
            if (tb != null) return "";
            TextBox t = c as TextBox;
            if (t != null) return Clean(t.SelectionLength > 0 ? t.SelectedText : t.Text);
            return Clean(c.Text);
        }

        /// Everything in a window, top to bottom.
        public static string All(Control root)
        {
            StringBuilder sb = new StringBuilder();
            Collect(root, sb);
            return sb.ToString();
        }

        static void Collect(Control parent, StringBuilder sb)
        {
            List<Control> kids = new List<Control>();
            foreach (Control c in parent.Controls) kids.Add(c);
            // top to bottom; things on the same line (overlapping heights) left to right
            kids.Sort(delegate (Control a, Control b)
            {
                int overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (overlap > Math.Min(a.Height, b.Height) / 2) return a.Left.CompareTo(b.Left);
                return a.Top.CompareTo(b.Top);
            });
            foreach (Control c in kids)
            {
                if (!c.Visible) continue;
                if (c is Button && c.Text.Contains("Read this window")) continue;
                if (c is ChoiceRow) { sb.Append(Of(c)).Append('\n'); continue; }
                if (c is DataGridView)
                {
                    foreach (DataGridViewRow r in ((DataGridView)c).Rows)
                        if (!r.IsNewRow) sb.Append(("" + r.Cells[0].Value) + " is said as " + ("" + r.Cells[1].Value) + ".\n");
                    continue;
                }
                // a row with a label and a choice list: "Bar size: Normal."
                if (c is FlowLayoutPanel && c.Controls.Count == 2 && c.Controls[1] is ComboBox)
                {
                    sb.Append(Of(c.Controls[0]).TrimEnd('.')).Append(": ").Append(Of(c.Controls[1])).Append('\n');
                    continue;
                }
                if (c is CheckBox || c is RadioButton || c is ComboBox || c is TextBox || c is Label || c is Button)
                {
                    string s = Of(c);
                    if (s.Length > 0) { sb.Append(s); if (!s.EndsWith(".") && !s.EndsWith("?") && !s.EndsWith("!")) sb.Append('.'); sb.Append('\n'); }
                }
                else Collect(c, sb);
            }
        }

        /// The text of whatever is under the mouse pointer, if it is in one of ReadBar's windows.
        public static string UnderMouse()
        {
            string item = OpenListItem();
            if (item != null) return item;
            Control c = Control.FromChildHandle(WindowFromPoint(Cursor.Position));
            if (c == null) return null;
            // the box or the text of a checkbox row: read it with on / off
            if (c.Parent is ChoiceRow) return Of(c.Parent);
            // a label next to a choice list: read both ("Bar size: Normal")
            if (c.Parent is FlowLayoutPanel && !(c.Parent is ChoiceRow) && !(c is ComboBox) && c.Parent.Controls.Count == 2 && c.Parent.Controls[1] is ComboBox)
                return Of(c) + ": " + Of(c.Parent.Controls[1]);
            string s = Of(c);
            return s.Length > 0 ? s : null;
        }

        static string Clean(string s)
        {
            if (s == null) return "";
            // a copied Windows message box has lines of dashes around the title
            s = System.Text.RegularExpressions.Regex.Replace(s, @"-{5,}", "");
            s = s.Replace("\r", "").Replace("\n", ". ").Replace("...", "").Replace("✕", "").Replace("▶", "").Replace("  ", " ");
            return s.Trim();
        }
    }
}
