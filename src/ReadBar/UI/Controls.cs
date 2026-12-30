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
    enum Glyph { None, Play, Pause, Stop, Picture, Update, Back, Forward, Close }

    /// Custom-drawn button: big clear icons, never takes keyboard focus.
    class FlatButton : Control
    {
        public Glyph Glyph;
        Color glyphColor = Color.FromArgb(27, 155, 230);
        public Color GlyphColor { get { return glyphColor; } set { if (glyphColor != value) { glyphColor = value; Invalidate(); } } }
        public Color HoverColor = Color.FromArgb(62, 64, 82);
        public Color DownColor = Color.FromArgb(82, 86, 110);
        bool hover, down;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
            ForeColor = Color.White;
            BackColor = Color.FromArgb(44, 46, 60);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        public void SetGlyph(Glyph g) { if (Glyph != g) { Glyph = g; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color bg = down ? DownColor : hover ? HoverColor : BackColor;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            int r = Math.Max(4, Math.Min(Width, Height) / 6);
            using (System.Drawing.Drawing2D.GraphicsPath path = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), r))
            using (SolidBrush b = new SolidBrush(bg))
                g.FillPath(b, path);

            float size = Math.Min(Width, Height) * 0.62f;
            float cx = Width / 2f, cy = Height / 2f;
            if (Glyph == Glyph.Play)
            {
                // green "play" triangle
                PointF[] tri = { new PointF(cx - size * 0.38f, cy - size * 0.5f), new PointF(cx - size * 0.38f, cy + size * 0.5f), new PointF(cx + size * 0.52f, cy) };
                using (SolidBrush b = new SolidBrush(Enabled ? Color.FromArgb(141, 198, 63) : Color.Gray)) g.FillPolygon(b, tri);
                using (Pen pen = new Pen(Color.FromArgb(141, 198, 63), size * 0.08f)) { pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round; g.DrawPolygon(pen, tri); }
            }
            else if (Glyph == Glyph.Pause)
            {
                float w = size * 0.3f, h = size * 0.95f, gap = size * 0.16f;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(226, 35, 26)))
                {
                    using (System.Drawing.Drawing2D.GraphicsPath p1 = Rounded(new RectangleF(cx - gap / 2 - w, cy - h / 2, w, h), w * 0.18f)) g.FillPath(b, p1);
                    using (System.Drawing.Drawing2D.GraphicsPath p2 = Rounded(new RectangleF(cx + gap / 2, cy - h / 2, w, h), w * 0.18f)) g.FillPath(b, p2);
                }
            }
            else if (Glyph == Glyph.Stop)
            {
                float w = size * 0.72f;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(226, 35, 26)))
                using (System.Drawing.Drawing2D.GraphicsPath p1 = Rounded(new RectangleF(cx - w / 2, cy - w / 2, w, w), w * 0.12f)) g.FillPath(b, p1);
            }
            else if (Glyph == Glyph.Close)
            {
                // red X: close ReadBar
                float xr = size * 0.36f;
                using (Pen pen = new Pen(Color.FromArgb(235, 70, 60), Math.Max(2.5f, size * 0.16f)))
                {
                    pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, cx - xr, cy - xr, cx + xr, cy + xr);
                    g.DrawLine(pen, cx + xr, cy - xr, cx - xr, cy + xr);
                }
            }
            else if (Glyph == Glyph.Back || Glyph == Glyph.Forward)
            {
                // |◀  and  ▶|  : one sentence back / forward
                float h = size * 0.7f, w = size * 0.55f, bw = Math.Max(2f, size * 0.12f);
                float dir = Glyph == Glyph.Back ? -1 : 1;
                PointF tip = new PointF(cx + dir * w * 0.45f, cy);
                PointF[] tri = { new PointF(cx - dir * w * 0.45f, cy - h / 2), new PointF(cx - dir * w * 0.45f, cy + h / 2), tip };
                using (SolidBrush b = new SolidBrush(Color.FromArgb(225, 225, 235)))
                {
                    g.FillPolygon(b, tri);
                    float bx = Glyph == Glyph.Back ? cx - w * 0.45f - bw * 1.6f : cx + w * 0.45f + bw * 0.6f;
                    g.FillRectangle(b, bx, cy - h / 2, bw, h);
                }
            }
            else if (Glyph == Glyph.Update)
            {
                // round "refresh" arrow
                float rr = size * 0.38f;
                using (Pen pen = new Pen(glyphColor, Math.Max(2f, size * 0.12f)))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawArc(pen, cx - rr, cy - rr, rr * 2, rr * 2, -60, 290);
                }
                double a = -60 * Math.PI / 180;                 // where the arc starts: put the arrow head there
                float ex = cx + (float)(rr * Math.Cos(a)), ey = cy + (float)(rr * Math.Sin(a));
                float hs = size * 0.22f;
                PointF[] head = { new PointF(ex + hs * 0.9f, ey - hs * 0.1f), new PointF(ex - hs * 0.35f, ey - hs * 0.75f), new PointF(ex - hs * 0.1f, ey + hs * 0.55f) };
                using (SolidBrush b = new SolidBrush(glyphColor)) g.FillPolygon(b, head);
            }
            else if (Glyph == Glyph.Picture)
            {
                // corner brackets (a box being drawn) with a "T" for text inside
                float w = size * 0.95f, x0 = cx - w / 2, y0 = cy - w / 2, c = w * 0.3f;
                using (Pen pen = new Pen(Color.FromArgb(27, 155, 230), Math.Max(2f, size * 0.1f)))
                {
                    pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLines(pen, new PointF[] { new PointF(x0, y0 + c), new PointF(x0, y0), new PointF(x0 + c, y0) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + w - c, y0), new PointF(x0 + w, y0), new PointF(x0 + w, y0 + c) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + w, y0 + w - c), new PointF(x0 + w, y0 + w), new PointF(x0 + w - c, y0 + w) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + c, y0 + w), new PointF(x0, y0 + w), new PointF(x0, y0 + w - c) });
                }
                using (Pen pen = new Pen(Color.White, Math.Max(2f, size * 0.11f)))
                {
                    pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, cx - w * 0.24f, cy - w * 0.22f, cx + w * 0.24f, cy - w * 0.22f);
                    g.DrawLine(pen, cx, cy - w * 0.22f, cx, cy + w * 0.26f);
                }
            }
            if (!string.IsNullOrEmpty(Text))
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }

        public static System.Drawing.Drawing2D.GraphicsPath Rounded(RectangleF r, float rad)
        {
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
            float d = Math.Max(1f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// Speed slider: drag the blue knob, click anywhere on the line, or use the mouse wheel.
    class SpeedSlider : Control
    {
        int min = 80, max = 1000, val = 200;
        bool vertical, dragging, hover;
        public event EventHandler ValueChanged;
        static readonly Color Blue = Color.FromArgb(27, 155, 230);

        public SpeedSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        public int Minimum { get { return min; } set { min = value; Invalidate(); } }
        public int Maximum { get { return max; } set { max = value; Invalidate(); } }
        public bool Vertical { get { return vertical; } set { vertical = value; Invalidate(); } }
        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(min, Math.Min(max, value));
                if (v == val) return;
                val = v; Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        int Knob { get { return (int)(Math.Min(vertical ? Width : Height, 40) * 0.62); } }
        float Start { get { return Knob / 2f + 2; } }
        float Length { get { return (vertical ? Height : Width) - Knob - 4; } }

        float Pos(int v)
        {
            float t = (v - min) / (float)(max - min);
            return vertical ? Start + (1 - t) * Length : Start + t * Length;   // vertical: faster is up
        }

        int ValueAt(Point p)
        {
            float t = ((vertical ? p.Y : p.X) - Start) / Math.Max(1f, Length);
            if (vertical) t = 1 - t;
            t = Math.Max(0, Math.Min(1, t));
            int v = (int)Math.Round((min + t * (max - min)) / 10.0) * 10;
            return v;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; Capture = true; Value = ValueAt(e.Location); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Value = ValueAt(e.Location); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value = val + (e.Delta > 0 ? 10 : -10); base.OnMouseWheel(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            float th = Math.Max(6, Knob / 3.2f);   // track thickness
            float pos = Pos(val);
            float c = (vertical ? Width : Height) / 2f;
            RectangleF track = vertical ? new RectangleF(c - th / 2, Start, th, Length) : new RectangleF(Start, c - th / 2, Length, th);
            RectangleF fill = vertical ? new RectangleF(c - th / 2, pos, th, Start + Length - pos) : new RectangleF(Start, c - th / 2, pos - Start, th);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(78, 80, 98)))
            using (System.Drawing.Drawing2D.GraphicsPath p = FlatButton.Rounded(track, th / 2)) g.FillPath(b, p);
            if ((vertical ? fill.Height : fill.Width) > 1)
                using (SolidBrush b = new SolidBrush(Blue))
                using (System.Drawing.Drawing2D.GraphicsPath p = FlatButton.Rounded(fill, th / 2)) g.FillPath(b, p);

            // knob: blue circle with two white arrows (slower / faster)
            float k = Knob * (hover || dragging ? 1.08f : 1f);
            float kx = vertical ? c : pos, ky = vertical ? pos : c;
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(sh, kx - k / 2 + 1, ky - k / 2 + 2, k, k);
            using (SolidBrush b = new SolidBrush(Blue)) g.FillEllipse(b, kx - k / 2, ky - k / 2, k, k);
            using (Pen ring = new Pen(Color.White, Math.Max(1.5f, k / 14))) g.DrawEllipse(ring, kx - k / 2, ky - k / 2, k, k);
            float a = k * 0.17f, off = k * 0.2f;
            using (SolidBrush w = new SolidBrush(Color.White))
            {
                if (!vertical)
                {
                    g.FillPolygon(w, new PointF[] { new PointF(kx - off - a, ky), new PointF(kx - off + a * 0.3f, ky - a * 1.1f), new PointF(kx - off + a * 0.3f, ky + a * 1.1f) });
                    g.FillPolygon(w, new PointF[] { new PointF(kx + off + a, ky), new PointF(kx + off - a * 0.3f, ky - a * 1.1f), new PointF(kx + off - a * 0.3f, ky + a * 1.1f) });
                }
                else
                {
                    g.FillPolygon(w, new PointF[] { new PointF(kx, ky - off - a), new PointF(kx - a * 1.1f, ky - off + a * 0.3f), new PointF(kx + a * 1.1f, ky - off + a * 0.3f) });
                    g.FillPolygon(w, new PointF[] { new PointF(kx, ky + off + a), new PointF(kx - a * 1.1f, ky + off - a * 0.3f), new PointF(kx + a * 1.1f, ky + off - a * 0.3f) });
                }
            }
        }
    }
}
