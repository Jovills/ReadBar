// ReadBar - a dockable "read selected text aloud" bar for Windows.
// See ARCHITECTURE.md for how the code is organised.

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

[assembly: AssemblyTitle("ReadBar")]
[assembly: AssemblyProduct("ReadBar")]
[assembly: AssemblyVersion("2.4.0.0")]
[assembly: AssemblyFileVersion("2.4.0.0")]
[assembly: AssemblyInformationalVersion(ReadBar.App.Version)]

namespace ReadBar
{
    static class App
    {
        /// The version shown on the bar. tools/make_manifest.py copies it into update.txt.
        public const string Version = "2.4.0";
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool updated = Array.IndexOf(args, "--updated") >= 0;
            MainForm.JustUpdated = updated;
            using (Mutex mx = new Mutex(false, "ReadBar-single-instance"))
            {
                bool owned;
                // after an update the old ReadBar is still closing: wait for it
                try { owned = mx.WaitOne(updated ? 20000 : 0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned)
                {
                    // ReadBar is already running (maybe hidden): ask it to show itself
                    Native.PostMessage(new IntPtr(0xFFFF) /*HWND_BROADCAST*/, Native.RegisterWindowMessage("ReadBar-ShowYourself"), IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Log.Write("UI error: " + e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Log.Write("Fatal: " + e.ExceptionObject); };
                try { Application.Run(new MainForm()); }
                catch (Exception ex)
                {
                    Log.Write("Fatal: " + ex);
                    MessageBox.Show("ReadBar could not start:\n\n" + ex.Message + "\n\nDetails are in " + Path.Combine(Log.Dir, "log.txt"),
                        "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
