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
    /// The gear menu.
    partial class MainForm
    {
        // ---------------- menu
        /// The gear button: opens the Settings window (big, readable, everything in one place).
        void ShowMenu()
        {
            if (settingsOpen) return;
            settingsOpen = true;
            string after = null;
            try
            {
                SettingsHooks hk = new SettingsHooks();
                hk.Voices = ShowVoiceSettings;
                hk.Features = ShowFeatures;
                hk.Shortcuts = ShowShortcuts;
                hk.Lexicon = ShowLexicon;
                hk.CheckUpdates = delegate { CheckForUpdate(true); };
                hk.Apply = ApplyFeatures;
                hk.ReaderChanged = delegate
                {
                    if (settings.ShowReader) ShowReaderFor(speech.Current ?? readerSession); else if (reader != null) reader.Hide();
                    ApplyFeatures();
                };
                hk.Dock = delegate (string edge) { DockTo(edge); };
                hk.Screen = delegate (string dev) { settings.Monitor = dev; DockTo(settings.Edge == "Float" ? "Top" : settings.Edge); };
                hk.IsStartup = IsStartup;
                hk.HideKey = HideKeyText;
                hk.SetStartup = SetStartup;
                using (SettingsForm f = new SettingsForm(settings, hk))
                {
                    f.Say = SayText;
                    f.ShowDialog();
                    after = f.After;
                }
            }
            finally { settingsOpen = false; }
            if (after == "exit") { Close(); return; }
            if (after == "picture") BeginInvoke((Action)ReadPicture);
            if (after == "hide") BeginInvoke((Action)ToggleHidden);
            if (after == "save") DoAfterFocusReturns(delegate { SaveSound(false); });
        }

        bool settingsOpen;

        /// Waits a moment so your own program is in front again (for copying the highlighted text).
        async void DoAfterFocusReturns(Action a)
        {
            await Task.Delay(400);
            a();
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool IsStartup()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("ReadBar") != null;
            }
            catch { return false; }
        }

        static void SetStartup(bool on)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("ReadBar", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("ReadBar", false);
                }
            }
            catch (Exception ex) { Log.Write("Startup: " + ex.Message); }
        }
    }
}
