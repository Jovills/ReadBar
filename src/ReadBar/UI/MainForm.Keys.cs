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
    /// Keyboard shortcuts that work in every program.
    partial class MainForm
    {
        // ---------------- keyboard shortcuts (work in every program)
        void RegisterAllKeys()
        {
            failedKeys.Clear();
            for (int i = 0; i < Shortcuts.Ids.Length; i++)
            {
                Native.UnregisterHotKey(Handle, 100 + i);
                int[] k;
                if (!settings.Keys.TryGetValue(Shortcuts.Ids[i], out k) || k[1] == 0) continue;
                if (!Native.RegisterHotKey(Handle, 100 + i, k[0] | MOD_NOREPEAT, k[1]))
                {
                    failedKeys.Add(Shortcuts.Ids[i]);
                    Log.Write("Shortcut " + Shortcuts.Describe(k[0], k[1]) + " is already used by another program.");
                }
            }
            UpdateTooltips();
        }

        void UnregisterAllKeys()
        {
            for (int i = 0; i < Shortcuts.Ids.Length; i++) Native.UnregisterHotKey(Handle, 100 + i);
        }

        string KeyText(string id)
        {
            int[] k;
            if (settings.Keys.TryGetValue(id, out k) && k[1] != 0) return " (" + Shortcuts.Describe(k[0], k[1]) + ")";
            return "";
        }

        void UpdateTooltips()
        {
            if (tips == null) return;
            tips.SetToolTip(btnPlay, "Read the highlighted text" + KeyText("read") + "\nWhile reading: pause / continue" + KeyText("pause"));
            tips.SetToolTip(btnStop, "Stop reading" + KeyText("stop"));
            tips.SetToolTip(btnPic, "Read text in a picture: draw a box around it" + KeyText("picture"));
        }

        void OnHotkeyId(int id)
        {
            int i = id - 100;
            if (i < 0 || i >= Shortcuts.Ids.Length) return;
            switch (Shortcuts.Ids[i])
            {
                case "read": ReadSelection(true); break;
                case "pause": TogglePause(); break;
                case "stop": speech.Stop(); UpdateState(); break;
                case "picture": ReadPicture(); break;
                case "toggle": OnHotkey(); break;
                case "faster": ChangeWpm(20); break;
                case "slower": ChangeWpm(-20); break;
                case "lang": SetLang(settings.Lang == "da" ? "en" : settings.Lang == "en" ? "auto" : "da"); break;
                case "hide": ToggleHidden(); break;
                case "back": GoBack(); break;
                case "forward": GoForward(); break;
                case "repeat": RepeatSentence(); break;
                case "save": SaveSound(false); break;
                case "reader":
                    settings.ShowReader = !settings.ShowReader;
                    if (settings.ShowReader) ShowReaderFor(speech.Current ?? readerSession); else if (reader != null) reader.Hide();
                    settings.Save(); Flash(settings.ShowReader ? "Window: on" : "Window: off", 2); break;
                case "typing": ToggleTyping(); break;
                case "copyread":
                    settings.ReadOnCopy = !settings.ReadOnCopy; ApplyFeatures();
                    Flash(settings.ReadOnCopy ? "Copy: on" : "Copy: off", 2); break;
            }
        }

        void OnHotkey()
        {
            if (speech.Busy) { speech.Stop(); UpdateState(); }
            else ReadSelection(true);
        }

        /// Hide the bar (and the reading window), or bring them back.
        void ToggleHidden()
        {
            if (!hiddenByUser)
            {
                hiddenByUser = true;
                RemoveAppBar(); Hide();
                if (reader != null && reader.Visible) { readerWasOpen = true; reader.Hide(); } else readerWasOpen = false;
            }
            else ShowBar();
        }

        bool readerWasOpen;

        public void ShowBar()
        {
            if (!hiddenByUser && Visible) return;
            hiddenByUser = false;
            Show();
            DockTo(settings.Edge);
            if (readerWasOpen && reader != null) reader.Show();
            Flash("Hi!", 1.5);
        }

        /// The key for hiding, e.g. "Ctrl + Alt + H" (or "no key").
        public string HideKeyText()
        {
            int[] k;
            if (settings.Keys.TryGetValue("hide", out k) && k[1] != 0) return Shortcuts.Describe(k[0], k[1]);
            return "no key";
        }

        void ShowVoiceSettings()
        {
            using (VoiceSettingsForm f = new VoiceSettingsForm(settings, speech, delegate
            {
                speech.Player.Volume = settings.Volume;
                UpdateLangButtons();
            }))
                f.ShowDialog();
            VoiceInfo d = speech.VoiceFor("da", settings.VoiceDa), e = speech.VoiceFor("en", settings.VoiceEn);
            if (d != null) speech.Warmup(d.Id, wpm);
            if (e != null) speech.Warmup(e.Id, wpm);
        }

        void ShowShortcuts()
        {
            UnregisterAllKeys();   // so pressing the old keys in the window doesn't start reading
            try
            {
                using (ShortcutsForm f = new ShortcutsForm(settings.Keys, failedKeys))
                {
                    if (f.ShowDialog() == DialogResult.OK)
                    {
                        foreach (KeyValuePair<string, int[]> kv in f.Keys2) settings.Keys[kv.Key] = kv.Value;
                        settings.Save();
                    }
                }
            }
            finally { RegisterAllKeys(); }
            if (failedKeys.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (string id in failedKeys) names.Add(Shortcuts.Names[Array.IndexOf(Shortcuts.Ids, id)] + " - " + Shortcuts.Describe(settings.Keys[id][0], settings.Keys[id][1]));
                MessageBox.Show("These shortcuts are already used by another program, so they won't work:\n\n" + string.Join("\n", names.ToArray()) +
                    "\n\nOpen Keyboard shortcuts again and choose other keys.", "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
