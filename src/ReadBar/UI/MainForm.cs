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
    /// The bar itself: buttons, layout, docking to a screen edge, dragging, window messages.
    /// The other parts of MainForm are in MainForm.*.cs.
    partial class MainForm : Form
    {
        const int MOD_NOREPEAT = 0x4000;
        const int WM_HOTKEY = 0x312, WM_MOUSEACTIVATE = 0x21, WM_DISPLAYCHANGE = 0x7E, WM_WINDOWPOSCHANGED = 0x47;

        readonly Settings settings;
        readonly Speech speech;
        float S;
        int showMsg;
        int appBarMsg;
        bool appBarRegistered, docking;
        volatile int wpm;

        FlowLayoutPanel flow;
        Label grip, lblWpm;
        FlatButton btnPlay, btnStop, btnPic, btnEn, btnDa, btnAuto, btnUpd, btnMenu, btnBack, btnFwd, btnClose;
        ReaderForm reader;
        Session readerSession;
        System.Windows.Forms.Timer readerTimer, clipTimer;
        int lastChunk;
        readonly TypingBuffer typing = new TypingBuffer();
        IntPtr typingWindow;
        DateTime ignoreClipUntil = DateTime.MinValue;
        int lastTypingMode = 2;
        float dpiScale = 1;
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        Label lblVer;
        readonly List<string> failedKeys = new List<string>();
        bool hiddenByUser;
        SpeedSlider slider;
        ToolTip tips;
        System.Windows.Forms.Timer tick;
        bool vertical = true;
        bool dragging; Point dragOffset;
        bool busyGrabbing;
        string flashText; DateTime flashUntil;

        static readonly Color BarColor = Color.FromArgb(30, 31, 42);
        static readonly Color ActiveLang = Color.FromArgb(40, 110, 200);

        public MainForm()
        {
            settings = Settings.Load();
            wpm = settings.Wpm;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            S = dpiScale * settings.BarSize / 100f;

            Text = "ReadBar";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
            BackColor = BarColor;
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            speech = new Speech();
            speech.GetWpm = delegate { return wpm; };
            speech.GetTune = delegate (string id) { lock (settings) return settings.TuneFor(id); };
            speech.GetPauseMs = delegate { return settings.PauseMs; };
            ReadableText.Say = delegate (string t) { SayText(t); };
            Lexicon.Load();
            speech.ApplyLexicon = delegate (string t, string lang) { return settings.UseLexicon ? Lexicon.Apply(t, lang) : t; };
            speech.OnError = delegate (string msg) { try { BeginInvoke((Action)delegate { Flash("Error"); MessageBox.Show(this, "Could not read the text:\n\n" + msg, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning); }); } catch { } };
            speech.Player.Volume = settings.Volume;

            BuildControls();
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 120;
            tick.Tick += delegate { UpdateState(); };
            tick.Start();
            StartUpdateTimer();
            readerTimer = new System.Windows.Forms.Timer();
            readerTimer.Interval = 50;
            readerTimer.Tick += delegate { ReaderTick(); };
            readerTimer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x80 /*WS_EX_TOOLWINDOW*/ | 0x8 /*WS_EX_TOPMOST*/;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        int Px(float v) { return (int)Math.Round(v * S); }

        FlatButton MakeButton(string text, float fontSize, EventHandler click, string tip)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.Font = new Font("Segoe UI", fontSize, FontStyle.Bold);
            b.Tag = fontSize;
            if (click != null) b.Click += click;
            tips.SetToolTip(b, tip);
            flow.Controls.Add(b);
            return b;
        }

        void BuildControls()
        {
            tips = new ToolTip();
            tips.ShowAlways = true;
            flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.WrapContents = false;
            flow.BackColor = BarColor;
            flow.Padding = new Padding(Px(4));
            Controls.Add(flow);

            grip = new Label();
            grip.TextAlign = ContentAlignment.MiddleCenter;
            grip.ForeColor = Color.FromArgb(150, 150, 170);
            grip.Font = new Font("Segoe UI", 11f, FontStyle.Bold); grip.Tag = 11f;
            grip.Cursor = Cursors.SizeAll;
            grip.MouseDown += GripDown;
            grip.MouseMove += GripMove;
            grip.MouseUp += GripUp;
            tips.SetToolTip(grip, "Drag to move the bar. Drop it at a screen edge to dock it there.");
            flow.Controls.Add(grip);

            // the big read button (turns into pause while reading)
            btnBack = MakeButton("", 10f, delegate { GoBack(); }, "Back one sentence");
            btnBack.Glyph = Glyph.Back;
            btnFwd = MakeButton("", 10f, delegate { GoForward(); }, "Forward one sentence");
            btnFwd.Glyph = Glyph.Forward;
            btnPlay = MakeButton("", 10f, delegate { PlayPressed(); }, "Read the highlighted text (F2)\nWhile reading: pause / continue (F3)");
            btnPlay.Glyph = Glyph.Play;
            btnStop = MakeButton("", 10f, delegate { speech.Stop(); UpdateState(); }, "Stop reading (F4)");
            btnStop.Glyph = Glyph.Stop;
            btnPic = MakeButton("", 10f, delegate { ReadPicture(); }, "Read text in a picture: draw a box around it");
            btnPic.Glyph = Glyph.Picture;

            slider = new SpeedSlider();
            slider.Minimum = Speech.MinWpm;
            slider.Maximum = Speech.MaxWpm;
            slider.Value = wpm;
            slider.ValueChanged += delegate { if (slider.Value != wpm) SetWpm(slider.Value); };
            tips.SetToolTip(slider, "Reading speed. Drag the blue knob, or scroll the mouse wheel.");
            flow.Controls.Add(slider);

            lblWpm = new Label();
            lblWpm.ForeColor = Color.White;
            lblWpm.TextAlign = ContentAlignment.MiddleCenter;
            lblWpm.Font = new Font("Segoe UI", 11f, FontStyle.Bold); lblWpm.Tag = 11f;
            tips.SetToolTip(lblWpm, "Reading speed in words per minute (80 - 1000)");
            lblWpm.MouseWheel += delegate (object s, MouseEventArgs e) { ChangeWpm(e.Delta > 0 ? 10 : -10); };
            flow.Controls.Add(lblWpm);

            btnEn = MakeButton("EN", 11f, delegate { SetLang("en"); }, "Read in English");
            btnDa = MakeButton("DA", 11f, delegate { SetLang("da"); }, "Læs på dansk");
            btnAuto = MakeButton("AUTO", 9f, delegate { SetLang("auto"); }, "Automatic: Danish words in the Danish voice, English words in the English voice");
            btnUpd = MakeButton("", 10f, delegate { CheckForUpdate(true); }, "Check for updates now (version " + App.Version + ")");
            btnUpd.Glyph = Glyph.Update;
            btnMenu = MakeButton("⚙", 13f, delegate { ShowMenu(); }, "Settings");
            btnClose = MakeButton("", 10f, delegate { Close(); }, "Close ReadBar");
            btnClose.Glyph = Glyph.Close;
            btnClose.HoverColor = Color.FromArgb(110, 40, 40);
            lblVer = new Label();
            lblVer.Text = "v" + App.Version;
            lblVer.ForeColor = Color.FromArgb(140, 142, 160);
            lblVer.Font = new Font("Segoe UI", 8f); lblVer.Tag = 8f;
            lblVer.TextAlign = ContentAlignment.MiddleCenter;
            tips.SetToolTip(lblVer, "ReadBar version " + App.Version);
            lblVer.MouseUp += delegate (object s2, MouseEventArgs e2) { ShowMenu(); };
            flow.Controls.Add(lblVer);
            btnMenu.Font = new Font("Segoe UI Symbol", 13f, FontStyle.Regular); btnMenu.Tag = 13f;

            MouseUp += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ShowMenu(); };
            flow.MouseUp += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ShowMenu(); };
            flow.MouseWheel += delegate (object s, MouseEventArgs e) { ChangeWpm(e.Delta > 0 ? 10 : -10); };

            UpdateWpmLabel();
            UpdateLangButtons();
        }

        // ---------------- layout
        void ApplyLayout(bool vert)
        {
            vertical = vert;
            flow.SuspendLayout();
            flow.FlowDirection = vert ? FlowDirection.TopDown : FlowDirection.LeftToRight;
            int m = Px(3);
            foreach (Control c in flow.Controls)
            {
                c.Margin = new Padding(m);
                if (c.Tag is float) c.Font = new Font(c.Font.FontFamily, (float)c.Tag * settings.BarSize / 100f, c.Font.Style);
            }
            slider.Vertical = vert;
            btnBack.Visible = btnFwd.Visible = settings.NavButtons;
            if (vert)
            {
                int W = Px(62);
                grip.Size = new Size(W, Px(20)); grip.Text = "⋮⋮⋮";
                btnPlay.Size = new Size(W, Px(62));
                btnBack.Size = new Size(W, Px(34)); btnFwd.Size = new Size(W, Px(34));
                btnStop.Size = new Size(W, Px(40));
                btnPic.Size = new Size(W, Px(44));
                slider.Size = new Size(W, Px(230));
                lblWpm.Size = new Size(W, Px(40));
                btnEn.Size = new Size(W, Px(34));
                btnDa.Size = new Size(W, Px(34));
                btnAuto.Size = new Size(W, Px(34));
                btnMenu.Size = new Size(W, Px(34));
                btnClose.Size = new Size(W, Px(34));
                btnUpd.Size = new Size(W, Px(34));
                lblVer.Size = new Size(W, Px(18));
            }
            else
            {
                int H = Px(44);
                grip.Size = new Size(Px(18), H); grip.Text = "⋮";
                btnPlay.Size = new Size(Px(56), H);
                btnBack.Size = new Size(Px(36), H); btnFwd.Size = new Size(Px(36), H);
                btnStop.Size = new Size(Px(40), H);
                btnPic.Size = new Size(Px(44), H);
                slider.Size = new Size(Px(240), H);
                lblWpm.Size = new Size(Px(78), H);
                btnEn.Size = new Size(Px(40), H);
                btnDa.Size = new Size(Px(40), H);
                btnAuto.Size = new Size(Px(54), H);
                btnMenu.Size = new Size(Px(40), H);
                btnClose.Size = new Size(Px(40), H);
                btnUpd.Size = new Size(Px(40), H);
                lblVer.Size = new Size(Px(46), H);
            }
            Control[] order = { grip, btnBack, btnPlay, btnFwd, btnStop, btnPic, slider, lblWpm, btnEn, btnDa, btnAuto, btnUpd, btnMenu, btnClose, lblVer };
            for (int i = 0; i < order.Length; i++) flow.Controls.SetChildIndex(order[i], i);
            UpdateWpmLabel();
            UpdateState();
            flow.ResumeLayout(true);
        }

        Size ContentSize()
        {
            int a = 0, b = 0;
            foreach (Control c in flow.Controls)
            {
                if ((c == btnBack || c == btnFwd) && !settings.NavButtons) continue;
                if (vertical) { a += c.Height + c.Margin.Vertical; b = Math.Max(b, c.Width + c.Margin.Horizontal); }
                else { a += c.Width + c.Margin.Horizontal; b = Math.Max(b, c.Height + c.Margin.Vertical); }
            }
            int pad = flow.Padding.Horizontal;
            return vertical ? new Size(b + pad, a + pad) : new Size(a + pad, b + pad);
        }

        int Thickness { get { Size s = ContentSize(); return vertical ? s.Width : s.Height; } }

        // ---------------- docking (Windows "app bar", like the taskbar)
        Screen TargetScreen()
        {
            foreach (Screen sc in Screen.AllScreens) if (sc.DeviceName == settings.Monitor) return sc;
            return Screen.PrimaryScreen;
        }

        void DockTo(string edge)
        {
            if (hiddenByUser) { settings.Edge = edge; settings.Save(); return; }   // hidden: remember the place, stay hidden
            if (edge == "Float") { Undock(); return; }
            docking = true;
            try
            {
                settings.Edge = edge;
                ApplyLayout(edge == "Left" || edge == "Right");
                Native.APPBARDATA abd = NewAbd();
                if (!appBarRegistered)
                {
                    abd.uCallbackMessage = appBarMsg;
                    Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
                    appBarRegistered = true;
                }
                int e = edge == "Left" ? Native.ABE_LEFT : edge == "Top" ? Native.ABE_TOP : edge == "Bottom" ? Native.ABE_BOTTOM : Native.ABE_RIGHT;
                Rectangle sb = TargetScreen().Bounds;
                int t = Thickness;
                abd.uEdge = e;
                abd.rc.left = sb.Left; abd.rc.top = sb.Top; abd.rc.right = sb.Right; abd.rc.bottom = sb.Bottom;
                FixRect(ref abd.rc, e, t);
                Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
                FixRect(ref abd.rc, e, t);
                Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, abd.rc.left, abd.rc.top,
                    abd.rc.right - abd.rc.left, abd.rc.bottom - abd.rc.top, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                settings.Save();
            }
            finally { docking = false; }
        }

        static void FixRect(ref Native.RECT rc, int edge, int t)
        {
            switch (edge)
            {
                case Native.ABE_LEFT: rc.right = rc.left + t; break;
                case Native.ABE_RIGHT: rc.left = rc.right - t; break;
                case Native.ABE_TOP: rc.bottom = rc.top + t; break;
                default: rc.top = rc.bottom - t; break;
            }
        }

        Native.APPBARDATA NewAbd()
        {
            Native.APPBARDATA abd = new Native.APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            abd.hWnd = Handle;
            return abd;
        }

        void RemoveAppBar()
        {
            if (!appBarRegistered) return;
            Native.APPBARDATA abd = NewAbd();
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
            appBarRegistered = false;
        }

        void Undock()
        {
            RemoveAppBar();
            settings.Edge = "Float";
            ApplyLayout(true);
            Size sz = ContentSize();
            Point p = new Point(settings.FloatX, settings.FloatY);
            Rectangle r = new Rectangle(p, sz);
            bool visible = false;
            foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(r)) visible = true;
            if (!visible || settings.FloatX < -30000)
            {
                Rectangle wa = TargetScreen().WorkingArea;
                p = new Point(wa.Right - sz.Width - Px(40), wa.Top + Px(80));
            }
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, p.X, p.Y, sz.Width, sz.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            settings.FloatX = p.X; settings.FloatY = p.Y;
            settings.Save();
        }

        // ---------------- dragging
        void GripDown(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            if (settings.Edge != "Float")
            {
                RemoveAppBar();
                settings.Edge = "Float";
                ApplyLayout(true);
                Size sz = ContentSize();
                Point c = Cursor.Position;
                dragOffset = new Point(sz.Width / 2, Px(11));
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, c.X - dragOffset.X, c.Y - dragOffset.Y, sz.Width, sz.Height, Native.SWP_NOACTIVATE);
            }
            else
            {
                Point c = Cursor.Position;
                dragOffset = new Point(c.X - Left, c.Y - Top);
            }
            grip.Capture = true;
        }

        void GripMove(object s, MouseEventArgs e)
        {
            if (!dragging) return;
            Point c = Cursor.Position;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, c.X - dragOffset.X, c.Y - dragOffset.Y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        }

        void GripUp(object s, MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            grip.Capture = false;
            Point c = Cursor.Position;
            Screen sc = Screen.FromPoint(c);
            settings.Monitor = sc.DeviceName;
            Rectangle b = sc.Bounds;
            int snap = Px(90);
            string edge = null;
            int dl = c.X - b.Left, dr = b.Right - c.X, dt = c.Y - b.Top, db = b.Bottom - c.Y;
            int min = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
            if (min < snap) edge = min == dl ? "Left" : min == dr ? "Right" : min == dt ? "Top" : "Bottom";
            if (edge != null) DockTo(edge);
            else { settings.FloatX = Left; settings.FloatY = Top; settings.Save(); }
        }

        // ---------------- window messages
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            appBarMsg = Native.RegisterWindowMessage("ReadBarAppBarMessage");
            showMsg = Native.RegisterWindowMessage("ReadBar-ShowYourself");
            if (settings != null) { RegisterAllKeys(); BeginInvoke((Action)delegate { ApplyTyping(); ApplyCopyRead(); }); }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            speech.LoadVoices();
            if (speech.Voices.Count == 0)
                MessageBox.Show("No voices were found.\n\nMake sure the \"voices\" folder is in the same folder as ReadBar.exe (unzip the whole ReadBar folder, not just the program).", "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            VoiceInfo v = CurrentVoice();
            if (v != null) speech.Warmup(v.Id, wpm);
            UpdateLangButtons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            DockTo(settings.Edge);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)3; return; } // MA_NOACTIVATE: never steal focus
            if (showMsg != 0 && m.Msg == showMsg) { ShowBar(); return; }
            if (m.Msg == WM_HOTKEY) { OnHotkeyId(m.WParam.ToInt32()); return; }
            if (m.Msg == 0x031D) { OnClipboardChanged(); return; }   // WM_CLIPBOARDUPDATE
            if (appBarMsg != 0 && m.Msg == appBarMsg)
            {
                int code = m.WParam.ToInt32();
                if (code == Native.ABN_POSCHANGED && !docking && settings.Edge != "Float")
                    BeginInvoke((Action)delegate { if (settings.Edge != "Float") DockTo(settings.Edge); });
                else if (code == Native.ABN_FULLSCREENAPP)
                {
                    // a game or video went fullscreen: step out of the way
                    bool full = m.LParam != IntPtr.Zero;
                    Native.SetWindowPos(Handle, full ? Native.HWND_NOTOPMOST : Native.HWND_TOPMOST, 0, 0, 0, 0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                    if (full) Native.SetWindowPos(Handle, new IntPtr(1) /*HWND_BOTTOM*/, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                }
                return;
            }
            if (m.Msg == WM_DISPLAYCHANGE && settings.Edge != "Float")
                BeginInvoke((Action)delegate { if (settings.Edge != "Float") DockTo(settings.Edge); });
            base.WndProc(ref m);
            if (m.Msg == WM_WINDOWPOSCHANGED && appBarRegistered)
            {
                Native.APPBARDATA abd = NewAbd();
                Native.SHAppBarMessage(Native.ABM_WINDOWPOSCHANGED, ref abd);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            speech.Stop();
            speech.StopHelpers();
            TypingHook.Stop();
            try { RemoveClipboardFormatListener(Handle); } catch { }
            RemoveAppBar();
            UnregisterAllKeys();
            settings.Wpm = wpm;
            settings.Save();
            base.OnFormClosing(e);
        }

        // ---------------- state / display
        void SetWpm(int v)
        {
            v = Math.Max(Speech.MinWpm, Math.Min(Speech.MaxWpm, v));
            wpm = v;
            if (slider.Value != v) slider.Value = v;
            UpdateWpmLabel();
            settings.Wpm = v;
            settings.Save();
        }

        void ChangeWpm(int d) { SetWpm(wpm + d); }

        void UpdateWpmLabel()
        {
            lblWpm.Text = vertical ? wpm + "\nwpm" : wpm + " wpm";
        }

        void SetLang(string lang)
        {
            settings.Lang = lang;
            settings.Save();
            UpdateLangButtons();
            if (lang == "auto")
            {
                VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa), e = speech.VoiceFor("en", settings.VoiceEn);
                if (d != null) speech.Warmup(d.Id, wpm);
                if (e != null) speech.Warmup(e.Id, wpm);
                if (d == null && e == null) NoVoice();
                return;
            }
            VoiceInfo v = CurrentVoice();
            if (v == null) NoVoice();
            else speech.Warmup(v.Id, wpm);
        }

        void UpdateLangButtons()
        {
            btnEn.BackColor = settings.Lang == "en" ? ActiveLang : Color.FromArgb(52, 54, 70);
            btnDa.BackColor = settings.Lang == "da" ? ActiveLang : Color.FromArgb(52, 54, 70);
            btnAuto.BackColor = settings.Lang == "auto" ? ActiveLang : Color.FromArgb(52, 54, 70);
            VoiceInfo en = speech.VoiceFor("en", settings.VoiceEn), da = speech.VoiceFor("da", settings.VoiceDa);
            tips.SetToolTip(btnEn, "Read in English" + (en != null ? " (" + en.Name + ")" : " - no English voice installed"));
            tips.SetToolTip(btnDa, "Læs på dansk" + (da != null ? " (" + da.Name + ")" : " - ingen dansk stemme installeret"));
        }

        void Flash(string text) { Flash(text, 1.6); }

        void Flash(string text, double seconds)
        {
            flashText = text;
            flashUntil = DateTime.Now.AddSeconds(seconds);
            UpdateState();
        }

    }
}
