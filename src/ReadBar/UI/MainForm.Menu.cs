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
        void ShowMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font("Segoe UI", 10.5f);
            ToolStripMenuItem title = new ToolStripMenuItem("ReadBar  version " + App.Version);
            title.Font = new Font(menu.Font, FontStyle.Bold);
            title.Enabled = false;
            menu.Items.Add(title);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem voicesItem = new ToolStripMenuItem("Voices and sound...");
            voicesItem.Font = new Font(menu.Font, FontStyle.Bold);
            voicesItem.Click += delegate { BeginInvoke((Action)ShowVoiceSettings); };
            menu.Items.Add(voicesItem);
            ToolStripMenuItem featItem = new ToolStripMenuItem("Features...");
            featItem.Font = new Font(menu.Font, FontStyle.Bold);
            featItem.Click += delegate { BeginInvoke((Action)ShowFeatures); };
            menu.Items.Add(featItem);
            menu.Items.Add(new ToolStripSeparator());

            // quick on / off, like CD-ORD
            menu.Items.Add(Toggle("Reading window (follow along)" + KeyText("reader"), settings.ShowReader, delegate
            {
                settings.ShowReader = !settings.ShowReader;
                if (settings.ShowReader) ShowReaderFor(speech.Current ?? readerSession); else if (reader != null) reader.Hide();
                ApplyFeatures();
            }));
            menu.Items.Add(Toggle("Back and forward buttons", settings.NavButtons, delegate { settings.NavButtons = !settings.NavButtons; ApplyFeatures(); }));
            ToolStripMenuItem typ = new ToolStripMenuItem("Read while typing" + KeyText("typing"));
            typ.Checked = settings.TypingMode > 0;
            string[] tmodes = { "Off", "Letters", "Words", "Sentences", "Words and sentences" };
            for (int i = 0; i < tmodes.Length; i++)
            {
                int mode = i;
                ToolStripMenuItem it = new ToolStripMenuItem(tmodes[i]);
                it.Checked = settings.TypingMode == i;
                it.Click += delegate { if (mode > 0) lastTypingMode = mode; settings.TypingMode = mode; ApplyFeatures(); };
                typ.DropDownItems.Add(it);
            }
            menu.Items.Add(typ);
            menu.Items.Add(Toggle("Read when I copy (Ctrl + C)" + KeyText("copyread"), settings.ReadOnCopy, delegate { settings.ReadOnCopy = !settings.ReadOnCopy; ApplyFeatures(); }));
            menu.Items.Add(Toggle("Use my pronunciation list", settings.UseLexicon, delegate { settings.UseLexicon = !settings.UseLexicon; ApplyFeatures(); }));
            ToolStripMenuItem lex = new ToolStripMenuItem("How words are said...");
            lex.Click += delegate { BeginInvoke((Action)ShowLexicon); };
            menu.Items.Add(lex);
            ToolStripMenuItem sizeItem = new ToolStripMenuItem("Bar size");
            int[] sizes = { 80, 100, 125, 150 }; string[] sizeNames = { "Small", "Normal", "Large", "Extra large" };
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                ToolStripMenuItem it = new ToolStripMenuItem(sizeNames[i]);
                it.Checked = settings.BarSize == sz;
                it.Click += delegate { settings.BarSize = sz; ApplyFeatures(); };
                sizeItem.DropDownItems.Add(it);
            }
            menu.Items.Add(sizeItem);
            ToolStripMenuItem saveItem = new ToolStripMenuItem("Save highlighted text as a sound file..." + KeyText("save"));
            saveItem.Click += delegate { BeginInvoke((Action)delegate { SaveSound(false); }); };
            menu.Items.Add(saveItem);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem pos = new ToolStripMenuItem("Position");
            foreach (string[] e in new string[][] { new[] { "Left", "Left side" }, new[] { "Right", "Right side" }, new[] { "Top", "Top" }, new[] { "Bottom", "Bottom" }, new[] { "Float", "Floating (not docked)" } })
            {
                string edge = e[0];
                ToolStripMenuItem it = new ToolStripMenuItem(e[1]);
                it.Checked = settings.Edge == edge;
                it.Click += delegate { DockTo(edge); };
                pos.DropDownItems.Add(it);
            }
            if (Screen.AllScreens.Length > 1)
            {
                pos.DropDownItems.Add(new ToolStripSeparator());
                int n = 1;
                foreach (Screen sc in Screen.AllScreens)
                {
                    Screen s2 = sc;
                    ToolStripMenuItem it = new ToolStripMenuItem("Screen " + n++ + (sc.Primary ? " (main)" : ""));
                    it.Checked = TargetScreen().DeviceName == sc.DeviceName;
                    it.Click += delegate { settings.Monitor = s2.DeviceName; DockTo(settings.Edge == "Float" ? "Right" : settings.Edge); };
                    pos.DropDownItems.Add(it);
                }
            }
            menu.Items.Add(pos);

            ToolStripMenuItem keysItem = new ToolStripMenuItem("Keyboard shortcuts...");
            keysItem.Font = new Font(menu.Font, FontStyle.Bold);
            keysItem.Click += delegate { BeginInvoke((Action)ShowShortcuts); };
            menu.Items.Add(keysItem);
            ToolStripMenuItem pic = new ToolStripMenuItem("Read text in a picture" + KeyText("picture"));
            pic.Click += delegate { BeginInvoke((Action)ReadPicture); };
            menu.Items.Add(pic);

            ToolStripMenuItem startup = new ToolStripMenuItem("Start with Windows");
            startup.Checked = IsStartup();
            startup.Click += delegate { SetStartup(!IsStartup()); };
            menu.Items.Add(startup);

            ToolStripMenuItem upd = new ToolStripMenuItem("Update automatically");
            upd.Checked = settings.AutoUpdate;
            upd.Click += delegate { settings.AutoUpdate = !settings.AutoUpdate; settings.Save(); };
            menu.Items.Add(upd);
            ToolStripMenuItem updNow = new ToolStripMenuItem("Check for updates now");
            updNow.Click += delegate { BeginInvoke((Action)delegate { CheckForUpdate(true); }); };
            menu.Items.Add(updNow);


            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit ReadBar");
            exit.Click += delegate { Close(); };
            menu.Items.Add(exit);

            menu.Closed += delegate { BeginInvoke((Action)delegate { menu.Dispose(); }); };
            Point at = btnMenu.PointToScreen(Point.Empty);
            menu.Show(at.X + btnMenu.Width / 2, at.Y + btnMenu.Height / 2);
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
