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
    /// Automatic updates from GitHub.
    partial class MainForm
    {
        // ---------------- automatic updates
        System.Windows.Forms.Timer updateTimer;
        volatile bool checkingUpdate;
        Updater.Pending pendingUpdate;
        public static bool JustUpdated;

        void StartUpdateTimer()
        {
            Updater.CleanUp();
            updateTimer = new System.Windows.Forms.Timer();
            updateTimer.Interval = 20000;                  // first check 20 seconds after start
            updateTimer.Tick += delegate { updateTimer.Interval = 30 * 60 * 1000; if (settings.AutoUpdate) CheckForUpdate(false); };
            updateTimer.Start();
            if (JustUpdated) Flash("v" + App.Version + " ✓", 5);
        }

        async void CheckForUpdate(bool manual)
        {
            if (checkingUpdate || pendingUpdate != null) { if (manual) Flash(pendingUpdate != null ? "Updating..." : "Checking..."); return; }
            checkingUpdate = true;
            if (manual) Flash("Checking...", 30);
            try
            {
                Updater.Pending p = await Task.Run(delegate { return Updater.CheckAndDownload(); });
                if (p == null) { if (manual) Flash("Up to date ✓", 3); }
                else { pendingUpdate = p; if (manual) Flash("Updating...", 3); }
            }
            catch (Exception ex)
            {
                Log.Write("Update check: " + ex.Message);
                if (manual) { Flash("No update", 3); MessageBox.Show("Could not check for updates:\n\n" + ex.Message, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            }
            finally { checkingUpdate = false; }
        }

        /// Installs a downloaded update once ReadBar is idle, then restarts.
        void TryInstallUpdate()
        {
            if (pendingUpdate == null || speech.Busy || snipping || busyGrabbing || dragging) return;
            if (Application.OpenForms.Count > 1) return;   // a settings window is open
            Updater.Pending p = pendingUpdate;
            pendingUpdate = null;
            try
            {
                Updater.Apply(p);
                Process.Start(Application.ExecutablePath, "--updated");
                Close();
            }
            catch (Exception ex)
            {
                Log.Write("Installing update: " + ex);
                Flash("Update failed", 3);
            }
        }

        void UpdateState()
        {
            if (pendingUpdate != null) TryInstallUpdate();
            if (btnUpd != null)
                btnUpd.GlyphColor = checkingUpdate ? Color.FromArgb(255, 200, 80)          // yellow: checking / downloading
                                  : pendingUpdate != null ? Color.FromArgb(141, 198, 63)    // green: update ready, installs when reading stops
                                  : Color.FromArgb(27, 155, 230);                           // blue: normal
            speech.Player.Poll();
            bool busy = speech.Busy;
            bool paused = speech.Player.Paused;
            btnPlay.SetGlyph(busy && !paused ? Glyph.Pause : Glyph.Play);
            btnStop.Enabled = true;
            if (flashText != null && DateTime.Now < flashUntil) { if (lblWpm.Text != flashText) lblWpm.Text = flashText; lblWpm.ForeColor = Color.FromArgb(255, 200, 80); }
            else if (flashText != null) { flashText = null; lblWpm.ForeColor = Color.White; UpdateWpmLabel(); }
        }

        /// Read button: start reading / pause / continue (like CD-ORD's play button)
        void PlayPressed()
        {
            if (speech.Busy) TogglePause();
            else ReadSelection(false);
        }
    }
}
