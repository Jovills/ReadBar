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
    /// Shows the text being read in big letters, with the word and sentence being read highlighted.
    class ReaderView : Control
    {
        string content = "";
        public int WordStart = -1, WordEnd = -1, SentStart = -1, SentEnd = -1;
        public Color Back = Color.FromArgb(251, 246, 233), Fore = Color.FromArgb(27, 27, 27),
                     WordBack = Color.FromArgb(249, 200, 70), WordFore = Color.Black, SentBack = Color.FromArgb(255, 240, 179);
        public bool ShowWord = true, ShowSentence = true;
        public event Action<int> WordClicked;
        Font font = new Font("Segoe UI", 22f);
        class Tok { public int Start, End; public string S; public float X, W; public int Line; }
        readonly List<Tok> toks = new List<Tok>();
        readonly List<float> lineTop = new List<float>();
        readonly List<int> lineFirst = new List<int>();
        readonly Dictionary<string, float> widths = new Dictionary<string, float>();
        float lineH = 30, spaceW = 6, margin = 24;
        int contentH;
        readonly VScrollBar bar = new VScrollBar();
        DateTime userScrolled = DateTime.MinValue;
        bool needLayout = true;

        public ReaderView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            bar.Dock = DockStyle.Right;
            bar.Scroll += delegate { userScrolled = DateTime.Now; Invalidate(); };
            Controls.Add(bar);
            Cursor = Cursors.Hand;
        }

        public string Content { get { return content; } set { content = value ?? ""; WordStart = WordEnd = SentStart = SentEnd = -1; bar.Value = 0; needLayout = true; Invalidate(); } }

        public void SetFont(string family, float size)
        {
            try { font = new Font(family, size); } catch { font = new Font("Segoe UI", size); }
            widths.Clear(); needLayout = true; Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); needLayout = true; }

        float Measure(string w)
        {
            float f;
            if (widths.TryGetValue(w, out f)) return f;
            f = TextRenderer.MeasureText(w, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            widths[w] = f;
            return f;
        }

        void DoLayout()
        {
            needLayout = false;
            toks.Clear(); lineTop.Clear(); lineFirst.Clear();
            spaceW = Math.Max(3, Measure("a a") - Measure("aa"));
            lineH = font.Height * 1.5f;
            margin = Math.Max(16, font.Height * 0.8f);
            float maxW = Math.Max(50, ClientSize.Width - bar.Width - margin * 2);
            float x = 0, y = margin;
            int line = 0;
            lineTop.Add(y); lineFirst.Add(0);
            int i = 0, n = content.Length;
            bool lineHasWords = false;
            while (i < n)
            {
                if (char.IsWhiteSpace(content[i]))
                {
                    if (content[i] == '\n' && lineHasWords)
                    {
                        y += lineH * 1.5f; x = 0; line++; lineTop.Add(y); lineFirst.Add(toks.Count); lineHasWords = false;
                    }
                    i++; continue;
                }
                int j = i;
                while (j < n && !char.IsWhiteSpace(content[j])) j++;
                string w = content.Substring(i, j - i);
                float ww = Measure(w);
                if (lineHasWords && x + ww > maxW)
                {
                    y += lineH; x = 0; line++; lineTop.Add(y); lineFirst.Add(toks.Count);
                }
                Tok t = new Tok(); t.Start = i; t.End = j; t.S = w; t.X = margin + x; t.W = ww; t.Line = line;
                toks.Add(t);
                x += ww + spaceW; lineHasWords = true;
                i = j;
            }
            contentH = (int)(y + lineH + margin);
            bar.Minimum = 0;
            bar.Maximum = Math.Max(0, contentH);
            bar.LargeChange = Math.Max(1, ClientSize.Height);
            bar.SmallChange = (int)lineH;
            if (bar.Value > Math.Max(0, bar.Maximum - bar.LargeChange)) bar.Value = Math.Max(0, bar.Maximum - bar.LargeChange);
        }

        int Scroll { get { return bar.Value; } set { bar.Value = Math.Max(0, Math.Min(Math.Max(0, bar.Maximum - bar.LargeChange + 1), value)); } }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Scroll = Scroll - (int)(e.Delta / 120.0 * lineH * 3);
            userScrolled = DateTime.Now;
            Invalidate();
        }

        /// Highlights a word and sentence, and scrolls so the word can be seen.
        public void SetHighlight(int ws, int we, int ss, int se)
        {
            if (ws == WordStart && we == WordEnd && ss == SentStart && se == SentEnd) return;
            WordStart = ws; WordEnd = we; SentStart = ss; SentEnd = se;
            if (needLayout) DoLayout();
            int at = ws >= 0 ? ws : ss;
            if (at >= 0 && (DateTime.Now - userScrolled).TotalSeconds > 4)
            {
                for (int i = 0; i < toks.Count; i++)
                    if (toks[i].End > at)
                    {
                        float top = lineTop[toks[i].Line];
                        if (top < Scroll + lineH * 0.5f || top > Scroll + ClientSize.Height - lineH * 2.2f)
                            Scroll = (int)(top - ClientSize.Height / 3f);
                        break;
                    }
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || WordClicked == null) return;
            float y = e.Y + Scroll;
            foreach (Tok t in toks)
            {
                float top = lineTop[t.Line];
                if (y >= top && y < top + lineH && e.X >= t.X - spaceW / 2 && e.X < t.X + t.W + spaceW / 2) { WordClicked(t.Start); return; }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (needLayout) DoLayout();
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Back);
            int sc = Scroll;
            int textTop = (int)((lineH - font.Height) / 2);
            using (SolidBrush sentB = new SolidBrush(SentBack))
            using (SolidBrush wordB = new SolidBrush(WordBack))
            {
                for (int li = 0; li < lineTop.Count; li++)
                {
                    float y = lineTop[li] - sc;
                    if (y + lineH < 0) continue;
                    if (y > ClientSize.Height) break;
                    int first = lineFirst[li], last = li + 1 < lineFirst.Count ? lineFirst[li + 1] : toks.Count;
                    for (int k = first; k < last; k++)
                    {
                        Tok t = toks[k];
                        bool inSent = ShowSentence && SentStart >= 0 && t.Start >= SentStart && t.End <= SentEnd;
                        bool inWord = ShowWord && WordStart >= 0 && t.Start < WordEnd && t.End > WordStart;
                        if (inSent)
                        {
                            bool nextIn = k + 1 < last && toks[k + 1].End <= SentEnd;
                            g.FillRectangle(sentB, t.X - 3, y + 2, t.W + (nextIn ? spaceW : 0) + 6, lineH - 4);
                        }
                        if (inWord)
                            using (System.Drawing.Drawing2D.GraphicsPath gp = FlatButton.Rounded(new RectangleF(t.X - 5, y + 1, t.W + 10, lineH - 2), lineH * 0.2f))
                                g.FillPath(wordB, gp);
                        TextRenderer.DrawText(g, t.S, font, new Point((int)t.X, (int)y + textTop), inWord ? WordFore : Fore, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    }
                }
            }
            if (content.Length == 0)
                TextRenderer.DrawText(g, "Highlight some text and press Read. It will show up here, and you can follow the words as they are read.",
                    font, new Rectangle(24, 24, Math.Max(10, ClientSize.Width - bar.Width - 48), ClientSize.Height - 48), Fore, TextFormatFlags.WordBreak);
        }
    }

    /// The reading window: the text with the current word highlighted, plus back / play / forward / repeat.
    class ReaderForm : Form
    {
        public readonly ReaderView View = new ReaderView();
        public readonly FlatButton BtnBack, BtnPlay, BtnFwd, BtnRepeat, BtnSmaller, BtnBigger, BtnTheme, BtnSave;
        public Action OnBack, OnPlay, OnForward, OnRepeat, OnSave, OnSettingsChanged;
        readonly Settings settings;
        static readonly string[] Themes = { "cream", "yellow", "white", "blue", "dark" };

        public ReaderForm(Settings settings)
        {
            this.settings = settings;
            Text = "ReadBar - follow along";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(360, 220);
            Size = new Size(settings.ReaderW, settings.ReaderH);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Point p = settings.ReaderX > -30000 && settings.ReaderX != -1 ? new Point(settings.ReaderX, settings.ReaderY) : new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + wa.Height / 4);
            bool visible = false;
            foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(new Rectangle(p, Size))) visible = true;
            Location = visible ? p : new Point(wa.Left + 80, wa.Top + 120);
            BackColor = Color.FromArgb(30, 31, 42);

            FlowLayoutPanel tb = new FlowLayoutPanel();
            tb.Dock = DockStyle.Top; tb.Height = 48; tb.Padding = new Padding(4); tb.BackColor = Color.FromArgb(30, 31, 42); tb.WrapContents = false;
            ToolTip tips = new ToolTip(); tips.ShowAlways = true;
            BtnBack = Btn(tb, tips, "", Glyph.Back, 44, "Back one sentence", delegate { if (OnBack != null) OnBack(); });
            BtnPlay = Btn(tb, tips, "", Glyph.Play, 52, "Pause / continue", delegate { if (OnPlay != null) OnPlay(); });
            BtnFwd = Btn(tb, tips, "", Glyph.Forward, 44, "Forward one sentence", delegate { if (OnForward != null) OnForward(); });
            BtnRepeat = Btn(tb, tips, "", Glyph.Update, 44, "Read this sentence again", delegate { if (OnRepeat != null) OnRepeat(); });
            BtnRepeat.GlyphColor = Color.FromArgb(220, 220, 230);
            Spacer(tb, 16);
            BtnSmaller = Btn(tb, tips, "A−", Glyph.None, 44, "Smaller text", delegate { ChangeSize(-2); });
            BtnBigger = Btn(tb, tips, "A+", Glyph.None, 44, "Bigger text", delegate { ChangeSize(2); });
            BtnTheme = Btn(tb, tips, "◐", Glyph.None, 44, "Change colours", delegate { NextTheme(); });
            Spacer(tb, 16);
            BtnSave = Btn(tb, tips, "Save sound", Glyph.None, 110, "Save this text as a sound file", delegate { if (OnSave != null) OnSave(); });

            View.Dock = DockStyle.Fill;
            Controls.Add(View);
            Controls.Add(tb);
            ApplyLook();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE: never steals focus from your document*/ | 0x8 /*TOPMOST*/;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }   // just hide; it comes back next time you read
            base.OnFormClosing(e);
        }

        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); RememberPlace(); }
        protected override void OnMove(EventArgs e) { base.OnMove(e); if (Visible) RememberPlace(); }

        void RememberPlace()
        {
            if (WindowState != FormWindowState.Normal) return;
            settings.ReaderX = Left; settings.ReaderY = Top; settings.ReaderW = Width; settings.ReaderH = Height;
        }

        static FlatButton Btn(FlowLayoutPanel tb, ToolTip tips, string text, Glyph g, int w, string tip, EventHandler click)
        {
            FlatButton b = new FlatButton();
            b.Text = text; b.Glyph = g; b.Size = new Size(w, 38); b.Margin = new Padding(3, 1, 3, 1);
            b.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            b.Click += click;
            tips.SetToolTip(b, tip);
            tb.Controls.Add(b);
            return b;
        }
        static void Spacer(FlowLayoutPanel tb, int w) { Panel p = new Panel(); p.Size = new Size(w, 10); p.Margin = Padding.Empty; tb.Controls.Add(p); }

        void ChangeSize(int d)
        {
            settings.ReaderFontSize = Math.Max(12, Math.Min(60, settings.ReaderFontSize + d));
            ApplyLook();
            if (OnSettingsChanged != null) OnSettingsChanged();
        }

        void NextTheme()
        {
            int i = Array.IndexOf(Themes, settings.ReaderTheme);
            settings.ReaderTheme = Themes[(i + 1 + Themes.Length) % Themes.Length];
            ApplyLook();
            if (OnSettingsChanged != null) OnSettingsChanged();
        }

        /// Text size, font and colours from the settings.
        public void ApplyLook()
        {
            View.SetFont(settings.ReaderFont, settings.ReaderFontSize);
            View.ShowWord = settings.HighlightWord; View.ShowSentence = settings.HighlightSentence;
            switch (settings.ReaderTheme)
            {
                case "yellow": Look(0xFFF8C6, 0x111111, 0xFFE38A, 0x2B7DE9, 0xFFFFFF); break;
                case "white": Look(0xFFFFFF, 0x111111, 0xE3EEFF, 0x2B7DE9, 0xFFFFFF); break;
                case "blue": Look(0xE8F0FA, 0x102030, 0xFFF5C2, 0xF9C846, 0x000000); break;
                case "dark": Look(0x1E1F2A, 0xECECEC, 0x2E3550, 0x2B7DE9, 0xFFFFFF); break;
                default: Look(0xFBF6E9, 0x1B1B1B, 0xFFF0B3, 0xF9C846, 0x000000); break;   // cream
            }
            View.Invalidate();
        }

        void Look(int back, int fore, int sent, int word, int wordFore)
        {
            View.Back = Color.FromArgb(back | unchecked((int)0xFF000000)); View.Fore = Color.FromArgb(fore | unchecked((int)0xFF000000));
            View.SentBack = Color.FromArgb(sent | unchecked((int)0xFF000000)); View.WordBack = Color.FromArgb(word | unchecked((int)0xFF000000));
            View.WordFore = Color.FromArgb(wordFore | unchecked((int)0xFF000000));
        }
    }
}
