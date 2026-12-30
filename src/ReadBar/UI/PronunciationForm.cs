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
    /// Window for editing the pronunciation list.
    class PronunciationForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        public Action<string, string> Test;   // (text, lang)

        public PronunciationForm()
        {
            Text = "ReadBar - how words are said";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(760, 520); MinimumSize = new Size(560, 360);
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;

            SelectableLabel helpText = new SelectableLabel("Write a word the way it is written, and how ReadBar should say it. For example: \"CS2\" → \"C S to\", or a name the voice says wrong. Click a cell and press F2 to hear it.",
                Font, Color.White, BackColor, 700);
            FlowLayoutPanel help = new FlowLayoutPanel(); help.Dock = DockStyle.Top; help.AutoSize = true; help.FlowDirection = FlowDirection.TopDown;
            help.Padding = new Padding(12, 6, 12, 6);
            help.Controls.Add(ReadableText.ReadButton(this)); help.Controls.Add(helpText);
            help.Resize += delegate { helpText.Width = Math.Max(200, help.ClientSize.Width - 30); };

            grid.Dock = DockStyle.Fill;
            grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;   // F2 reads the selected cell
            grid.BackgroundColor = Color.FromArgb(44, 46, 60);
            grid.BorderStyle = BorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(52, 54, 70);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            grid.DefaultCellStyle.BackColor = Color.FromArgb(44, 46, 60);
            grid.DefaultCellStyle.ForeColor = Color.White;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(40, 110, 200);
            grid.RowHeadersVisible = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.RowTemplate.Height = 34;
            grid.ColumnHeadersHeight = 34;
            grid.Columns.Add("write", "Written");
            grid.Columns.Add("say", "Say it as");
            DataGridViewComboBoxColumn lang = new DataGridViewComboBoxColumn();
            lang.Name = "lang"; lang.HeaderText = "Language";
            lang.Items.AddRange(new object[] { "Both", "Danish", "English" });
            lang.FlatStyle = FlatStyle.Flat;
            grid.Columns.Add(lang);
            grid.Columns[2].FillWeight = 50;
            foreach (Lexicon.Entry e in Lexicon.Entries)
                grid.Rows.Add(e.Write, e.Say, e.Lang == "da" ? "Danish" : e.Lang == "en" ? "English" : "Both");
            grid.DefaultValuesNeeded += delegate (object s, DataGridViewRowEventArgs e) { e.Row.Cells[2].Value = "Both"; };

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(10, 8, 10, 8); bottom.FlowDirection = FlowDirection.RightToLeft;
            Button save = B("Save", Color.FromArgb(38, 132, 64)); save.Click += delegate { SaveList(); DialogResult = DialogResult.OK; Close(); };
            Button cancel = B("Cancel", Color.FromArgb(52, 54, 70)); cancel.Click += delegate { Close(); };
            Button del = B("Delete row", Color.FromArgb(52, 54, 70));
            del.Click += delegate { foreach (DataGridViewRow r in grid.SelectedRows) if (!r.IsNewRow) grid.Rows.Remove(r); if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow && grid.SelectedRows.Count == 0) grid.Rows.Remove(grid.CurrentRow); };
            Button test = B("▶ Test", Color.FromArgb(38, 132, 64));
            test.Click += delegate
            {
                if (grid.CurrentRow == null || Test == null) return;
                object say = grid.CurrentRow.Cells[1].Value; object lg = grid.CurrentRow.Cells[2].Value;
                if (say != null) Test(say.ToString(), "" + lg == "English" ? "en" : "" + lg == "Danish" ? "da" : "");
            };
            bottom.Controls.Add(save); bottom.Controls.Add(cancel); bottom.Controls.Add(del); bottom.Controls.Add(test);

            Controls.Add(grid); Controls.Add(help); Controls.Add(bottom);
        }

        static Button B(string t, Color c)
        {
            Button b = new Button(); b.Text = t; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(130, 40); b.Margin = new Padding(6, 0, 0, 0);
            return b;
        }

        void SaveList()
        {
            grid.EndEdit();
            List<Lexicon.Entry> l = new List<Lexicon.Entry>();
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (r.IsNewRow) continue;
                string w = "" + r.Cells[0].Value, sy = "" + r.Cells[1].Value, lg = "" + r.Cells[2].Value;
                if (w.Trim().Length == 0) continue;
                l.Add(Lexicon.Make(w, sy, lg == "Danish" ? "da" : lg == "English" ? "en" : "all"));
            }
            Lexicon.Save(l);
        }
    }
}
