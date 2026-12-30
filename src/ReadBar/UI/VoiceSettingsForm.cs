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
    /// Settings window: choose voices and tune how they sound.
    class VoiceSettingsForm : Form
    {
        readonly Settings settings;
        readonly Speech speech;
        readonly Action onChange;
        readonly ComboBox cbDa, cbEn;
        readonly RadioButton rbDa, rbEn;
        readonly TrackBar tPitch, tExpr, tTreble, tPause, tVolume;
        readonly TextBox vPitch, vExpr, vTreble, vPause, vVolume;
        readonly List<VoiceInfo> daList = new List<VoiceInfo>(), enList = new List<VoiceInfo>();
        bool loading;

        public VoiceSettingsForm(Settings settings, Speech speech, Action onChange)
        {
            this.settings = settings; this.speech = speech; this.onChange = onChange;
            Text = "ReadBar - voices and sound";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50);
            ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;

            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 3; t.AutoSize = true; t.Padding = new Padding(16); t.Dock = DockStyle.Top;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            int row = 0;

            Button readAll = ReadableText.ReadButton(t);
            t.Controls.Add(readAll, 0, row); t.SetColumnSpan(readAll, 3); row++;
            t.Controls.Add(Head("Voices"), 0, row); t.SetColumnSpan(t.GetControlFromPosition(0, row), 3); row++;
            foreach (VoiceInfo v in speech.Voices) { if (v.IsDanish) daList.Add(v); else if (v.IsEnglish) enList.Add(v); }
            cbDa = Combo(daList); cbEn = Combo(enList);
            t.Controls.Add(Lbl("Danish voice"), 0, row); t.Controls.Add(cbDa, 1, row); t.Controls.Add(TestButton("da"), 2, row); row++;
            t.Controls.Add(Lbl("English voice"), 0, row); t.Controls.Add(cbEn, 1, row); t.Controls.Add(TestButton("en"), 2, row); row++;

            Control h2 = Head("Sound of the voice");
            t.Controls.Add(h2, 0, row); t.SetColumnSpan(h2, 3); row++;
            FlowLayoutPanel which = new FlowLayoutPanel(); which.AutoSize = true; which.Margin = new Padding(0, 0, 0, 6);
            rbDa = new RadioButton(); rbDa.Checked = settings.Lang != "en";
            rbEn = new RadioButton(); rbEn.Checked = settings.Lang == "en";
            which.Controls.Add(new ChoiceRow(rbDa, "Danish voice", Font, Color.White, BackColor, 0));
            which.Controls.Add(new ChoiceRow(rbEn, "English voice", Font, Color.White, BackColor, 0));
            t.Controls.Add(Lbl("Change the sound of:"), 0, row); t.Controls.Add(which, 1, row); t.SetColumnSpan(which, 2); row++;

            tPitch = Slider(-8, 8, 1); vPitch = Val();
            t.Controls.Add(Lbl("Pitch (lower - higher)"), 0, row); t.Controls.Add(tPitch, 1, row); t.Controls.Add(vPitch, 2, row); row++;
            tExpr = Slider(0, 100, 5); vExpr = Val();
            t.Controls.Add(Lbl("Expression (flat - lively)"), 0, row); t.Controls.Add(tExpr, 1, row); t.Controls.Add(vExpr, 2, row); row++;
            tTreble = Slider(-10, 10, 1); vTreble = Val();
            t.Controls.Add(Lbl("Treble (soft - bright)"), 0, row); t.Controls.Add(tTreble, 1, row); t.Controls.Add(vTreble, 2, row); row++;

            Control h3 = Head("For all voices");
            t.Controls.Add(h3, 0, row); t.SetColumnSpan(h3, 3); row++;
            tPause = Slider(0, 800, 20); vPause = Val();
            t.Controls.Add(Lbl("Pause between sentences"), 0, row); t.Controls.Add(tPause, 1, row); t.Controls.Add(vPause, 2, row); row++;
            tVolume = Slider(5, 100, 5); vVolume = Val();
            t.Controls.Add(Lbl("Volume"), 0, row); t.Controls.Add(tVolume, 1, row); t.Controls.Add(vVolume, 2, row); row++;

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(12, 8, 12, 8);
            Button close = Btn("Close", Color.FromArgb(38, 132, 64)); close.Click += delegate { Close(); };
            Button reset = Btn("Reset sound", Color.FromArgb(52, 54, 70));
            reset.Click += delegate
            {
                string id = TunedVoice();
                if (id != null) lock (settings) settings.Tune.Remove(id);
                settings.PauseMs = 220; settings.Volume = 100;
                LoadSliders(); Changed();
            };
            bottom.Controls.Add(close); bottom.Controls.Add(reset);

            Controls.Add(t);
            Controls.Add(bottom);
            ClientSize = new Size(Math.Max(680, t.PreferredSize.Width), t.PreferredSize.Height + bottom.Height);

            cbDa.SelectedIndexChanged += delegate { if (loading || cbDa.SelectedIndex < 0) return; settings.VoiceDa = daList[cbDa.SelectedIndex].Id; LoadSliders(); Changed(); };
            cbEn.SelectedIndexChanged += delegate { if (loading || cbEn.SelectedIndex < 0) return; settings.VoiceEn = enList[cbEn.SelectedIndex].Id; LoadSliders(); Changed(); };
            rbDa.CheckedChanged += delegate { LoadSliders(); };
            EventHandler tuneChanged = delegate { if (!loading) SaveSliders(); };
            tPitch.ValueChanged += tuneChanged; tExpr.ValueChanged += tuneChanged; tTreble.ValueChanged += tuneChanged;
            tPause.ValueChanged += tuneChanged; tVolume.ValueChanged += tuneChanged;

            loading = true;
            VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa), e = speech.VoiceFor("en", settings.VoiceEn);
            cbDa.SelectedIndex = d != null ? daList.IndexOf(d) : -1;
            cbEn.SelectedIndex = e != null ? enList.IndexOf(e) : -1;
            loading = false;
            LoadSliders();
            ReadableText.Track(this);
        }

        string TunedVoice()
        {
            VoiceInfo v = rbEn.Checked ? speech.VoiceFor("en", settings.VoiceEn) : speech.VoiceFor("da", settings.VoiceDa);
            return v != null ? v.Id : null;
        }

        void LoadSliders()
        {
            loading = true;
            float[] tu = settings.TuneFor(TunedVoice());
            tPitch.Value = Math.Max(tPitch.Minimum, Math.Min(tPitch.Maximum, (int)Math.Round(tu[0])));
            tExpr.Value = Math.Max(0, Math.Min(100, (int)Math.Round(tu[1])));
            tTreble.Value = Math.Max(tTreble.Minimum, Math.Min(tTreble.Maximum, (int)Math.Round(tu[2])));
            tPause.Value = Math.Max(0, Math.Min(800, settings.PauseMs / 20 * 20));
            tVolume.Value = Math.Max(5, Math.Min(100, settings.Volume / 5 * 5));
            loading = false;
            ShowValues();
        }

        void SaveSliders()
        {
            string id = TunedVoice();
            if (id != null) lock (settings) settings.Tune[id] = new float[] { tPitch.Value, tExpr.Value, tTreble.Value };
            settings.PauseMs = tPause.Value;
            settings.Volume = tVolume.Value;
            ShowValues();
            Changed();
        }

        void ShowValues()
        {
            vPitch.Text = (tPitch.Value > 0 ? "+" : "") + tPitch.Value;
            vExpr.Text = tExpr.Value + " %";
            vTreble.Text = (tTreble.Value > 0 ? "+" : "") + tTreble.Value + " dB";
            vPause.Text = tPause.Value + " ms";
            vVolume.Text = tVolume.Value + " %";
        }

        void Changed() { settings.Save(); if (onChange != null) onChange(); }

        Control Head(string text)
        {
            SelectableLabel l = new SelectableLabel(text, new Font("Segoe UI", 12f, FontStyle.Bold), Color.FromArgb(120, 190, 255), Color.FromArgb(36, 37, 50), 0);
            l.ForeColor = Color.FromArgb(120, 190, 255); l.Margin = new Padding(3, 12, 3, 6);
            return l;
        }
        static Control Lbl(string text)
        {
            SelectableLabel l = new SelectableLabel(text, new Font("Segoe UI", 11f), Color.White, Color.FromArgb(36, 37, 50), 0);
            l.Anchor = AnchorStyles.Left; l.Margin = new Padding(3, 10, 16, 10); return l;
        }
        static TextBox Val()
        {
            SelectableLabel l = new SelectableLabel("+00 dB", new Font("Segoe UI", 11f, FontStyle.Bold), Color.White, Color.FromArgb(36, 37, 50), 0);
            l.Anchor = AnchorStyles.Left; return l;
        }
        static TrackBar Slider(int min, int max, int step)
        {
            TrackBar b = new TrackBar(); b.Minimum = min; b.Maximum = max; b.SmallChange = step; b.LargeChange = step * 4;
            b.TickStyle = TickStyle.None; b.Dock = DockStyle.Fill; b.BackColor = Color.FromArgb(36, 37, 50);
            return b;
        }
        ComboBox Combo(List<VoiceInfo> list)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Dock = DockStyle.Fill; c.Margin = new Padding(3, 6, 3, 6);
            foreach (VoiceInfo v in list) c.Items.Add(v.Name);
            if (list.Count == 0) { c.Items.Add("(none installed)"); c.Enabled = false; }
            return c;
        }
        Button TestButton(string lang)
        {
            Button b = Btn("▶ Test", Color.FromArgb(38, 132, 64));
            b.Dock = DockStyle.Fill; b.Margin = new Padding(6, 4, 3, 4);
            b.Click += delegate
            {
                VoiceInfo v = speech.VoiceFor(lang, lang == "da" ? settings.VoiceDa : settings.VoiceEn);
                if (v == null) return;
                speech.Start(lang == "da" ? "Hej! Sådan lyder jeg, når jeg læser din tekst højt. Er det en god stemme for dig?"
                                          : "Hello! This is how I sound when I read your text aloud. Is this a good voice for you?", v.Id);
            };
            return b;
        }
        static Button Btn(string text, Color c)
        {
            Button b = new Button();
            b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(140, 40); b.Margin = new Padding(6, 0, 0, 0);
            return b;
        }
    }
}
