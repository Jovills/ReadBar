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
    /// Small window that shows progress while a sound file is made.
    class ProgressForm : Form
    {
        public readonly ProgressBar Bar = new ProgressBar();
        public readonly TextBox Info = new SelectableLabel("", new Font("Segoe UI", 11f), Color.White, Color.FromArgb(36, 37, 50), 428);
        public volatile bool Cancelled;

        public ProgressForm(string title)
        {
            Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; TopMost = true; ShowInTaskbar = true;
            ClientSize = new Size(460, 150); Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;
            Info.SetBounds(16, 14, 428, 30); Info.Text = "Starting...";
            Bar.SetBounds(16, 50, 428, 26); Bar.Maximum = 100;
            Button c = new Button(); c.Text = "Cancel"; c.FlatStyle = FlatStyle.Flat; c.FlatAppearance.BorderSize = 0;
            c.BackColor = Color.FromArgb(150, 44, 44); c.ForeColor = Color.White; c.SetBounds(324, 92, 120, 40);
            c.Click += delegate { Cancelled = true; Info.Text = "Stopping..."; };
            Controls.Add(Info); Controls.Add(Bar); Controls.Add(c);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { Cancelled = true; base.OnFormClosing(e); }
    }
}
