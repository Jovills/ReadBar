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
            Width = width;
            Height = TextRenderer.MeasureText(text, font, new Size(width - 4, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 4;
        }
    }

    /// Turns the controls in a window into text that can be read aloud.
    static class ReadableText
    {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);

        /// What a single control says, e.g. "Read when I copy it, off."
        public static string Of(Control c)
        {
            if (c == null || !c.Visible) return "";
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
            kids.Sort(delegate (Control a, Control b) { int d = a.Top.CompareTo(b.Top); return d != 0 ? d : a.Left.CompareTo(b.Left); });
            foreach (Control c in kids)
            {
                if (!c.Visible) continue;
                if (c is Button && c.Text.Contains("Read this window")) continue;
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
            Control c = Control.FromChildHandle(WindowFromPoint(Cursor.Position));
            if (c == null) return null;
            // a label next to a choice list: read both ("Bar size: Normal")
            if (c.Parent is FlowLayoutPanel && !(c is ComboBox) && c.Parent.Controls.Count == 2 && c.Parent.Controls[1] is ComboBox)
                return Of(c) + ": " + Of(c.Parent.Controls[1]);
            string s = Of(c);
            return s.Length > 0 ? s : null;
        }

        static string Clean(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", "").Replace("\n", ". ").Replace("...", "").Replace("✕", "").Replace("▶", "").Replace("  ", " ");
            return s.Trim();
        }
    }
}
