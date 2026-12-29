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
    /// Reading: highlighted text, pictures (OCR), the reading window, back / forward / repeat.
    partial class MainForm
    {
        // ---------------- picture reading (OCR)
        bool snipping;

        async void ReadPicture()
        {
            if (snipping) return;
            if (!Ocr.Available)
            {
                MessageBox.Show("The picture reader is missing.\n\nMake sure the \"ocr\" folder is in the same folder as ReadBar.exe.", "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            VoiceInfo v = CurrentVoice();
            if (v == null) { NoVoice(); return; }
            snipping = true;
            Bitmap pic = null;
            try
            {
                speech.Stop();
                using (SnipForm f = new SnipForm())
                {
                    if (f.ShowDialog() != DialogResult.OK || f.Result == null) return;
                    pic = f.Result;
                }
                Flash("Reading...");
                string langs = settings.Lang == "en" ? "eng+dan" : "dan+eng";
                Bitmap p2 = pic;
                string text = await Task.Run(delegate { return Ocr.Recognize(p2, langs); });
                if (text == null || text.Trim().Length == 0) { Flash("No text"); return; }
                StartReading(text, v);
                UpdateState();
            }
            catch (Exception ex)
            {
                Log.Write("ReadPicture: " + ex);
                Flash("Error");
                MessageBox.Show("Could not read the picture:\n\n" + ex.Message, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { snipping = false; if (pic != null) pic.Dispose(); }
        }

        // ---------------- reading
        VoiceInfo CurrentVoice()
        {
            if (settings.Lang == "auto")
            {
                VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa);
                return d ?? speech.VoiceFor("en", settings.VoiceEn);
            }
            return settings.Lang == "da" ? speech.VoiceFor("da", settings.VoiceDa) : speech.VoiceFor("en", settings.VoiceEn);
        }

        /// Starts reading; in AUTO mode each part is read in its own language.
        void StartReading(string text, VoiceInfo v)
        {
            if (settings.Lang == "auto")
            {
                VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa), e = speech.VoiceFor("en", settings.VoiceEn);
                if (d != null && e != null && LangDetect.Available) { speech.Start(text, d.Id, e.Id); ShowReaderFor(speech.Current); return; }
                if (!LangDetect.Available) Log.Write("AUTO: lang\\lang.tsv is missing, reading in one language.");
            }
            speech.Start(text, v.Id);
            ShowReaderFor(speech.Current);
        }

        /// Voices for quick speech (typing): (voice, English voice for AUTO or null).
        bool EchoVoices(out string vid, out string enId)
        {
            vid = null; enId = null;
            VoiceInfo v = CurrentVoice();
            if (v == null) return false;
            vid = v.Id;
            if (settings.Lang == "auto")
            {
                VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa), e = speech.VoiceFor("en", settings.VoiceEn);
                if (d != null && e != null && LangDetect.Available) { vid = d.Id; enId = e.Id; }
            }
            return true;
        }

        // ---------------- reading window (follow along)
        void ShowReaderFor(Session s)
        {
            if (s == null || !settings.ShowReader) return;
            if (reader == null)
            {
                reader = new ReaderForm(settings);
                reader.OnBack = GoBack; reader.OnForward = GoForward; reader.OnRepeat = RepeatSentence;
                reader.OnPlay = delegate
                {
                    if (speech.Busy) TogglePause();
                    else if (readerSession != null) { speech.Current = readerSession; speech.StartAt(readerSession, Math.Min(lastChunk, readerSession.Chunks.Count - 1), -1); }
                };
                reader.OnSave = delegate { SaveSound(true); };
                reader.OnSettingsChanged = delegate { settings.Save(); };
                reader.View.WordClicked += ReadFrom;
            }
            if (readerSession != s) { readerSession = s; reader.View.Content = s.Text; }
            if (!reader.Visible) reader.Show();
        }

        void ReaderTick()
        {
            int w;
            PieceInfo p = speech.Playing(out w);
            if (p != null && p.S == speech.Current) lastChunk = p.Chunk;
            if (reader == null || !reader.Visible) return;
            bool busy = speech.Busy, paused = speech.Player.Paused;
            reader.BtnPlay.SetGlyph(busy && !paused ? Glyph.Pause : Glyph.Play);
            if (p == null || p.S != readerSession) return;
            ReadChunk c = p.S.Chunks[p.Chunk];
            int ws = -1, we = -1;
            if (w >= 0 && w < p.WordStart.Length && busy) { ws = p.WordStart[w]; we = p.WordEnd[w]; }
            reader.View.SetHighlight(ws, we, c.Start, c.End);
        }

        /// Click a word in the reading window: read from there.
        void ReadFrom(int charIndex)
        {
            Session s = readerSession;
            if (s == null || s.Chunks.Count == 0) return;
            int ci = s.ChunkAt(charIndex);
            speech.Current = s;
            speech.StartAt(s, ci, charIndex);
            UpdateState();
        }

        // ---------------- back / forward / repeat
        int PlayingChunk(out bool farIn)
        {
            farIn = false;
            int w;
            PieceInfo p = speech.Playing(out w);
            if (p != null && p.S == speech.Current && speech.Busy) { farIn = w >= 2; return p.Chunk; }
            return lastChunk;
        }

        void GoBack()
        {
            Session s = speech.Current;
            if (s == null) { Flash("Nothing read yet"); return; }
            bool far; int ci = PlayingChunk(out far);
            int target = far ? ci : ci - 1;            // like a music player: first press = start of this sentence
            target = Math.Max(0, Math.Min(s.Chunks.Count - 1, target));
            lastChunk = target;
            speech.StartAt(s, target, -1);
            ShowReaderFor(s);
            UpdateState();
        }

        void GoForward()
        {
            Session s = speech.Current;
            if (s == null) { Flash("Nothing read yet"); return; }
            bool far; int ci = PlayingChunk(out far);
            int target = ci + 1;
            if (target >= s.Chunks.Count) { speech.Stop(); Flash("The end"); return; }
            lastChunk = target;
            speech.StartAt(s, target, -1);
            ShowReaderFor(s);
            UpdateState();
        }

        void RepeatSentence()
        {
            Session s = speech.Current;
            if (s == null) { Flash("Nothing read yet"); return; }
            bool far; int ci = PlayingChunk(out far);
            ci = Math.Max(0, Math.Min(s.Chunks.Count - 1, ci));
            speech.StartAt(s, ci, -1);
            ShowReaderFor(s);
            UpdateState();
        }
    }
}
