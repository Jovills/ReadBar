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
    /// Full-screen overlay: drag a box around the text you want read.
    class SnipForm : Form
    {
        readonly Bitmap shot;
        readonly Rectangle virt;
        Point start; Rectangle sel; bool down;
        public Bitmap Result;

        public SnipForm()
        {
            virt = SystemInformation.VirtualScreen;
            shot = new Bitmap(virt.Width, virt.Height);
            using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(virt.Location, Point.Empty, virt.Size);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virt;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            Text = "ReadBar - draw a box";
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } base.OnKeyDown(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
            down = true; start = e.Location; sel = new Rectangle(e.Location, Size.Empty); Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!down) return;
            Rectangle old = sel;
            sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
            Rectangle inv = Rectangle.Union(old, sel); inv.Inflate(6, 6);
            Invalidate(inv);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!down) return;
            down = false;
            if (sel.Width < 8 || sel.Height < 8) { sel = Rectangle.Empty; Invalidate(); return; }
            Result = shot.Clone(sel, shot.PixelFormat);
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(shot, 0, 0);
            using (Region dim = new Region(ClientRectangle))
            {
                if (sel.Width > 0) dim.Exclude(sel);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRegion(b, dim);
            }
            if (sel.Width > 0)
                using (Pen p = new Pen(Color.FromArgb(27, 155, 230), 3)) g.DrawRectangle(p, sel);
            // instructions on the main screen
            Rectangle ps = Screen.PrimaryScreen.Bounds;
            string msg = "Drag a box around the text you want read.   Esc = cancel";
            using (Font f = new Font("Segoe UI", 16f, FontStyle.Bold))
            {
                Size sz = TextRenderer.MeasureText(msg, f);
                Rectangle r = new Rectangle(ps.X - virt.X + (ps.Width - sz.Width) / 2 - 16, ps.Y - virt.Y + 30, sz.Width + 32, sz.Height + 16);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 30, 31, 42))) g.FillRectangle(b, r);
                TextRenderer.DrawText(g, msg, f, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) shot.Dispose(); base.Dispose(disposing); }
    }
}
