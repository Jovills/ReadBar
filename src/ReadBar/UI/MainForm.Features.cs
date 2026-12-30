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
    /// Extra features: read while typing, read when copying, save as sound file, the Features window.
    partial class MainForm
    {
        // ---------------- read while typing
        void ApplyTyping()
        {
            typing.Mode = settings.TypingMode;
            typing.Reset();
            if (settings.TypingMode > 0) { TypingHook.KeyDown = OnTypedKey; TypingHook.Start(this); }
            else TypingHook.Stop();
        }

        void OnTypedKey(uint vk, uint scan, int mods)
        {
            if (settings.TypingMode == 0) return;
            IntPtr fg = GetForegroundWindow();
            if (fg != typingWindow) { typingWindow = fg; typing.Reset(); }   // another window: start fresh
            if ((vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C || vk == 0x14) return;   // modifier keys alone
            bool ctrl = (mods & TypingHook.MCtrl) != 0, alt = (mods & TypingHook.MAlt) != 0;
            if ((mods & TypingHook.MWin) != 0) return;                         // Windows key shortcuts
            if (ctrl != alt) { typing.Reset(); return; }                       // Ctrl+V, Alt+Tab ... (Ctrl+Alt = AltGr is typing)
            string lang = settings.Lang == "en" ? "en" : "da";
            string say = null;
            if (vk == 0x08) { typing.Backspace(); return; }
            if (vk == 0x0D) say = typing.Enter();
            else if (vk == 0x09) say = typing.Char(' ', lang);
            else if ((vk >= 0x21 && vk <= 0x28) || vk == 0x2E || vk == 0x1B) { typing.Reset(); return; }   // arrows, Home, End, Delete, Esc
            else
            {
                bool skip;
                string ch = TypingHook.CharFor(vk, scan, mods, out skip);
                if (skip) { typing.Reset(); return; }
                if (string.IsNullOrEmpty(ch)) return;
                foreach (char c in ch) { string r = typing.Char(c, lang); if (r != null) say = r; }
            }
            if (say == null) return;
            string vid, enId;
            if (!EchoVoices(out vid, out enId)) return;
            speech.Say(say, vid, enId);
        }

        // ---------------- read when copying
        void ApplyCopyRead()
        {
            try { RemoveClipboardFormatListener(Handle); } catch { }
            if (settings.ReadOnCopy) AddClipboardFormatListener(Handle);
        }

        void OnClipboardChanged()
        {
            if (!settings.ReadOnCopy || DateTime.Now < ignoreClipUntil || busyGrabbing) return;
            IntPtr fg = GetForegroundWindow();
            uint pid; GetWindowThreadProcessIdMain(fg, out pid);
            if (pid == (uint)Process.GetCurrentProcess().Id) return;
            if (clipTimer == null)
            {
                clipTimer = new System.Windows.Forms.Timer();
                clipTimer.Interval = 250;   // some programs change the clipboard several times in a row
                clipTimer.Tick += delegate
                {
                    clipTimer.Stop();
                    string text = null;
                    try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
                    if (text == null || text.Trim().Length == 0) return;
                    VoiceInfo v = CurrentVoice();
                    if (v == null) return;
                    StartReading(text, v);
                    UpdateState();
                };
            }
            clipTimer.Stop(); clipTimer.Start();
        }
        [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] static extern uint GetWindowThreadProcessIdMain(IntPtr h, out uint pid);

        // ---------------- save as a sound file
        async void SaveSound(bool fromReader)
        {
            string text = null;
            if (fromReader && readerSession != null) text = readerSession.Text;
            else
            {
                if (busyGrabbing) return;
                busyGrabbing = true;
                try { text = await GetSelectedText(true); } finally { busyGrabbing = false; }
                if ((text == null || text.Trim().Length == 0) && readerSession != null) text = readerSession.Text;
            }
            if (text == null || text.Trim().Length == 0) { Flash("No text"); return; }
            string vid, enId;
            if (!EchoVoices(out vid, out enId)) { NoVoice(); return; }

            string folder = settings.AudioFolder;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            string[] words = text.Trim().Split(new char[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string name = Regex.Replace(string.Join(" ", words, 0, Math.Min(6, words.Length)), @"[\\/:*?""<>|]", "");
            if (name.Length > 60) name = name.Substring(0, 60);
            string path;
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Title = "Save as a sound file";
                d.Filter = "WAV sound file (*.wav)|*.wav";
                d.InitialDirectory = folder;
                d.FileName = (name.Length > 0 ? name : "ReadBar") + ".wav";
                if (d.ShowDialog() != DialogResult.OK) return;
                path = d.FileName;
            }
            settings.AudioFolder = Path.GetDirectoryName(path);
            settings.Save();

            ProgressForm pf = new ProgressForm("ReadBar - saving sound");
            pf.Show();
            speech.RenderToFile(text, vid, enId, path,
                delegate (int done, int total)
                {
                    try { pf.BeginInvoke((Action)delegate { pf.Bar.Value = Math.Min(100, done * 100 / Math.Max(1, total)); pf.Info.Text = "Making the sound file... sentence " + done + " of " + total; }); } catch { }
                },
                delegate { return pf.Cancelled; },
                delegate (Exception err)
                {
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            bool cancelled = pf.Cancelled;
                            pf.Cancelled = false;
                            pf.Close();
                            if (err != null) { Log.Write("Save sound: " + err); MessageBox.Show("Could not save the sound file:\n\n" + err.Message, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                            if (cancelled) { Flash("Cancelled"); return; }
                            Flash("Saved ✓", 3);
                            if (MessageBox.Show("The sound file is saved:\n\n" + path + "\n\nOpen the folder?", "ReadBar", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
                        });
                    }
                    catch { }
                });
        }

        static ToolStripMenuItem Toggle(string text, bool on, Action click)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text);
            it.Checked = on;
            it.Click += delegate { click(); };
            return it;
        }

        // ---------------- features: switch on / off
        void ApplyFeatures()
        {
            float newS = dpiScale * settings.BarSize / 100f;
            bool relayout = Math.Abs(newS - S) > 0.001f || btnBack.Visible != settings.NavButtons;
            S = newS;
            if (relayout) DockTo(settings.Edge);
            ApplyTyping();
            ApplyCopyRead();
            if (reader != null) { reader.ApplyLook(); if (!settings.ShowReader && reader.Visible) reader.Hide(); }
            settings.Save();
        }

        void ShowFeatures()
        {
            using (FeaturesForm f = new FeaturesForm(settings, ApplyFeatures))
            {
                f.EditLexicon = ShowLexicon;
                f.Say = SayText;
                f.SaveSound = delegate { f.Hide(); SaveSound(false); };
                f.ShowDialog();
            }
        }

        void ShowLexicon()
        {
            using (PronunciationForm f = new PronunciationForm())
            {
                f.Test = delegate (string text, string lang)
                {
                    VoiceInfo v = lang == "en" ? speech.VoiceFor("en", settings.VoiceEn) : lang == "da" ? speech.VoiceFor("da", settings.VoiceDa) : CurrentVoice();
                    if (v != null) speech.Say(text, v.Id, null);
                };
                f.ShowDialog();
            }
        }

        void ToggleTyping()
        {
            if (settings.TypingMode > 0) { lastTypingMode = settings.TypingMode; settings.TypingMode = 0; }
            else settings.TypingMode = lastTypingMode > 0 ? lastTypingMode : 2;
            ApplyFeatures();
            Flash(settings.TypingMode > 0 ? "Typing: on" : "Typing: off", 2);
        }

        /// Reads text aloud without opening the reading window (used for ReadBar's own windows).
        void SayText(string text)
        {
            if (text == null || text.Trim().Length == 0) return;
            string vid, enId;
            if (!EchoVoices(out vid, out enId)) { NoVoice(); return; }
            speech.Say(text, vid, enId);
        }

        /// True when one of ReadBar's own windows (Settings, Features...) is in front.
        bool OwnWindowInFront()
        {
            uint pid; GetWindowThreadProcessIdMain(GetForegroundWindow(), out pid);
            return pid == (uint)Process.GetCurrentProcess().Id;
        }

        async void ReadSelection(bool fromHotkey)
        {
            if (busyGrabbing) return;
            busyGrabbing = true;
            try
            {
                VoiceInfo v = CurrentVoice();
                if (v == null) { NoVoice(); return; }
                bool own = OwnWindowInFront();
                if (own)
                {
                    // an open drop-down list: read the choice under the mouse (copying would close the list)
                    string item = ReadableText.OpenListItem();
                    if (item != null) { SayText(item); return; }
                }
                string text = await GetSelectedText(fromHotkey);
                if (own)
                {
                    // in ReadBar's own windows: highlighted text, or else whatever the mouse points at
                    if (text == null || text.Trim().Length == 0) text = ReadableText.UnderMouse();
                    if (text == null || text.Trim().Length == 0) { Flash("No text"); return; }
                    SayText(text);
                    return;
                }
                if (text == null || text.Trim().Length == 0) { Flash("No text"); return; }
                StartReading(text, v);
                UpdateState();
            }
            catch (Exception ex)
            {
                Log.Write("ReadSelection: " + ex);
                Flash("Error");
            }
            finally { busyGrabbing = false; }
        }

        static bool IsKeyDown(int vk) { return (Native.GetAsyncKeyState(vk) & 0x8000) != 0; }

        /// Copies the highlighted text from whatever program is in front (Ctrl+C), then puts the clipboard back.
        async Task<string> GetSelectedText(bool fromHotkey)
        {
            // wait until the user lets go of the hotkey's Ctrl/Shift/Alt, otherwise Ctrl+C becomes e.g. Ctrl+Shift+C
            for (int i = 0; i < 50 && (IsKeyDown(0x10) || IsKeyDown(0x11) || IsKeyDown(0x12) || IsKeyDown(0x5B) || IsKeyDown(0x5C)); i++)
                await Task.Delay(20);
            foreach (byte k in new byte[] { 0x10, 0x12, 0x5B, 0x5C })
                if (IsKeyDown(k)) Native.keybd_event(k, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);

            ignoreClipUntil = DateTime.Now.AddSeconds(3);   // our own Ctrl+C must not trigger "read when copying"
            DataObject backup = BackupClipboard();
            uint seq = Native.GetClipboardSequenceNumber();

            Native.keybd_event(0x11, 0, 0, UIntPtr.Zero);                       // Ctrl down
            Native.keybd_event(0x43, 0, 0, UIntPtr.Zero);                       // C down
            Native.keybd_event(0x43, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);  // C up
            Native.keybd_event(0x11, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);  // Ctrl up

            string text = null;
            bool changed = false;
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(25);
                if (Native.GetClipboardSequenceNumber() != seq) { changed = true; break; }
            }
            if (changed)
            {
                for (int i = 0; i < 10 && text == null; i++)
                {
                    await Task.Delay(i == 0 ? 40 : 60);
                    try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
                    catch (ExternalException) { }
                }
                RestoreClipboard(backup);
                ignoreClipUntil = DateTime.Now.AddSeconds(1);
            }
            return text;
        }

        static DataObject BackupClipboard()
        {
            DataObject copy = new DataObject();
            try
            {
                IDataObject src = Clipboard.GetDataObject();
                if (src == null) return copy;
                foreach (string f in src.GetFormats(false))
                {
                    try { object d = src.GetData(f, false); if (d != null) copy.SetData(f, false, d); }
                    catch { }
                }
            }
            catch (Exception ex) { Log.Write("Clipboard backup: " + ex.Message); }
            return copy;
        }

        static void RestoreClipboard(DataObject backup)
        {
            try
            {
                if (backup.GetFormats().Length == 0) Clipboard.Clear();
                else Clipboard.SetDataObject(backup, true, 5, 60);
            }
            catch (Exception ex) { Log.Write("Clipboard restore: " + ex.Message); }
        }

        void TogglePause()
        {
            if (!speech.Busy) return;
            if (speech.Player.Paused) speech.Player.Resume(); else speech.Player.Pause();
            UpdateState();
        }

        void NoVoice()
        {
            string lang = settings.Lang == "da" ? "Danish" : "English";
            MessageBox.Show("No " + lang + " voice was found.\n\nMake sure the \"voices\" folder is in the same folder as ReadBar.exe.", "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
