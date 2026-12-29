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
    /// Talks to ReadBarVoice32.exe, which speaks Windows voices that only work in 32-bit programs
    /// (for example voices installed together with CD-ORD).
    class Voice32Client
    {
        Process proc;
        BinaryWriter w;
        BinaryReader r;
#pragma warning disable 0649   // set by tests only
        public static string OverrideCommand, OverrideArgs;   // for testing
#pragma warning restore 0649

        public static string ExePath { get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ReadBarVoice32.exe"); } }
        public static bool Available { get { return OverrideCommand != null || File.Exists(ExePath); } }

        void EnsureStarted()
        {
            if (proc != null && !proc.HasExited) return;
            ProcessStartInfo si = new ProcessStartInfo(OverrideCommand ?? ExePath, OverrideArgs ?? "");
            si.UseShellExecute = false; si.CreateNoWindow = true;
            si.RedirectStandardInput = true; si.RedirectStandardOutput = true;
            proc = Process.Start(si);
            w = new BinaryWriter(proc.StandardInput.BaseStream, Encoding.UTF8);
            r = new BinaryReader(proc.StandardOutput.BaseStream, Encoding.UTF8);
        }

        /// Skips any stray text a voice engine wrote, up to the start-of-reply marker.
        void WaitForMarker()
        {
            byte[] want = { 0x52, 0x42, 0x56, 0x31, 0x0D, 0xF0, 0xAD, 0x0B };
            byte[] win = new byte[8];
            int got = 0;
            for (long skipped = 0; ; skipped++)
            {
                if (skipped > 4000000) throw new IOException("No reply from the 32-bit voice helper.");
                int b = r.BaseStream.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                Array.Copy(win, 1, win, 0, 7); win[7] = (byte)b; got++;
                if (got >= 8)
                {
                    bool ok = true;
                    for (int i = 0; i < 8; i++) if (win[i] != want[i]) { ok = false; break; }
                    if (ok) { if (skipped >= 8) Log.Write("32-bit voice helper: skipped " + (skipped - 7) + " bytes of engine messages."); return; }
                }
            }
        }

        public List<string[]> ListVoices()
        {
            EnsureStarted();
            w.Write(2); w.Flush();
            WaitForMarker();
            List<string[]> l = new List<string[]>();
            if (r.ReadInt32() != 0) return l;
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) l.Add(new string[] { r.ReadString(), r.ReadString(), r.ReadString() });
            return l;
        }

        public short[] Speak(string voiceId, int rate, string text)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    EnsureStarted();
                    w.Write(1); w.Write(voiceId); w.Write(rate); w.Write(text); w.Flush();
                    WaitForMarker();
                    int status = r.ReadInt32();
                    if (status != 0) throw new InvalidOperationException(r.ReadString());
                    int n = r.ReadInt32();
                    byte[] b = r.ReadBytes(n);
                    short[] pcm = new short[b.Length / 2];
                    Buffer.BlockCopy(b, 0, pcm, 0, pcm.Length * 2);
                    return pcm;
                }
                catch (IOException)
                {
                    // the helper stopped (EndOfStreamException is an IOException too): start it again once
                    try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
                    proc = null;
                    if (attempt >= 1) throw new Exception("The 32-bit voice helper stopped.");
                }
            }
        }

        public void Stop()
        {
            try { if (proc != null && !proc.HasExited) { w.Write(3); w.Flush(); if (!proc.WaitForExit(500)) proc.Kill(); } } catch { }
            proc = null;
        }
    }
}
