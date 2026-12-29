// ReadBar - a simple dockable "read selected text aloud" bar for Windows.
// Highlight text in any program, press Read (or the hotkey), and it is read aloud.
// Speed: 80-1000 words per minute. Languages: English and Danish (any installed Windows voice).
//
// Build on Windows without installing anything (uses the built-in .NET Framework compiler):
//   build.bat
//
// Written in C# 5 so the compiler that ships with Windows can build it.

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
[assembly: AssemblyVersion("1.10.0.0")]
[assembly: AssemblyFileVersion("1.10.0.0")]
[assembly: AssemblyInformationalVersion(ReadBar.App.Version)]

namespace ReadBar
{
    static class App
    {
        /// The version shown on the bar. tools/make_manifest.py copies it into update.txt.
        public const string Version = "1.10.0";
    }

    // ------------------------------------------------------------------ Native
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uCallbackMessage;
            public int uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        public const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_WINDOWPOSCHANGED = 9;
        public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
        public const int ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;

        [DllImport("shell32.dll")]
        public static extern IntPtr SHAppBarMessage(int dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string msg);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, int mods, int vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")]
        public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        public const uint KEYEVENTF_KEYUP = 0x2;

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        // ---- waveOut
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }
        public const uint WHDR_DONE = 1;

        [DllImport("winmm.dll")]
        public static extern int waveOutOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")]
        public static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")]
        public static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")]
        public static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")]
        public static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")]
        public static extern int waveOutPause(IntPtr h);
        [DllImport("winmm.dll")]
        public static extern int waveOutRestart(IntPtr h);
        [DllImport("winmm.dll")]
        public static extern int waveOutClose(IntPtr h);
    }

    // ------------------------------------------------------------------ Log
    static class Log
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReadBar");
        public static void Write(string s)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string p = Path.Combine(Dir, "log.txt");
                if (File.Exists(p) && new FileInfo(p).Length > 500000) File.Delete(p);
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ Settings
    class Settings
    {
        public int Wpm = 200;
        public string Lang = "da";
        public string VoiceEn = "", VoiceDa = "";
        public string Edge = "Top";     // Left, Right, Top, Bottom, Float
        public int FloatX = -1, FloatY = -1;
        public string Monitor = "";
        public int Hotkey = 0;
        public int Volume = 100;
        public int PauseMs = 220;                                                  // pause after each sentence
        public Dictionary<string, float[]> Tune = new Dictionary<string, float[]>(); // voice id -> {pitch semitones, expressiveness 0-100, treble dB}

        public float[] TuneFor(string voiceId)
        {
            float[] t;
            if (voiceId != null && Tune.TryGetValue(voiceId, out t)) return t;
            return new float[] { 0, 58, 0 };
        }
        public bool CdordKeys = true;
        public bool AutoUpdate = true;
        public Dictionary<string, int[]> Keys = new Dictionary<string, int[]>();   // action id -> {mods, vk}
        public int Layout = 0;

        static string FilePath { get { return Path.Combine(Log.Dir, "settings.txt"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "wpm": if (int.TryParse(v, out n)) s.Wpm = n; break;
                        case "lang": s.Lang = v; break;
                        case "voiceEn": s.VoiceEn = v; break;
                        case "voiceDa": s.VoiceDa = v; break;
                        case "edge": s.Edge = v; break;
                        case "floatX": if (int.TryParse(v, out n)) s.FloatX = n; break;
                        case "floatY": if (int.TryParse(v, out n)) s.FloatY = n; break;
                        case "monitor": s.Monitor = v; break;
                        case "hotkey": if (int.TryParse(v, out n)) s.Hotkey = n; break;
                        case "volume": if (int.TryParse(v, out n)) s.Volume = n; break;
                        case "pauseMs": if (int.TryParse(v, out n)) s.PauseMs = Math.Max(0, Math.Min(1000, n)); break;
                        case "cdordKeys": s.CdordKeys = v != "0"; break;
                        case "autoUpdate": s.AutoUpdate = v != "0"; break;
                        case "layout": if (int.TryParse(v, out n)) s.Layout = n; break;
                        default:
                            if (k.StartsWith("tune."))
                            {
                                string[] parts = v.Split(':');
                                float a, b2, c;
                                System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
                                if (parts.Length == 3 && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out a) &&
                                    float.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out b2) &&
                                    float.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out c))
                                    s.Tune[k.Substring(5)] = new float[] { a, b2, c };
                            }
                            else if (k.StartsWith("key."))
                            {
                                string[] parts = v.Split(':');
                                int m2, vk2;
                                if (parts.Length == 2 && int.TryParse(parts[0], out m2) && int.TryParse(parts[1], out vk2))
                                    s.Keys[k.Substring(4)] = new int[] { m2, vk2 };
                            }
                            break;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Settings load: " + ex.Message); }
            Shortcuts.FillDefaults(s);
            s.Wpm = Math.Max(Speech.MinWpm, Math.Min(Speech.MaxWpm, s.Wpm));
            if (s.Lang != "en" && s.Lang != "da" && s.Lang != "auto") s.Lang = "da";
            s.Volume = Math.Max(0, Math.Min(100, s.Volume));
            if (s.Layout < 2) { s.Edge = "Top"; s.Layout = 2; }   // new CD-ORD style: one row along the top
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Log.Dir);
                List<string> lines = new List<string>(new string[] {
                    "wpm=" + Wpm, "lang=" + Lang, "voiceEn=" + VoiceEn, "voiceDa=" + VoiceDa,
                    "edge=" + Edge, "floatX=" + FloatX, "floatY=" + FloatY, "monitor=" + Monitor,
                    "hotkey=" + Hotkey, "volume=" + Volume, "cdordKeys=" + (CdordKeys ? 1 : 0), "layout=" + Layout, "autoUpdate=" + (AutoUpdate ? 1 : 0) });
                lines.Add("pauseMs=" + PauseMs);
                List<KeyValuePair<string, float[]>> tunes;
                lock (this) tunes = new List<KeyValuePair<string, float[]>>(Tune);
                foreach (KeyValuePair<string, float[]> kv in tunes)
                    lines.Add("tune." + kv.Key + "=" + string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}:{1}:{2}", kv.Value[0], kv.Value[1], kv.Value[2]));
                foreach (KeyValuePair<string, int[]> kv in Keys) lines.Add("key." + kv.Key + "=" + kv.Value[0] + ":" + kv.Value[1]);
                File.WriteAllLines(FilePath, lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("Settings save: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ Audio output (waveOut)
    class WavePlayer
    {
        public const int SampleRate = 22050;
        readonly object lk = new object();
        IntPtr h = IntPtr.Zero;
        int gen;
        bool paused;
        int volume = 100;
        readonly int hdrSize = Marshal.SizeOf(typeof(Native.WAVEHDR));
        readonly int flagsOffset = (int)Marshal.OffsetOf(typeof(Native.WAVEHDR), "dwFlags");

        class Buf { public IntPtr hdr, data; public double secs; }
        readonly List<Buf> bufs = new List<Buf>();

        public int Volume { set { lock (lk) volume = value; } }

        public void Reset(int newGen)
        {
            lock (lk)
            {
                gen = newGen;
                paused = false;
                if (h != IntPtr.Zero)
                {
                    Native.waveOutReset(h);
                    FreeDone(true);
                    Native.waveOutClose(h);
                    h = IntPtr.Zero;
                }
            }
        }

        void Open()
        {
            Native.WAVEFORMATEX f = new Native.WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = SampleRate;
            f.wBitsPerSample = 16; f.nBlockAlign = 2; f.nAvgBytesPerSec = SampleRate * 2; f.cbSize = 0;
            int r = Native.waveOutOpen(out h, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) { h = IntPtr.Zero; throw new Exception("Could not open the sound output (waveOutOpen error " + r + ")."); }
        }

        public void Enqueue(short[] pcm, int g)
        {
            if (pcm == null || pcm.Length == 0) return;
            lock (lk)
            {
                if (g != gen) return;
                if (h == IntPtr.Zero) { Open(); if (paused) Native.waveOutPause(h); }
                if (volume < 100)
                {
                    pcm = (short[])pcm.Clone();
                    double v = volume / 100.0; v = v * v;
                    for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(pcm[i] * v);
                }
                Buf b = new Buf();
                int bytes = pcm.Length * 2;
                b.data = Marshal.AllocHGlobal(bytes);
                Marshal.Copy(pcm, 0, b.data, pcm.Length);
                b.hdr = Marshal.AllocHGlobal(hdrSize);
                Native.WAVEHDR wh = new Native.WAVEHDR();
                wh.lpData = b.data; wh.dwBufferLength = (uint)bytes;
                Marshal.StructureToPtr(wh, b.hdr, false);
                b.secs = pcm.Length / (double)SampleRate;
                Native.waveOutPrepareHeader(h, b.hdr, hdrSize);
                Native.waveOutWrite(h, b.hdr, hdrSize);
                bufs.Add(b);
            }
        }

        void FreeDone(bool all)
        {
            for (int i = bufs.Count - 1; i >= 0; i--)
            {
                Buf b = bufs[i];
                uint flags = (uint)Marshal.ReadInt32(b.hdr, flagsOffset);
                if (all || (flags & Native.WHDR_DONE) != 0)
                {
                    Native.waveOutUnprepareHeader(h, b.hdr, hdrSize);
                    Marshal.FreeHGlobal(b.hdr);
                    Marshal.FreeHGlobal(b.data);
                    bufs.RemoveAt(i);
                }
            }
        }

        public void Poll() { lock (lk) { if (h != IntPtr.Zero) FreeDone(false); } }

        public double QueuedSeconds
        {
            get
            {
                lock (lk)
                {
                    if (h != IntPtr.Zero) FreeDone(false);
                    double s = 0;
                    foreach (Buf b in bufs) s += b.secs;
                    return s;
                }
            }
        }

        public bool Idle { get { lock (lk) { if (h != IntPtr.Zero) FreeDone(false); return bufs.Count == 0; } } }
        public bool Paused { get { lock (lk) return paused; } }

        public void Pause() { lock (lk) { paused = true; if (h != IntPtr.Zero) Native.waveOutPause(h); } }
        public void Resume() { lock (lk) { paused = false; if (h != IntPtr.Zero) Native.waveOutRestart(h); } }
    }

    // ------------------------------------------------------------------ Speech (SAPI via late-bound COM)
    class VoiceInfo
    {
        public string Id, Name;
        public int Lcid;
        public bool OneCore;
        public bool Preferred;          // voice.ini "default=1": chosen first for its language
        public bool Needs32;            // a Windows voice that only works in 32-bit programs (spoken by ReadBarVoice32.exe)
        public bool Bundled;            // voice shipped in the ReadBar\voices folder
        public string Dir, Model, Tokens, Espeak;
        public bool IsDanish { get { return (Lcid & 0x3FF) == 0x06; } }
        public bool IsEnglish { get { return (Lcid & 0x3FF) == 0x09; } }
        public string Lang { get { return IsDanish ? "da" : IsEnglish ? "en" : "other"; } }
    }

    // Offline neural voices shipped with ReadBar (sherpa-onnx engine, runs fully on this PC)
    static class Sherpa
    {
        const string Dll = "sherpa-onnx-c-api";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxCreateOfflineTts(IntPtr config);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxOfflineTtsGenerate(IntPtr tts, IntPtr text, int sid, float speed);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyOfflineTtsGeneratedAudio(IntPtr audio);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int SherpaOnnxOfflineTtsSampleRate(IntPtr tts);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetShortPathName(string longPath, StringBuilder shortPath, int size);

        static readonly List<IntPtr> keep = new List<IntPtr>();

        static IntPtr Utf8(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes((s ?? "") + "\0");
            IntPtr p = Marshal.AllocHGlobal(b.Length);
            Marshal.Copy(b, 0, p, b.Length);
            return p;
        }

        // the engine opens files with narrow (ANSI) paths; use the 8.3 short path so folders with æ/ø/å work
        public static string SafePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int n = GetShortPathName(path, sb, sb.Capacity);
                    if (n > 0 && n < sb.Capacity) return sb.ToString();
                }
            }
            catch { }
            return path;
        }

        public static IntPtr Create(VoiceInfo v) { return Create(v, 0.667f); }

        public static IntPtr Create(VoiceInfo v, float noiseScale)
        {
            // SherpaOnnxOfflineTtsConfig (64-bit layout). Unused fields stay zero.
            IntPtr cfg = Marshal.AllocHGlobal(2048);
            for (int i = 0; i < 2048; i++) Marshal.WriteByte(cfg, i, 0);
            int P = IntPtr.Size;            // 8 on 64-bit
            if (P != 8) throw new Exception("ReadBar's built-in voices need 64-bit Windows.");
            IntPtr model = Utf8(SafePath(Path.Combine(v.Dir, v.Model)));
            IntPtr tokens = Utf8(SafePath(Path.Combine(v.Dir, v.Tokens)));
            IntPtr espeak = Utf8(string.IsNullOrEmpty(v.Espeak) ? "" : SafePath(Path.GetFullPath(Path.Combine(v.Dir, v.Espeak.Replace('\\', Path.DirectorySeparatorChar)))));
            IntPtr empty = Utf8("");
            IntPtr cpu = Utf8("cpu");
            keep.Add(model); keep.Add(tokens); keep.Add(espeak); keep.Add(empty); keep.Add(cpu);
            // vits
            Marshal.WriteIntPtr(cfg, 0, model);         // model
            Marshal.WriteIntPtr(cfg, 8, empty);         // lexicon
            Marshal.WriteIntPtr(cfg, 16, tokens);       // tokens
            Marshal.WriteIntPtr(cfg, 24, espeak);       // data_dir
            WriteFloat(cfg, 32, noiseScale);            // noise_scale: how lively / varied the voice sounds
            WriteFloat(cfg, 36, 0.8f);                  // noise_scale_w
            WriteFloat(cfg, 40, 1.0f);                  // length_scale
            Marshal.WriteIntPtr(cfg, 48, empty);        // dict_dir
            // model config
            Marshal.WriteInt32(cfg, 56, Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2))); // num_threads
            Marshal.WriteInt32(cfg, 60, 0);             // debug
            Marshal.WriteIntPtr(cfg, 64, cpu);          // provider
            // tts config (after the 416-byte model config)
            Marshal.WriteIntPtr(cfg, 416, empty);       // rule_fsts
            Marshal.WriteInt32(cfg, 424, 1);            // max_num_sentences
            Marshal.WriteIntPtr(cfg, 432, empty);       // rule_fars
            WriteFloat(cfg, 440, 0.2f);                 // silence_scale
            IntPtr tts = SherpaOnnxCreateOfflineTts(cfg);
            Marshal.FreeHGlobal(cfg);
            if (tts == IntPtr.Zero) throw new Exception("Could not load the voice in " + v.Dir);
            return tts;
        }

        static void WriteFloat(IntPtr p, int off, float f)
        {
            Marshal.WriteInt32(p, off, BitConverter.ToInt32(BitConverter.GetBytes(f), 0));
        }

        public static short[] Generate(IntPtr tts, string text, float speed, out int sampleRate)
        {
            IntPtr t = Utf8(text);
            try
            {
                IntPtr a = SherpaOnnxOfflineTtsGenerate(tts, t, 0, speed);
                if (a == IntPtr.Zero) throw new Exception("The voice could not read this text.");
                try
                {
                    IntPtr samples = Marshal.ReadIntPtr(a, 0);
                    int n = Marshal.ReadInt32(a, IntPtr.Size);
                    sampleRate = Marshal.ReadInt32(a, IntPtr.Size + 4);
                    float[] f = new float[n];
                    if (n > 0) Marshal.Copy(samples, f, 0, n);
                    short[] o = new short[n];
                    for (int i = 0; i < n; i++)
                    {
                        float v = f[i] * 32767f;
                        if (v > 32767f) v = 32767f; if (v < -32768f) v = -32768f;
                        o[i] = (short)v;
                    }
                    return o;
                }
                finally { SherpaOnnxDestroyOfflineTtsGeneratedAudio(a); }
            }
            finally { Marshal.FreeHGlobal(t); }
        }

        /// Simple linear resampling (only used if a voice is not 22050 Hz).
        public static short[] Resample(short[] x, int from, int to)
        {
            if (from == to || x.Length == 0) return x;
            int n = (int)((long)x.Length * to / from);
            short[] y = new short[n];
            double step = from / (double)to;
            for (int i = 0; i < n; i++)
            {
                double p = i * step; int k = (int)p; double fr = p - k;
                int a = x[Math.Min(k, x.Length - 1)], b = x[Math.Min(k + 1, x.Length - 1)];
                y[i] = (short)(a + (b - a) * fr);
            }
            return y;
        }
    }

    /// Talks to ReadBarVoice32.exe, which speaks Windows voices that only work in 32-bit programs
    /// (for example voices installed together with CD-ORD).
    class Voice32Client
    {
        Process proc;
        BinaryWriter w;
        BinaryReader r;
        public static string OverrideCommand, OverrideArgs;   // for testing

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

    // Turns numbers and symbols into Danish words (the built-in Danish voice only knows letters)
    static class DanishText
    {
        static readonly string[] Small = { "nul", "en", "to", "tre", "fire", "fem", "seks", "syv", "otte", "ni", "ti",
            "elleve", "tolv", "tretten", "fjorten", "femten", "seksten", "sytten", "atten", "nitten" };
        static readonly string[] Tens = { "", "", "tyve", "tredive", "fyrre", "halvtreds", "tres", "halvfjerds", "firs", "halvfems" };

        public static string Words(long n)
        {
            if (n < 0) return "minus " + Words(-n);
            if (n < 20) return Small[n];
            if (n < 100) { long u = n % 10; return (u > 0 ? (u == 1 ? "en" : Small[u]) + "og" : "") + Tens[n / 10]; }
            if (n < 1000)
            {
                long h = n / 100, r = n % 100;
                return (h == 1 ? "et" : Words(h)) + " hundrede" + (r > 0 ? " og " + Words(r) : "");
            }
            if (n < 1000000)
            {
                long t = n / 1000, r = n % 1000;
                return (t == 1 ? "et" : Words(t)) + " tusind" + (r == 0 ? "" : r < 100 ? " og " + Words(r) : " " + Words(r));
            }
            if (n < 1000000000)
            {
                long m = n / 1000000, r = n % 1000000;
                return (m == 1 ? "en million" : Words(m) + " millioner") + (r == 0 ? "" : r < 100 ? " og " + Words(r) : " " + Words(r));
            }
            return Digits(n.ToString());
        }

        static string Digits(string d)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in d) if (char.IsDigit(c)) { if (sb.Length > 0) sb.Append(' '); sb.Append(Small[c - '0']); }
            return sb.ToString();
        }

        static string Number(Match m)
        {
            string intPart = m.Groups[1].Value, dec = m.Groups[2].Value;
            bool grouped = intPart.Contains(".");
            string digits = intPart.Replace(".", "");
            string res;
            long n;
            if (digits.Length > 9 || !long.TryParse(digits, out n)) res = Digits(digits);
            else if (!grouped && digits.Length == 4 && n >= 1100 && n <= 1999 && dec.Length == 0)
                res = Words(n / 100) + " hundrede" + (n % 100 > 0 ? " og " + Words(n % 100) : "");   // years: nitten hundrede og ...
            else if (digits.Length > 1 && digits[0] == '0') res = Digits(digits);                      // phone numbers, codes
            else res = Words(n);
            if (dec.Length > 1)
            {
                string d = dec.Substring(1);
                long dn;
                res += " komma " + (d.Length <= 2 && d[0] != '0' && long.TryParse(d, out dn) ? Words(dn) : Digits(d));
            }
            return " " + res + " ";
        }

        public static string Normalize(string t)
        {
            t = Regex.Replace(t, @"\bkr\.", "kroner");
            t = t.Replace("%", " procent ").Replace("&", " og ").Replace("+", " plus ").Replace("=", " lig med ")
                 .Replace("§", " paragraf ").Replace("€", " euro ").Replace("$", " dollar ").Replace("°", " grader ")
                 .Replace("/", " ").Replace("\"", "").Replace("“", "").Replace("”", "").Replace("„", "").Replace("«", "").Replace("»", "")
                 .Replace("–", ", ").Replace("—", ", ").Replace("…", ".");
            t = Regex.Replace(t, @"(\d{1,3}(?:\.\d{3})+|\d+)(,\d+)?", Number);
            t = Regex.Replace(t, @"\s+", " ").Trim();
            return t.ToLowerInvariant();
        }
    }

    /// Works out, word by word, whether text is Danish or English, so each part gets the right voice.
    /// Uses word frequencies for both languages and keeps neighbouring words together (Viterbi).
    static class LangDetect
    {
        class Entry { public float Da, En; public bool HasDa, HasEn; }
        static Dictionary<string, Entry> words;
        static Dictionary<string, float[]> tri;
        static float triDefault = -14.5f;
        static readonly object lk = new object();
        public static string OverridePath;
        const float Floor = -18.42f;        // log(1e-8): word not in that language's list
        const float SwitchCost = 2.5f;      // how reluctant we are to change language between words

        static string DataPath { get { return OverridePath ?? Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "lang", "lang.tsv"); } }
        public static bool Available { get { return File.Exists(DataPath); } }

        static void Load()
        {
            if (words != null) return;
            Dictionary<string, Entry> w = new Dictionary<string, Entry>(80000);
            Dictionary<string, float[]> t = new Dictionary<string, float[]>(20000);
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string line in File.ReadAllLines(DataPath, Encoding.UTF8))
            {
                if (line.Length < 3 || line[0] == '#') continue;
                string[] f = line.Split('\t');
                if (f[0] == "W" && f.Length >= 4)
                {
                    Entry e = new Entry(); float v;
                    if (f[2].Length > 0 && float.TryParse(f[2], System.Globalization.NumberStyles.Float, inv, out v)) { e.Da = v; e.HasDa = true; }
                    if (f[3].Length > 0 && float.TryParse(f[3], System.Globalization.NumberStyles.Float, inv, out v)) { e.En = v; e.HasEn = true; }
                    w[f[1]] = e;
                }
                else if (f[0] == "T" && f.Length >= 4)
                {
                    float a, b;
                    if (float.TryParse(f[2], System.Globalization.NumberStyles.Float, inv, out a) && float.TryParse(f[3], System.Globalization.NumberStyles.Float, inv, out b))
                        t[f[1]] = new float[] { a, b };
                }
                else if (f[0] == "D" && f.Length >= 2)
                {
                    float.TryParse(f[1], System.Globalization.NumberStyles.Float, inv, out triDefault);
                }
            }
            tri = t; words = w;
        }

        static void TrigramScore(string w, out float da, out float en)
        {
            string p = "^" + w + "$";
            da = 0; en = 0; int n = 0;
            for (int i = 0; i + 3 <= p.Length; i++)
            {
                float[] v;
                if (tri.TryGetValue(p.Substring(i, 3), out v)) { da += v[0]; en += v[1]; }
                else { da += triDefault; en += triDefault; }
                n++;
            }
            if (n > 0) { da /= n; en /= n; }
        }

        static void Emission(string token, bool sentenceStart, out float da, out float en)
        {
            string w = token.ToLowerInvariant().Replace('’', '\'');
            Entry e;
            if (words.TryGetValue(w, out e))
            {
                da = e.HasDa ? e.Da : Floor;
                en = e.HasEn ? e.En : Floor;
            }
            else
            {
                TrigramScore(w, out da, out en);
                da *= 2; en *= 2;
                if (w.IndexOfAny(new char[] { 'æ', 'ø', 'å' }) >= 0) da += 5;
            }
            // a capital "I" in the middle of a sentence is the English word "I"
            if (token == "I" && !sentenceStart) en += 3;
        }

        static readonly Regex Tokens = new Regex(@"[^\W\d_][\w'’-]*|\s+|\d+(?:[.,]\d+)*|[^\w\s]+", RegexOptions.Compiled);

        /// Splits text into pieces, each with "da" or "en".
        public static List<KeyValuePair<string, string>> Segment(string text, string fallback)
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            lock (lk) { Load(); }
            MatchCollection ms = Tokens.Matches(text);
            List<string> toks = new List<string>();
            foreach (Match m in ms) toks.Add(m.Value);
            List<int> wi = new List<int>();
            List<float[]> E = new List<float[]>();
            bool start = true;
            for (int i = 0; i < toks.Count; i++)
            {
                string t = toks[i];
                if (char.IsLetter(t[0]))
                {
                    float a, b;
                    Emission(t, start, out a, out b);
                    wi.Add(i); E.Add(new float[] { a, b });
                    start = false;
                }
                else if (t.IndexOfAny(new char[] { '.', '!', '?' }) >= 0) start = true;
            }
            if (wi.Count == 0) { result.Add(new KeyValuePair<string, string>(fallback, text)); return result; }

            // Viterbi over two states: 0 = Danish, 1 = English
            int n = E.Count;
            float[,] V = new float[n, 2];
            int[,] B = new int[n, 2];
            V[0, 0] = E[0][0]; V[0, 1] = E[0][1];
            for (int k = 1; k < n; k++)
                for (int l = 0; l < 2; l++)
                {
                    float stay = V[k - 1, l], move = V[k - 1, 1 - l] - SwitchCost;
                    if (stay >= move) { V[k, l] = stay + E[k][l]; B[k, l] = l; }
                    else { V[k, l] = move + E[k][l]; B[k, l] = 1 - l; }
                }
            int[] path = new int[n];
            path[n - 1] = V[n - 1, 0] >= V[n - 1, 1] ? 0 : 1;
            for (int k = n - 1; k > 0; k--) path[k - 1] = B[k, path[k]];

            string[] lab = new string[toks.Count];
            for (int j = 0; j < n; j++) lab[wi[j]] = path[j] == 0 ? "da" : "en";
            string cur = null;
            StringBuilder buf = new StringBuilder();
            for (int i = 0; i < toks.Count; i++)
            {
                string l = lab[i];
                if (l != null && cur != null && l != cur && buf.ToString().Trim().Length > 0)
                {
                    result.Add(new KeyValuePair<string, string>(cur, buf.ToString()));
                    buf.Length = 0;
                }
                if (l != null) cur = l;
                buf.Append(toks[i]);
            }
            if (buf.ToString().Trim().Length > 0) result.Add(new KeyValuePair<string, string>(cur ?? fallback, buf.ToString()));
            return result;
        }
    }

    class Speech
    {
        public const int MinWpm = 80, MaxWpm = 1000;

        const string SampleEn = "This is a short sample text that helps the program measure how fast the chosen voice speaks. " +
            "It uses ordinary words of normal length, so the result should match what you hear when you read everyday text on your computer.";
        const string SampleDa = "Dette er en kort prøvetekst, som hjælper programmet med at måle, hvor hurtigt den valgte stemme taler. " +
            "Den bruger almindelige ord af normal længde, så resultatet passer til det, du hører, når du læser helt almindelig tekst på din computer.";

        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Dictionary<string, object> tokens = new Dictionary<string, object>();
        readonly Dictionary<string, double> wpmCache = new Dictionary<string, double>();
        object spVoice;

        public readonly List<VoiceInfo> Voices = new List<VoiceInfo>();
        public readonly WavePlayer Player = new WavePlayer();

        int gen;                 // current reading generation (incremented on every start/stop)
        volatile int producing;  // generation still being synthesized, or 0

        public Func<int> GetWpm;
        public Func<string, float[]> GetTune;   // voice id -> {pitch, expressiveness, treble}
        public Func<int> GetPauseMs;          // read on the speech thread
        public Action<string> OnError;    // called on the speech thread

        public Speech()
        {
            Thread t = new Thread(Loop);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        void Loop()
        {
            foreach (Action a in queue.GetConsumingEnumerable())
            {
                try { a(); }
                catch (Exception ex)
                {
                    Log.Write("Speech error: " + ex);
                    if (OnError != null) OnError(Inner(ex).Message);
                }
            }
        }

        static Exception Inner(Exception ex) { while (ex.InnerException != null) ex = ex.InnerException; return ex; }

        // ---- COM helpers (reflection-based IDispatch calls, no extra references needed)
        static object Create(string progId)
        {
            Type t = Type.GetTypeFromProgID(progId);
            if (t == null) throw new Exception("Windows speech (SAPI) is not available: " + progId);
            return Activator.CreateInstance(t);
        }
        static object Call(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }
        static object Get(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args); }
        static void Set(object o, string name, object v) { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { v }); }
        static void SetRef(object o, string name, object v) { o.GetType().InvokeMember(name, BindingFlags.PutRefDispProperty, null, o, new object[] { v }); }

        /// Loads the list of installed voices (blocking). Call once at start-up.
        public void LoadVoices()
        {
            ManualResetEvent done = new ManualResetEvent(false);
            queue.Add(delegate
            {
                try { LoadBundled(); } catch (Exception ex) { Log.Write("Bundled voices: " + ex); }
                try
                {
                    spVoice = Create("SAPI.SpVoice");
                    // Modern Windows 10/11 voices (this is where the Danish voice "Helle" lives)
                    AddCategory(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices", true);
                    // Classic SAPI voices (incl. any third-party voices)
                    AddCategory(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices", false);
                    AddCategory(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Speech\Voices", false);
                }
                catch (Exception ex) { Log.Write("LoadVoices: " + ex); }
                finally
                {
                    AddVoices32();
                    done.Set();
                }
            });
            done.WaitOne(15000);
        }

        readonly Dictionary<string, IntPtr> engines = new Dictionary<string, IntPtr>();
        readonly Voice32Client voice32 = new Voice32Client();

        public void StopHelpers() { voice32.Stop(); }

        /// Adds voices that only 32-bit programs can see (registered under WOW6432Node).
        void AddVoices32()
        {
            if (!Voice32Client.Available) return;
            try
            {
                foreach (string[] v in voice32.ListVoices())
                {
                    if (FindVoice(v[0]) != null) continue;
                    int lcid = 0;
                    string first = v[2].Split(';')[0].Trim();
                    if (first.Length > 0) int.TryParse(first, System.Globalization.NumberStyles.HexNumber, null, out lcid);
                    VoiceInfo vi = new VoiceInfo();
                    vi.Id = v[0]; vi.Name = v[1]; vi.Lcid = lcid; vi.Needs32 = true;
                    Voices.Add(vi);
                    Log.Write("32-bit voice: " + v[1] + "  lang=" + v[2] + "  " + v[0]);
                }
            }
            catch (Exception ex) { Log.Write("32-bit voices: " + ex.Message); }
        }

        /// Finds voices in the "voices" folder next to ReadBar.exe. Each has a voice.ini file.
        void LoadBundled()
        {
            string root = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "voices");
            if (!Directory.Exists(root)) { Log.Write("No voices folder: " + root); return; }
            foreach (string dir in Directory.GetDirectories(root))
            {
                string ini = Path.Combine(dir, "voice.ini");
                if (!File.Exists(ini)) continue;
                VoiceInfo v = new VoiceInfo();
                v.Bundled = true; v.Dir = dir; v.Id = "bundled:" + Path.GetFileName(dir);
                v.Model = "model.onnx"; v.Tokens = "tokens.txt"; v.Name = Path.GetFileName(dir);
                foreach (string line in File.ReadAllLines(ini, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim().ToLowerInvariant(), val = line.Substring(i + 1).Trim();
                    if (k == "name") v.Name = val;
                    else if (k == "lang") v.Lcid = val.StartsWith("da") ? 0x406 : val.StartsWith("en") ? 0x409 : 0;
                    else if (k == "model") v.Model = val;
                    else if (k == "tokens") v.Tokens = val;
                    else if (k == "espeak") v.Espeak = val;
                    else if (k == "default") v.Preferred = val == "1" || val.ToLowerInvariant() == "true";
                }
                Voices.Add(v);
                Log.Write("Built-in voice: " + v.Name + " in " + dir);
            }
        }

        void AddCategory(string id, bool oneCore)
        {
            try
            {
                object cat = Create("SAPI.SpObjectTokenCategory");
                Call(cat, "SetId", id, false);
                object toks = Call(cat, "EnumerateTokens", "", "");
                int n = (int)Get(toks, "Count");
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        object tok = Call(toks, "Item", i);
                        string tid = (string)Get(tok, "Id");
                        if (tokens.ContainsKey(tid)) continue;
                        string name = (string)Call(tok, "GetDescription", 0);
                        string langAttr = "";
                        try { langAttr = (string)Call(tok, "GetAttribute", "Language") ?? ""; } catch { }
                        int lcid = 0;
                        string first = langAttr.Split(';')[0].Trim();
                        if (first.Length > 0) int.TryParse(first, System.Globalization.NumberStyles.HexNumber, null, out lcid);
                        tokens[tid] = tok;
                        VoiceInfo v = new VoiceInfo();
                        v.Id = tid; v.Name = name; v.Lcid = lcid; v.OneCore = oneCore;
                        Voices.Add(v);
                        Log.Write("Voice: " + name + "  lang=" + langAttr + "  " + tid);
                    }
                    catch (Exception ex) { Log.Write("Voice token error: " + ex.Message); }
                }
            }
            catch (Exception ex) { Log.Write("Category " + id + ": " + ex.Message); }
        }

        public VoiceInfo FindVoice(string id)
        {
            foreach (VoiceInfo v in Voices) if (v.Id == id) return v;
            return null;
        }

        /// Picks the saved voice for a language, or the best installed one.
        public VoiceInfo VoiceFor(string lang, string savedId)
        {
            VoiceInfo v = FindVoice(savedId);
            if (v != null && v.Lang == lang) return v;
            VoiceInfo best = null;
            foreach (VoiceInfo c in Voices)
            {
                if (c.Lang != lang) continue;
                if (best == null) { best = c; continue; }
                // prefer modern voices; for English prefer US
                int sc = (c.Preferred ? 8 : 0) + (c.Bundled ? 4 : 0) + (c.OneCore ? 2 : 0) + (c.Lcid == 0x409 ? 1 : 0);
                int sb = (best.Preferred ? 8 : 0) + (best.Bundled ? 4 : 0) + (best.OneCore ? 2 : 0) + (best.Lcid == 0x409 ? 1 : 0);
                if (sc > sb) best = c;
            }
            return best;
        }

        // ---- synthesis
        short[] Synthesize(string voiceId, string text, int rate)
        {
            VoiceInfo bv = FindVoice(voiceId);
            if (bv != null && bv.Bundled)
            {
                IntPtr eng;
                float expr = GetTune != null ? GetTune(voiceId)[1] : 58f;
                float noise = 0.15f + Math.Max(0, Math.Min(100, expr)) / 100f * 0.9f;
                string ekey = voiceId + "|" + noise.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                if (!engines.TryGetValue(ekey, out eng)) { eng = Sherpa.Create(bv, noise); engines[ekey] = eng; }
                int sr;
                // rate -10..10 -> neural voice speed 0.5x .. 2x
                if (string.IsNullOrEmpty(bv.Espeak) && bv.IsDanish) text = DanishText.Normalize(text);
                short[] o = Sherpa.Generate(eng, text, (float)Math.Pow(2.0, rate / 10.0), out sr);
                return Sherpa.Resample(o, sr, WavePlayer.SampleRate);
            }
            if (bv != null && bv.Needs32) return voice32.Speak(voiceId, rate, text);
            if (spVoice == null) throw new Exception("Windows speech is not available on this PC.");
            try { return SynthesizeSapi64(voiceId, text, rate); }
            catch (Exception ex)
            {
                Exception inner = ex; while (inner.InnerException != null) inner = inner.InnerException;
                bool notRegistered = inner is COMException && ((COMException)inner).ErrorCode == unchecked((int)0x80040154);
                if (!notRegistered || !Voice32Client.Available || bv == null) throw;
                // this voice was installed for 32-bit programs only: use the 32-bit helper from now on
                bv.Needs32 = true;
                Log.Write("Voice " + bv.Name + " only works in 32-bit programs; using ReadBarVoice32.exe.");
                return voice32.Speak(voiceId, rate, text);
            }
        }

        short[] SynthesizeSapi64(string voiceId, string text, int rate)
        {
            object fmt = Create("SAPI.SpAudioFormat");
            Set(fmt, "Type", 22); // SAFT22kHz16BitMono
            object ms = Create("SAPI.SpMemoryStream");
            SetRef(ms, "Format", fmt);
            SetRef(spVoice, "Voice", tokens[voiceId]);
            SetRef(spVoice, "AudioOutputStream", ms);
            Set(spVoice, "Rate", rate);
            Set(spVoice, "Volume", 100);
            Call(spVoice, "Speak", text, 16); // SVSFIsNotXML, synchronous
            byte[] data = (byte[])Call(ms, "GetData");
            short[] pcm = new short[data.Length / 2];
            Buffer.BlockCopy(data, 0, pcm, 0, pcm.Length * 2);
            try { Marshal.ReleaseComObject(ms); Marshal.ReleaseComObject(fmt); } catch { }
            return pcm;
        }

        static int CountWords(string s)
        {
            return s.Split(new char[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
        }

        /// Measures the real words-per-minute of a voice at a SAPI rate (-10..10). Cached.
        double MeasureWpm(string voiceId, int rate)
        {
            string key = voiceId + "|" + rate;
            double w;
            if (wpmCache.TryGetValue(key, out w)) return w;
            VoiceInfo v = FindVoice(voiceId);
            string sample = (v != null && v.IsDanish) ? SampleDa : SampleEn;
            short[] pcm = Audio.TrimSilence(Synthesize(voiceId, sample, rate), WavePlayer.SampleRate, 0, 0);
            double secs = Math.Max(0.5, pcm.Length / (double)WavePlayer.SampleRate);
            w = CountWords(sample) / secs * 60.0;
            wpmCache[key] = w;
            Log.Write(string.Format("Calibrated {0} rate {1}: {2:0} wpm", v != null ? v.Name : voiceId, rate, w));
            return w;
        }

        /// Works out which SAPI rate to use and how much to time-stretch to hit the target speed.
        void Plan(string voiceId, int targetWpm, out int rate, out double stretch)
        {
            double baseWpm = MeasureWpm(voiceId, 0);
            // SAPI: each +10 in rate is roughly 3x faster
            VoiceInfo pv = FindVoice(voiceId);
            double perTen = (pv != null && pv.Bundled) ? 2.0 : 3.0;   // speed change for +10 rate steps
            double r = 10.0 * Math.Log(targetWpm / baseWpm) / Math.Log(perTen);
            rate = (int)Math.Round(Math.Max(-10, Math.Min(10, r)));
            double actual = MeasureWpm(voiceId, rate);
            stretch = targetWpm / actual;
            // fine-tune: if stretching a lot, see whether a neighbouring rate needs less
            if (stretch > 1.15 && rate < 10)
            {
                double a2 = MeasureWpm(voiceId, rate + 1);
                if (Math.Abs(Math.Log(targetWpm / a2)) < Math.Abs(Math.Log(stretch))) { rate++; stretch = targetWpm / a2; }
            }
            else if (stretch < 0.87 && rate > -10)
            {
                double a2 = MeasureWpm(voiceId, rate - 1);
                if (Math.Abs(Math.Log(targetWpm / a2)) < Math.Abs(Math.Log(stretch))) { rate--; stretch = targetWpm / a2; }
            }
            stretch = Math.Max(0.3, Math.Min(4.0, stretch));
        }

        /// Pre-measures a voice so the first Read starts quickly.
        public void Warmup(string voiceId, int wpm)
        {
            if (voiceId == null) return;
            queue.Add(delegate { int r; double s; Plan(voiceId, wpm, out r, out s); });
        }

        public bool Busy
        {
            get { int p = producing; return (p != 0 && p == gen) || !Player.Idle; }
        }

        public void Stop()
        {
            int g = Interlocked.Increment(ref gen);
            Player.Reset(g);
        }

        public void Start(string text, string voiceId) { Start(text, voiceId, null); }

        /// enVoiceId != null: automatic language - voiceId is the Danish voice, enVoiceId the English one.
        public void Start(string text, string voiceId, string enVoiceId)
        {
            int g = Interlocked.Increment(ref gen);
            Player.Reset(g);
            producing = g;
            List<string> chunks = TextSplit.Chunks(text);
            queue.Add(delegate
            {
                try
                {
                    foreach (string chunk in chunks)
                    {
                        // keep only a few seconds of audio ready, so speed changes apply quickly
                        while (gen == g && Player.QueuedSeconds > 3.0) Thread.Sleep(40);
                        if (gen != g) return;
                        List<KeyValuePair<string, string>> parts;
                        if (enVoiceId == null) { parts = new List<KeyValuePair<string, string>>(); parts.Add(new KeyValuePair<string, string>("", chunk)); }
                        else
                        {
                            try { parts = LangDetect.Segment(chunk, "da"); }
                            catch (Exception ex) { Log.Write("Language detection: " + ex.Message); parts = new List<KeyValuePair<string, string>>(); parts.Add(new KeyValuePair<string, string>("da", chunk)); }
                        }
                        for (int pi = 0; pi < parts.Count; pi++)
                        {
                            string vid = parts[pi].Key == "en" && enVoiceId != null ? enVoiceId : voiceId;
                            string piece = parts[pi].Value.Trim();
                            if (piece.Length == 0) continue;
                            bool last = pi == parts.Count - 1;
                            int wpm = GetWpm != null ? GetWpm() : 200;
                            int rate; double stretch;
                            Plan(vid, wpm, out rate, out stretch);
                            if (gen != g) return;
                            short[] pcm = Synthesize(vid, piece, rate);
                            // inside a sentence the voices hand over with only a short gap
                            int pauseMs = GetPauseMs != null ? GetPauseMs() : 220;
                            pcm = Audio.TrimSilence(pcm, WavePlayer.SampleRate, last ? 15 : 5, last ? (int)(pauseMs * stretch) : 60);
                            float[] tune = GetTune != null ? GetTune(vid) : new float[] { 0, 58, 0 };
                            pcm = Audio.PitchAndSpeed(pcm, stretch, tune[0], WavePlayer.SampleRate);
                            pcm = Audio.Treble(pcm, tune[2], WavePlayer.SampleRate);
                            if (gen != g) return;
                            Player.Enqueue(pcm, g);
                        }
                    }
                }
                finally
                {
                    if (producing == g) producing = 0;
                }
            });
        }
    }

    // ------------------------------------------------------------------ Audio processing
    static class Audio
    {
        /// Changes speed and pitch separately. semitones: +12 = one octave higher.
        public static short[] PitchAndSpeed(short[] x, double speed, float semitones, int sr)
        {
            if (Math.Abs(semitones) < 0.05f) return Stretch(x, speed, sr);
            double p = Math.Pow(2.0, semitones / 12.0);
            // make it p times longer without changing pitch, then play it p times faster (raises pitch by p)
            short[] y = Stretch(x, speed / p, sr);
            return Sherpa.Resample(y, (int)Math.Round(sr * p), sr);
        }

        /// Brighter (+dB) or softer/darker (-dB) sound: a gentle high-shelf filter above about 3 kHz.
        public static short[] Treble(short[] x, float dB, int sr)
        {
            if (Math.Abs(dB) < 0.1f || x.Length == 0) return x;
            double g = Math.Pow(10, dB / 20.0) - 1;
            double a = Math.Exp(-2 * Math.PI * 3000.0 / sr);
            double lp = 0;
            short[] y = new short[x.Length];
            for (int i = 0; i < x.Length; i++)
            {
                lp = (1 - a) * x[i] + a * lp;
                double v = x[i] + g * (x[i] - lp);
                if (v > 32767) v = 32767; if (v < -32768) v = -32768;
                y[i] = (short)v;
            }
            return y;
        }

        /// Removes leading/trailing silence, keeping a little of each (ms).
        public static short[] TrimSilence(short[] x, int sr, int keepLeadMs, int keepTrailMs)
        {
            const int thr = 400;
            int win = sr / 100; // 10 ms
            int start = 0, end = x.Length;
            for (int i = 0; i + win <= x.Length; i += win / 2)
            {
                if (Peak(x, i, win) > thr) { start = i; break; }
                start = i;
            }
            for (int i = x.Length - win; i >= 0; i -= win / 2)
            {
                if (Peak(x, i, win) > thr) { end = i + win; break; }
                end = i;
            }
            if (end <= start) return new short[0];
            start = Math.Max(0, start - keepLeadMs * sr / 1000);
            end = Math.Min(x.Length, end + keepTrailMs * sr / 1000);
            short[] y = new short[end - start];
            Array.Copy(x, start, y, 0, y.Length);
            return y;
        }

        static int Peak(short[] x, int at, int n)
        {
            int m = 0;
            for (int i = at; i < at + n && i < x.Length; i++) { int a = Math.Abs((int)x[i]); if (a > m) m = a; }
            return m;
        }

        /// WSOLA time-stretch: speeds speech up (factor > 1) or slows it down (< 1) without changing the pitch.
        public static short[] Stretch(short[] x, double factor, int sr)
        {
            if (x.Length == 0 || Math.Abs(factor - 1.0) < 0.03) return x;
            int N = (int)(sr * 0.024); if ((N & 1) == 1) N++;
            int Hs = N / 2;
            double Ha = Hs * factor;
            int tol = N / 3;
            float[] win = new float[N];
            for (int i = 0; i < N; i++) win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));

            int outLen = (int)(x.Length / factor);
            float[] y = new float[outLen + N + 1];
            float[] w = new float[outLen + N + 1];
            int prev = 0;
            for (int k = 0; ; k++)
            {
                int outPos = k * Hs;
                if (outPos >= outLen) break;
                int nominal = (int)(k * Ha);
                int best;
                if (k == 0) best = 0;
                else
                {
                    int natural = prev + Hs;
                    int lo = Math.Max(0, nominal - tol);
                    int hi = Math.Min(x.Length - N, nominal + tol);
                    if (hi < lo)
                    {
                        best = Math.Max(0, Math.Min(nominal, x.Length - 1));
                    }
                    else
                    {
                        best = Math.Max(lo, Math.Min(hi, nominal));
                        double bestScore = double.MinValue;
                        bool natOk = natural + N <= x.Length;
                        if (natOk)
                        {
                            for (int c = lo; c <= hi; c++)
                            {
                                double dot = 0, en = 1e-6;
                                for (int i = 0; i < N; i += 4)
                                {
                                    double a = x[c + i];
                                    dot += a * x[natural + i];
                                    en += a * a;
                                }
                                double score = dot / Math.Sqrt(en);
                                if (score > bestScore) { bestScore = score; best = c; }
                            }
                        }
                    }
                }
                for (int i = 0; i < N; i++)
                {
                    int src = best + i;
                    float s = src < x.Length ? x[src] : 0f;
                    y[outPos + i] += s * win[i];
                    w[outPos + i] += win[i];
                }
                prev = best;
            }
            short[] o = new short[outLen];
            for (int i = 0; i < outLen; i++)
            {
                float v = w[i] > 0.05f ? y[i] / w[i] : y[i];
                if (v > 32767) v = 32767; if (v < -32768) v = -32768;
                o[i] = (short)v;
            }
            // short fade in/out to avoid clicks between pieces
            int f = Math.Min(o.Length / 2, sr / 400);
            for (int i = 0; i < f; i++) { o[i] = (short)(o[i] * i / f); o[o.Length - 1 - i] = (short)(o[o.Length - 1 - i] * i / f); }
            return o;
        }
    }

    // ------------------------------------------------------------------ Text splitting
    static class TextSplit
    {
        public static string Clean(string t)
        {
            if (t == null) return "";
            t = t.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ').Replace(' ', ' ');
            t = Regex.Replace(t, @"(\p{L})[-­]\n(\p{Ll})", "$1$2");   // words hyphenated across lines
            t = t.Replace("­", "");
            string[] lines = t.Split('\n');
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) { if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n'); continue; }
                if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                {
                    char last = sb[sb.Length - 1];
                    char next = line[0];
                    bool lastPunct = ".!?:;".IndexOf(last) >= 0;
                    bool nextStarts = char.IsUpper(next) || char.IsDigit(next) || "•-–*·".IndexOf(next) >= 0;
                    if (!lastPunct && nextStarts) sb.Append('\n');   // heading / list item -> pause
                    else sb.Append(' ');                             // wrapped line -> join
                }
                sb.Append(line);
            }
            return Regex.Replace(sb.ToString(), @"[ ]{2,}", " ").Trim();
        }

        public static List<string> Chunks(string text)
        {
            text = Clean(text);
            List<string> sentences = new List<string>();
            foreach (string para in text.Split('\n'))
            {
                string ptext = para.Trim();
                if (ptext.Length == 0) continue;
                // headings and list items have no full stop: add one so the voice pauses
                if (".!?:;,".IndexOf(ptext[ptext.Length - 1]) < 0) ptext += ".";
                ptext = Regex.Replace(ptext, @"^[•·*–-]\s*", "");
                foreach (string s in Regex.Split(ptext, @"(?<=[.!?:;])\s+"))
                {
                    string t = s.Trim();
                    if (t.Length == 0) continue;
                    // split very long sentences at commas / spaces
                    while (t.Length > 260)
                    {
                        int cut = t.LastIndexOfAny(new char[] { ',', ')', '–' }, 220);
                        if (cut < 80) cut = t.LastIndexOf(' ', 220);
                        if (cut < 40) cut = 220;
                        sentences.Add(t.Substring(0, cut + 1).Trim());
                        t = t.Substring(cut + 1).Trim();
                    }
                    if (t.Length > 0) sentences.Add(t);
                }
            }
            // group short sentences together; keep the first piece small so reading starts fast
            List<string> chunks = new List<string>();
            StringBuilder cur = new StringBuilder();
            foreach (string s in sentences)
            {
                int limit = chunks.Count == 0 ? 90 : 200;
                if (cur.Length > 0 && cur.Length + s.Length + 1 > limit)
                {
                    chunks.Add(cur.ToString());
                    cur.Length = 0;
                }
                if (cur.Length > 0) cur.Append(' ');
                cur.Append(s);
            }
            if (cur.Length > 0) chunks.Add(cur.ToString());
            return chunks;
        }
    }

    // ------------------------------------------------------------------ UI
    // ------------------------------------------------------------------ Automatic updates from GitHub
    /// Keeps the ReadBar folder the same as the newest version on GitHub.
    /// update.txt lists every file with its SHA-256; only files that changed are downloaded,
    /// each one is checked before it is used, and the running program is swapped by renaming.
    static class Updater
    {
        public static string Base = "https://raw.githubusercontent.com/Jovills/ReadBar/main/ReadBar/";
        const string ManifestName = "update.txt";
        public const string NewSuffix = ".rbnew", OldSuffix = ".rbold";

        public class Item { public string Hash, Path; public long Size; }

        public static string Dir { get { return System.IO.Path.GetDirectoryName(Application.ExecutablePath); } }

        public static Dictionary<string, Item> Parse(string text, out string version)
        {
            version = "";
            Dictionary<string, Item> d = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            if (text == null) return d;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("version=")) { version = line.Substring(8).Trim(); continue; }
                string[] f = line.Split(new char[] { ' ' }, 3);
                long size;
                if (f.Length == 3 && f[0].Length == 64 && long.TryParse(f[1], out size))
                {
                    Item it = new Item(); it.Hash = f[0].ToLowerInvariant(); it.Size = size; it.Path = f[2].Trim();
                    if (it.Path.Contains("..") || System.IO.Path.IsPathRooted(it.Path)) continue;   // never write outside the folder
                    d[it.Path] = it;
                }
            }
            return d;
        }

        public static string LocalManifestText()
        {
            string p = System.IO.Path.Combine(Dir, ManifestName);
            try { return File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : null; } catch { return null; }
        }

        public static string LocalVersion()
        {
            string v; Parse(LocalManifestText(), out v);
            return v.Length > 0 ? v : "(unknown)";
        }

        static string Local(string rel) { return System.IO.Path.Combine(Dir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)); }

        static HttpWebResponse Get(string url)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = 30000; r.ReadWriteTimeout = 60000;
            r.UserAgent = "ReadBar-updater";
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return (HttpWebResponse)r.GetResponse();
        }

        static string Hash(string file)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = File.OpenRead(file))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// The update waiting to be installed (files already downloaded and checked).
        public class Pending { public string ManifestText, Version; public List<Item> Changed = new List<Item>(); public List<string> Removed = new List<string>(); }

        /// Looks for a newer version and downloads the changed files next to the old ones (*.rbnew).
        /// Returns null when ReadBar is already up to date.
        public static Pending CheckAndDownload()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string remoteText;
            using (HttpWebResponse resp = Get(Base + ManifestName + "?t=" + DateTime.UtcNow.Ticks))
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                remoteText = sr.ReadToEnd();
            string rv, lv;
            Dictionary<string, Item> remote = Parse(remoteText, out rv);
            Dictionary<string, Item> local = Parse(LocalManifestText(), out lv);
            if (remote.Count == 0) throw new Exception("The update list on GitHub could not be read.");

            Pending p = new Pending(); p.ManifestText = remoteText; p.Version = rv;
            foreach (Item it in remote.Values)
            {
                Item li;
                string path = Local(it.Path);
                bool same = local.TryGetValue(it.Path, out li) && li.Hash == it.Hash && File.Exists(path) && new FileInfo(path).Length == it.Size;
                if (!same) p.Changed.Add(it);
            }
            foreach (string old in local.Keys) if (!remote.ContainsKey(old)) p.Removed.Add(old);
            if (p.Changed.Count == 0 && p.Removed.Count == 0)
            {
                if (lv != rv) WriteManifest(remoteText);
                return null;
            }

            foreach (Item it in p.Changed)
            {
                string target = Local(it.Path);
                string tmp = target + NewSuffix;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                // already downloaded earlier and still correct?
                if (File.Exists(tmp) && new FileInfo(tmp).Length == it.Size && Hash(tmp) == it.Hash) continue;
                using (HttpWebResponse resp = Get(Base + Uri.EscapeUriString(it.Path) + "?v=" + it.Hash.Substring(0, 12)))
                using (Stream src = resp.GetResponseStream())
                using (FileStream dst = File.Create(tmp))
                    src.CopyTo(dst);
                if (Hash(tmp) != it.Hash)
                {
                    try { File.Delete(tmp); } catch { }
                    throw new Exception("A downloaded file was not correct (" + it.Path + "). Will try again later.");
                }
            }
            Log.Write("Update " + rv + " downloaded: " + p.Changed.Count + " file(s) changed, " + p.Removed.Count + " removed.");
            return p;
        }

        static void WriteManifest(string text)
        {
            File.WriteAllText(System.IO.Path.Combine(Dir, ManifestName), text, new UTF8Encoding(false));
        }

        /// Swaps in the downloaded files. Files in use (like ReadBar.exe itself) are renamed out of the way.
        public static void Apply(Pending p)
        {
            foreach (Item it in p.Changed)
            {
                string target = Local(it.Path);
                MoveAside(target);
                File.Move(target + NewSuffix, target);
            }
            foreach (string rel in p.Removed)
            {
                string target = Local(rel);
                if (File.Exists(target)) MoveAside(target);
            }
            WriteManifest(p.ManifestText);
            Log.Write("Update " + p.Version + " installed.");
        }

        static void MoveAside(string target)
        {
            if (!File.Exists(target)) return;
            try { File.Delete(target); return; } catch { }
            string old = target + OldSuffix;
            try { if (File.Exists(old)) File.Delete(old); } catch { old = target + "." + DateTime.Now.Ticks + OldSuffix; }
            File.Move(target, old);
        }

        /// Deletes the old files left over from the last update (they were in use then).
        public static void CleanUp()
        {
            try
            {
                foreach (string f in Directory.GetFiles(Dir, "*" + OldSuffix, SearchOption.AllDirectories))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ Keyboard shortcuts
    static class Shortcuts
    {
        public const int MOD_ALT = 1, MOD_CTRL = 2, MOD_SHIFT = 4;
        // id, name shown to the user, default modifiers, default key
        public static readonly string[] Ids = { "read", "pause", "stop", "picture", "toggle", "faster", "slower", "lang", "hide" };
        public static readonly string[] Names = {
            "Read highlighted text",
            "Pause / continue",
            "Stop reading",
            "Read text in a picture (draw a box)",
            "Read / stop (one key does both)",
            "Faster",
            "Slower",
            "Switch language (DA / EN / AUTO)",
            "Show / hide ReadBar" };
        static readonly int[][] Defaults = {
            new int[] { 0, 0x71 },                          // F2
            new int[] { 0, 0x72 },                          // F3
            new int[] { 0, 0x73 },                          // F4
            new int[] { 0, 0x76 },                          // F7
            new int[] { MOD_CTRL | MOD_SHIFT, 0x20 },       // Ctrl+Shift+Space
            new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 } };

        public static int[] Default(string id) { int i = Array.IndexOf(Ids, id); return new int[] { Defaults[i][0], Defaults[i][1] }; }

        public static void FillDefaults(Settings s)
        {
            foreach (string id in Ids)
            {
                if (s.Keys.ContainsKey(id)) continue;
                int[] d = Default(id);
                if (!s.CdordKeys && (id == "read" || id == "pause" || id == "stop")) d = new int[] { 0, 0 };
                s.Keys[id] = d;
            }
        }

        public static string Describe(int mods, int vk)
        {
            if (vk == 0) return "(none)";
            StringBuilder sb = new StringBuilder();
            if ((mods & MOD_CTRL) != 0) sb.Append("Ctrl + ");
            if ((mods & MOD_ALT) != 0) sb.Append("Alt + ");
            if ((mods & MOD_SHIFT) != 0) sb.Append("Shift + ");
            sb.Append(KeyName(vk));
            return sb.ToString();
        }

        static string KeyName(int vk)
        {
            Keys k = (Keys)vk;
            switch (k)
            {
                case System.Windows.Forms.Keys.Space: return "Space";
                case System.Windows.Forms.Keys.Return: return "Enter";
                case System.Windows.Forms.Keys.Pause: return "Pause";
                case System.Windows.Forms.Keys.Prior: return "Page Up";
                case System.Windows.Forms.Keys.Next: return "Page Down";
                case System.Windows.Forms.Keys.Left: return "Left arrow";
                case System.Windows.Forms.Keys.Right: return "Right arrow";
                case System.Windows.Forms.Keys.Up: return "Up arrow";
                case System.Windows.Forms.Keys.Down: return "Down arrow";
                case System.Windows.Forms.Keys.Oemplus: return "+";
                case System.Windows.Forms.Keys.OemMinus: return "-";
                case System.Windows.Forms.Keys.Add: return "Num +";
                case System.Windows.Forms.Keys.Subtract: return "Num -";
            }
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            return k.ToString();
        }
    }

    // ------------------------------------------------------------------ OCR (text in pictures), Tesseract, runs offline
    static class Ocr
    {
        public const string Dll = "tesseract55-a353c6df28c139558755a8cce82db953.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr TessBaseAPICreate();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] static extern int TessBaseAPIInit3(IntPtr h, string datapath, string language);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetPageSegMode(IntPtr h, int mode);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetImage(IntPtr h, byte[] data, int w, int ht, int bytesPerPixel, int bytesPerLine);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetSourceResolution(IntPtr h, int ppi);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr h);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessDeleteText(IntPtr text);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPIDelete(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, int flags);

        static readonly object lk = new object();
        static IntPtr api = IntPtr.Zero;
        static string apiLang;
        static bool loaded;
        public static string OverrideDir;   // for testing

        public static string Dir { get { return OverrideDir ?? Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ocr"); } }
        public static bool Available { get { return OverrideDir != null || File.Exists(Path.Combine(Dir, Dll)); } }

        static void Load()
        {
            if (loaded || OverrideDir != null) { loaded = true; return; }
            // load the engine together with its helper DLLs from the ocr folder
            IntPtr m = LoadLibraryEx(Path.Combine(Dir, Dll), IntPtr.Zero, 0x8 /*LOAD_WITH_ALTERED_SEARCH_PATH*/);
            if (m == IntPtr.Zero) throw new Exception("Could not start the picture reader (error " + Marshal.GetLastWin32Error() + ").");
            loaded = true;
        }

        /// Reads the text in a picture. langs like "dan+eng".
        public static string Recognize(Bitmap src, string langs)
        {
            lock (lk)
            {
                Load();
                if (api == IntPtr.Zero || apiLang != langs)
                {
                    if (api != IntPtr.Zero) TessBaseAPIDelete(api);
                    api = TessBaseAPICreate();
                    string data = Sherpa.SafePath(Path.Combine(Dir, "tessdata"));
                    if (TessBaseAPIInit3(api, data, langs) != 0)
                    {
                        TessBaseAPIDelete(api); api = IntPtr.Zero;
                        throw new Exception("Could not load the picture reader's language files (" + langs + ").");
                    }
                    apiLang = langs;
                    TessBaseAPISetPageSegMode(api, 3);   // automatic page layout
                }
                int w, h;
                byte[] gray = Prepare(src, out w, out h);
                TessBaseAPISetImage(api, gray, w, h, 1, w);
                TessBaseAPISetSourceResolution(api, 300);
                IntPtr t = TessBaseAPIGetUTF8Text(api);
                if (t == IntPtr.Zero) return "";
                try
                {
                    int n = 0;
                    while (Marshal.ReadByte(t, n) != 0) n++;
                    byte[] b = new byte[n];
                    Marshal.Copy(t, b, 0, n);
                    return Encoding.UTF8.GetString(b);
                }
                finally { TessDeleteText(t); }
            }
        }

        /// Grey-scale, enlarge small screen text, and make it dark-on-light (what the OCR engine reads best).
        static byte[] Prepare(Bitmap src, out int w, out int h)
        {
            double scale = src.Height < 300 ? 3.0 : src.Height < 900 ? 2.0 : 1.0;
            w = Math.Max(1, (int)(src.Width * scale)); h = Math.Max(1, (int)(src.Height * scale));
            w = (w + 3) & ~3;
            using (Bitmap big = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(big))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, (int)(src.Width * scale), h));
                }
                System.Drawing.Imaging.BitmapData bd = big.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                byte[] px = new byte[bd.Stride * h];
                Marshal.Copy(bd.Scan0, px, 0, px.Length);
                big.UnlockBits(bd);
                byte[] gray = new byte[w * h];
                long sum = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * bd.Stride + x * 4;
                        int v = (px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) >> 8;   // B,G,R
                        gray[y * w + x] = (byte)v; sum += v;
                    }
                if (sum / (long)(w * h) < 120)   // dark background with light text: flip it
                    for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(255 - gray[i]);
                return gray;
            }
        }
    }

    /// Full-screen overlay: drag a box around the text you want read.
    class SnipForm : Form
    {
        readonly Bitmap shot;
        readonly Rectangle virt;
        Point start; Rectangle sel; bool down;
        public Bitmap Result;

        public SnipForm()
        {
            virt = SystemInformation.VirtualScreen;
            shot = new Bitmap(virt.Width, virt.Height);
            using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(virt.Location, Point.Empty, virt.Size);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virt;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            Text = "ReadBar - draw a box";
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } base.OnKeyDown(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
            down = true; start = e.Location; sel = new Rectangle(e.Location, Size.Empty); Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!down) return;
            Rectangle old = sel;
            sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
            Rectangle inv = Rectangle.Union(old, sel); inv.Inflate(6, 6);
            Invalidate(inv);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!down) return;
            down = false;
            if (sel.Width < 8 || sel.Height < 8) { sel = Rectangle.Empty; Invalidate(); return; }
            Result = shot.Clone(sel, shot.PixelFormat);
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(shot, 0, 0);
            using (Region dim = new Region(ClientRectangle))
            {
                if (sel.Width > 0) dim.Exclude(sel);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRegion(b, dim);
            }
            if (sel.Width > 0)
                using (Pen p = new Pen(Color.FromArgb(27, 155, 230), 3)) g.DrawRectangle(p, sel);
            // instructions on the main screen
            Rectangle ps = Screen.PrimaryScreen.Bounds;
            string msg = "Drag a box around the text you want read.   Esc = cancel";
            using (Font f = new Font("Segoe UI", 16f, FontStyle.Bold))
            {
                Size sz = TextRenderer.MeasureText(msg, f);
                Rectangle r = new Rectangle(ps.X - virt.X + (ps.Width - sz.Width) / 2 - 16, ps.Y - virt.Y + 30, sz.Width + 32, sz.Height + 16);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 30, 31, 42))) g.FillRectangle(b, r);
                TextRenderer.DrawText(g, msg, f, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) shot.Dispose(); base.Dispose(disposing); }
    }

    /// Settings window for keyboard shortcuts.
    class ShortcutsForm : Form
    {
        readonly Dictionary<string, int[]> keys = new Dictionary<string, int[]>();
        readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
        string capturing;
        readonly Label hint;

        public Dictionary<string, int[]> Keys2 { get { return keys; } }

        public ShortcutsForm(Dictionary<string, int[]> current, ICollection<string> failed)
        {
            foreach (KeyValuePair<string, int[]> kv in current) keys[kv.Key] = new int[] { kv.Value[0], kv.Value[1] };
            Text = "ReadBar - keyboard shortcuts";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50);
            ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;

            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 3; t.AutoSize = true; t.Padding = new Padding(16); t.Dock = DockStyle.Top;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            Label head = new Label();
            head.Text = "Click a shortcut, then press the new keys.";
            head.AutoSize = true; head.Font = new Font("Segoe UI", 12f, FontStyle.Bold); head.Margin = new Padding(3, 3, 3, 12);
            t.Controls.Add(head, 0, 0); t.SetColumnSpan(head, 3);

            for (int i = 0; i < Shortcuts.Ids.Length; i++)
            {
                string id = Shortcuts.Ids[i];
                Label l = new Label();
                l.Text = Shortcuts.Names[i]; l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Margin = new Padding(3, 8, 16, 8);
                Button b = new Button();
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = Color.FromArgb(90, 94, 120);
                b.BackColor = Color.FromArgb(52, 54, 70); b.ForeColor = Color.White;
                b.Dock = DockStyle.Fill; b.Height = 38; b.Margin = new Padding(3, 4, 3, 4);
                b.Click += delegate { StartCapture(id); };
                buttons[id] = b;
                Button clear = new Button();
                clear.Text = "✕"; clear.FlatStyle = FlatStyle.Flat; clear.FlatAppearance.BorderSize = 0;
                clear.BackColor = Color.FromArgb(52, 54, 70); clear.ForeColor = Color.White;
                clear.Dock = DockStyle.Fill; clear.Margin = new Padding(3, 4, 3, 4);
                clear.Click += delegate { capturing = null; keys[id] = new int[] { 0, 0 }; Refresh2(); };
                new ToolTip().SetToolTip(clear, "No shortcut");
                t.Controls.Add(l, 0, i + 1); t.Controls.Add(b, 1, i + 1); t.Controls.Add(clear, 2, i + 1);
            }
            hint = new Label();
            hint.AutoSize = false; hint.Height = 54; hint.Dock = DockStyle.Fill; hint.ForeColor = Color.FromArgb(255, 200, 80);
            t.Controls.Add(hint, 0, Shortcuts.Ids.Length + 1); t.SetColumnSpan(hint, 3);

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(12, 8, 12, 8);
            Button ok = MakeBottom("Save", Color.FromArgb(38, 132, 64)); ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Button cancel = MakeBottom("Cancel", Color.FromArgb(52, 54, 70)); cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Button reset = MakeBottom("Reset all", Color.FromArgb(52, 54, 70));
            reset.Click += delegate { capturing = null; foreach (string id in Shortcuts.Ids) keys[id] = Shortcuts.Default(id); Refresh2(); };
            bottom.Controls.Add(ok); bottom.Controls.Add(cancel); bottom.Controls.Add(reset);

            Controls.Add(t);
            Controls.Add(bottom);
            ClientSize = new Size(Math.Max(620, t.PreferredSize.Width), t.PreferredSize.Height + bottom.Height);
            if (failed != null && failed.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (string id in failed) names.Add(Shortcuts.Names[Array.IndexOf(Shortcuts.Ids, id)]);
                hint.Text = "These shortcuts are used by another program, so they don't work now: " + string.Join(", ", names.ToArray()) + ". Choose other keys.";
            }
            Refresh2();
        }

        Button MakeBottom(string text, Color c)
        {
            Button b = new Button();
            b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(120, 40); b.Margin = new Padding(6, 0, 0, 0);
            return b;
        }

        void StartCapture(string id)
        {
            capturing = id;
            Refresh2();
            hint.Text = "Press the new keys now (for example F2, or Ctrl + Shift + R).  Esc = cancel.";
        }

        void Refresh2()
        {
            foreach (string id in Shortcuts.Ids)
            {
                Button b = buttons[id];
                if (id == capturing) { b.Text = "Press keys..."; b.BackColor = Color.FromArgb(27, 120, 190); }
                else { b.Text = Shortcuts.Describe(keys[id][0], keys[id][1]); b.BackColor = Color.FromArgb(52, 54, 70); }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (capturing == null) return base.ProcessCmdKey(ref msg, keyData);
            Keys code = keyData & System.Windows.Forms.Keys.KeyCode;
            if (code == System.Windows.Forms.Keys.ShiftKey || code == System.Windows.Forms.Keys.ControlKey || code == System.Windows.Forms.Keys.Menu ||
                code == System.Windows.Forms.Keys.LWin || code == System.Windows.Forms.Keys.RWin) return true;   // wait for the real key
            if (code == System.Windows.Forms.Keys.Escape) { capturing = null; hint.Text = ""; Refresh2(); return true; }
            int mods = 0;
            if ((keyData & System.Windows.Forms.Keys.Control) != 0) mods |= Shortcuts.MOD_CTRL;
            if ((keyData & System.Windows.Forms.Keys.Alt) != 0) mods |= Shortcuts.MOD_ALT;
            if ((keyData & System.Windows.Forms.Keys.Shift) != 0) mods |= Shortcuts.MOD_SHIFT;
            int vk = (int)code;
            bool plainTyping = (mods == 0 || mods == Shortcuts.MOD_SHIFT) &&
                ((vk >= 0x30 && vk <= 0x5A) || code == System.Windows.Forms.Keys.Space || code == System.Windows.Forms.Keys.Return ||
                 code == System.Windows.Forms.Keys.Back || code == System.Windows.Forms.Keys.Tab || (vk >= 0xBA && vk <= 0xE2));
            if (plainTyping)
            {
                hint.Text = "That key is used for typing. Use an F-key (F1-F12), or add Ctrl or Alt.";
                return true;
            }
            string id = capturing;
            capturing = null;
            hint.Text = "";
            foreach (string other in Shortcuts.Ids)
                if (other != id && keys[other][0] == mods && keys[other][1] == vk)
                {
                    keys[other] = new int[] { 0, 0 };
                    hint.Text = Shortcuts.Describe(mods, vk) + " was used for \"" + Shortcuts.Names[Array.IndexOf(Shortcuts.Ids, other)] + "\". It now does this instead.";
                }
            keys[id] = new int[] { mods, vk };
            Refresh2();
            return true;
        }
    }

    /// Settings window: choose voices and tune how they sound.
    class VoiceSettingsForm : Form
    {
        readonly Settings settings;
        readonly Speech speech;
        readonly Action onChange;
        readonly ComboBox cbDa, cbEn;
        readonly RadioButton rbDa, rbEn;
        readonly TrackBar tPitch, tExpr, tTreble, tPause, tVolume;
        readonly Label vPitch, vExpr, vTreble, vPause, vVolume;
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

            t.Controls.Add(Head("Voices"), 0, row); t.SetColumnSpan(t.GetControlFromPosition(0, row), 3); row++;
            foreach (VoiceInfo v in speech.Voices) { if (v.IsDanish) daList.Add(v); else if (v.IsEnglish) enList.Add(v); }
            cbDa = Combo(daList); cbEn = Combo(enList);
            t.Controls.Add(Lbl("Danish voice"), 0, row); t.Controls.Add(cbDa, 1, row); t.Controls.Add(TestButton("da"), 2, row); row++;
            t.Controls.Add(Lbl("English voice"), 0, row); t.Controls.Add(cbEn, 1, row); t.Controls.Add(TestButton("en"), 2, row); row++;

            Label h2 = Head("Sound of the voice");
            t.Controls.Add(h2, 0, row); t.SetColumnSpan(h2, 3); row++;
            FlowLayoutPanel which = new FlowLayoutPanel(); which.AutoSize = true; which.Margin = new Padding(0, 0, 0, 6);
            rbDa = new RadioButton(); rbDa.Text = "Danish voice"; rbDa.AutoSize = true; rbDa.Checked = settings.Lang != "en";
            rbEn = new RadioButton(); rbEn.Text = "English voice"; rbEn.AutoSize = true; rbEn.Checked = settings.Lang == "en";
            which.Controls.Add(rbDa); which.Controls.Add(rbEn);
            t.Controls.Add(Lbl("Change the sound of:"), 0, row); t.Controls.Add(which, 1, row); t.SetColumnSpan(which, 2); row++;

            tPitch = Slider(-8, 8, 1); vPitch = Val();
            t.Controls.Add(Lbl("Pitch (lower - higher)"), 0, row); t.Controls.Add(tPitch, 1, row); t.Controls.Add(vPitch, 2, row); row++;
            tExpr = Slider(0, 100, 5); vExpr = Val();
            t.Controls.Add(Lbl("Expression (flat - lively)"), 0, row); t.Controls.Add(tExpr, 1, row); t.Controls.Add(vExpr, 2, row); row++;
            tTreble = Slider(-10, 10, 1); vTreble = Val();
            t.Controls.Add(Lbl("Treble (soft - bright)"), 0, row); t.Controls.Add(tTreble, 1, row); t.Controls.Add(vTreble, 2, row); row++;

            Label h3 = Head("For all voices");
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

        Label Head(string text)
        {
            Label l = new Label(); l.Text = text; l.AutoSize = true; l.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(120, 190, 255); l.Margin = new Padding(3, 12, 3, 6);
            return l;
        }
        static Label Lbl(string text) { Label l = new Label(); l.Text = text; l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Margin = new Padding(3, 10, 16, 10); return l; }
        static Label Val() { Label l = new Label(); l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Font = new Font("Segoe UI", 11f, FontStyle.Bold); return l; }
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

    enum Glyph { None, Play, Pause, Stop, Picture, Update }

    /// Custom-drawn button: big clear icons, never takes keyboard focus.
    class FlatButton : Control
    {
        public Glyph Glyph;
        Color glyphColor = Color.FromArgb(27, 155, 230);
        public Color GlyphColor { get { return glyphColor; } set { if (glyphColor != value) { glyphColor = value; Invalidate(); } } }
        public Color HoverColor = Color.FromArgb(62, 64, 82);
        public Color DownColor = Color.FromArgb(82, 86, 110);
        bool hover, down;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
            ForeColor = Color.White;
            BackColor = Color.FromArgb(44, 46, 60);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        public void SetGlyph(Glyph g) { if (Glyph != g) { Glyph = g; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color bg = down ? DownColor : hover ? HoverColor : BackColor;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            int r = Math.Max(4, Math.Min(Width, Height) / 6);
            using (System.Drawing.Drawing2D.GraphicsPath path = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), r))
            using (SolidBrush b = new SolidBrush(bg))
                g.FillPath(b, path);

            float size = Math.Min(Width, Height) * 0.62f;
            float cx = Width / 2f, cy = Height / 2f;
            if (Glyph == Glyph.Play)
            {
                // green "play" triangle
                PointF[] tri = { new PointF(cx - size * 0.38f, cy - size * 0.5f), new PointF(cx - size * 0.38f, cy + size * 0.5f), new PointF(cx + size * 0.52f, cy) };
                using (SolidBrush b = new SolidBrush(Enabled ? Color.FromArgb(141, 198, 63) : Color.Gray)) g.FillPolygon(b, tri);
                using (Pen pen = new Pen(Color.FromArgb(141, 198, 63), size * 0.08f)) { pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round; g.DrawPolygon(pen, tri); }
            }
            else if (Glyph == Glyph.Pause)
            {
                float w = size * 0.3f, h = size * 0.95f, gap = size * 0.16f;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(226, 35, 26)))
                {
                    using (System.Drawing.Drawing2D.GraphicsPath p1 = Rounded(new RectangleF(cx - gap / 2 - w, cy - h / 2, w, h), w * 0.18f)) g.FillPath(b, p1);
                    using (System.Drawing.Drawing2D.GraphicsPath p2 = Rounded(new RectangleF(cx + gap / 2, cy - h / 2, w, h), w * 0.18f)) g.FillPath(b, p2);
                }
            }
            else if (Glyph == Glyph.Stop)
            {
                float w = size * 0.72f;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(226, 35, 26)))
                using (System.Drawing.Drawing2D.GraphicsPath p1 = Rounded(new RectangleF(cx - w / 2, cy - w / 2, w, w), w * 0.12f)) g.FillPath(b, p1);
            }
            else if (Glyph == Glyph.Update)
            {
                // round "refresh" arrow
                float rr = size * 0.38f;
                using (Pen pen = new Pen(glyphColor, Math.Max(2f, size * 0.12f)))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawArc(pen, cx - rr, cy - rr, rr * 2, rr * 2, -60, 290);
                }
                double a = -60 * Math.PI / 180;                 // where the arc starts: put the arrow head there
                float ex = cx + (float)(rr * Math.Cos(a)), ey = cy + (float)(rr * Math.Sin(a));
                float hs = size * 0.22f;
                PointF[] head = { new PointF(ex + hs * 0.9f, ey - hs * 0.1f), new PointF(ex - hs * 0.35f, ey - hs * 0.75f), new PointF(ex - hs * 0.1f, ey + hs * 0.55f) };
                using (SolidBrush b = new SolidBrush(glyphColor)) g.FillPolygon(b, head);
            }
            else if (Glyph == Glyph.Picture)
            {
                // corner brackets (a box being drawn) with a "T" for text inside
                float w = size * 0.95f, x0 = cx - w / 2, y0 = cy - w / 2, c = w * 0.3f;
                using (Pen pen = new Pen(Color.FromArgb(27, 155, 230), Math.Max(2f, size * 0.1f)))
                {
                    pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLines(pen, new PointF[] { new PointF(x0, y0 + c), new PointF(x0, y0), new PointF(x0 + c, y0) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + w - c, y0), new PointF(x0 + w, y0), new PointF(x0 + w, y0 + c) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + w, y0 + w - c), new PointF(x0 + w, y0 + w), new PointF(x0 + w - c, y0 + w) });
                    g.DrawLines(pen, new PointF[] { new PointF(x0 + c, y0 + w), new PointF(x0, y0 + w), new PointF(x0, y0 + w - c) });
                }
                using (Pen pen = new Pen(Color.White, Math.Max(2f, size * 0.11f)))
                {
                    pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawLine(pen, cx - w * 0.24f, cy - w * 0.22f, cx + w * 0.24f, cy - w * 0.22f);
                    g.DrawLine(pen, cx, cy - w * 0.22f, cx, cy + w * 0.26f);
                }
            }
            if (!string.IsNullOrEmpty(Text))
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }

        public static System.Drawing.Drawing2D.GraphicsPath Rounded(RectangleF r, float rad)
        {
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
            float d = Math.Max(1f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// Speed slider: drag the blue knob, click anywhere on the line, or use the mouse wheel.
    class SpeedSlider : Control
    {
        int min = 80, max = 1000, val = 200;
        bool vertical, dragging, hover;
        public event EventHandler ValueChanged;
        static readonly Color Blue = Color.FromArgb(27, 155, 230);

        public SpeedSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        public int Minimum { get { return min; } set { min = value; Invalidate(); } }
        public int Maximum { get { return max; } set { max = value; Invalidate(); } }
        public bool Vertical { get { return vertical; } set { vertical = value; Invalidate(); } }
        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(min, Math.Min(max, value));
                if (v == val) return;
                val = v; Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        int Knob { get { return (int)(Math.Min(vertical ? Width : Height, 40) * 0.62); } }
        float Start { get { return Knob / 2f + 2; } }
        float Length { get { return (vertical ? Height : Width) - Knob - 4; } }

        float Pos(int v)
        {
            float t = (v - min) / (float)(max - min);
            return vertical ? Start + (1 - t) * Length : Start + t * Length;   // vertical: faster is up
        }

        int ValueAt(Point p)
        {
            float t = ((vertical ? p.Y : p.X) - Start) / Math.Max(1f, Length);
            if (vertical) t = 1 - t;
            t = Math.Max(0, Math.Min(1, t));
            int v = (int)Math.Round((min + t * (max - min)) / 10.0) * 10;
            return v;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; Capture = true; Value = ValueAt(e.Location); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Value = ValueAt(e.Location); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value = val + (e.Delta > 0 ? 10 : -10); base.OnMouseWheel(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            float th = Math.Max(6, Knob / 3.2f);   // track thickness
            float pos = Pos(val);
            float c = (vertical ? Width : Height) / 2f;
            RectangleF track = vertical ? new RectangleF(c - th / 2, Start, th, Length) : new RectangleF(Start, c - th / 2, Length, th);
            RectangleF fill = vertical ? new RectangleF(c - th / 2, pos, th, Start + Length - pos) : new RectangleF(Start, c - th / 2, pos - Start, th);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(78, 80, 98)))
            using (System.Drawing.Drawing2D.GraphicsPath p = FlatButton.Rounded(track, th / 2)) g.FillPath(b, p);
            if ((vertical ? fill.Height : fill.Width) > 1)
                using (SolidBrush b = new SolidBrush(Blue))
                using (System.Drawing.Drawing2D.GraphicsPath p = FlatButton.Rounded(fill, th / 2)) g.FillPath(b, p);

            // knob: blue circle with two white arrows (slower / faster)
            float k = Knob * (hover || dragging ? 1.08f : 1f);
            float kx = vertical ? c : pos, ky = vertical ? pos : c;
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(sh, kx - k / 2 + 1, ky - k / 2 + 2, k, k);
            using (SolidBrush b = new SolidBrush(Blue)) g.FillEllipse(b, kx - k / 2, ky - k / 2, k, k);
            using (Pen ring = new Pen(Color.White, Math.Max(1.5f, k / 14))) g.DrawEllipse(ring, kx - k / 2, ky - k / 2, k, k);
            float a = k * 0.17f, off = k * 0.2f;
            using (SolidBrush w = new SolidBrush(Color.White))
            {
                if (!vertical)
                {
                    g.FillPolygon(w, new PointF[] { new PointF(kx - off - a, ky), new PointF(kx - off + a * 0.3f, ky - a * 1.1f), new PointF(kx - off + a * 0.3f, ky + a * 1.1f) });
                    g.FillPolygon(w, new PointF[] { new PointF(kx + off + a, ky), new PointF(kx + off - a * 0.3f, ky - a * 1.1f), new PointF(kx + off - a * 0.3f, ky + a * 1.1f) });
                }
                else
                {
                    g.FillPolygon(w, new PointF[] { new PointF(kx, ky - off - a), new PointF(kx - a * 1.1f, ky - off + a * 0.3f), new PointF(kx + a * 1.1f, ky - off + a * 0.3f) });
                    g.FillPolygon(w, new PointF[] { new PointF(kx, ky + off + a), new PointF(kx - a * 1.1f, ky + off - a * 0.3f), new PointF(kx + a * 1.1f, ky + off - a * 0.3f) });
                }
            }
        }
    }

    class MainForm : Form
    {
        const int MOD_NOREPEAT = 0x4000;
        const int WM_HOTKEY = 0x312, WM_MOUSEACTIVATE = 0x21, WM_DISPLAYCHANGE = 0x7E, WM_WINDOWPOSCHANGED = 0x47;

        readonly Settings settings;
        readonly Speech speech;
        readonly float S;
        int appBarMsg;
        bool appBarRegistered, docking;
        volatile int wpm;

        FlowLayoutPanel flow;
        Label grip, lblWpm;
        FlatButton btnPlay, btnStop, btnPic, btnEn, btnDa, btnAuto, btnUpd, btnMenu;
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
        static readonly Color ReadColor = Color.FromArgb(38, 132, 64);
        static readonly Color StopColor = Color.FromArgb(150, 44, 44);
        static readonly Color ActiveLang = Color.FromArgb(40, 110, 200);

        public MainForm()
        {
            settings = Settings.Load();
            wpm = settings.Wpm;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;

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
            speech.OnError = delegate (string msg) { try { BeginInvoke((Action)delegate { Flash("Error"); MessageBox.Show(this, "Could not read the text:\n\n" + msg, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning); }); } catch { } };
            speech.Player.Volume = settings.Volume;

            BuildControls();
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 120;
            tick.Tick += delegate { UpdateState(); };
            tick.Start();
            StartUpdateTimer();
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
            grip.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            grip.Cursor = Cursors.SizeAll;
            grip.MouseDown += GripDown;
            grip.MouseMove += GripMove;
            grip.MouseUp += GripUp;
            tips.SetToolTip(grip, "Drag to move the bar. Drop it at a screen edge to dock it there.");
            flow.Controls.Add(grip);

            // the big read button (turns into pause while reading)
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
            lblWpm.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            tips.SetToolTip(lblWpm, "Reading speed in words per minute (80 - 1000)");
            lblWpm.MouseWheel += delegate (object s, MouseEventArgs e) { ChangeWpm(e.Delta > 0 ? 10 : -10); };
            flow.Controls.Add(lblWpm);

            btnEn = MakeButton("EN", 11f, delegate { SetLang("en"); }, "Read in English");
            btnDa = MakeButton("DA", 11f, delegate { SetLang("da"); }, "Læs på dansk");
            btnAuto = MakeButton("AUTO", 9f, delegate { SetLang("auto"); }, "Automatic: Danish words in the Danish voice, English words in the English voice");
            btnUpd = MakeButton("", 10f, delegate { CheckForUpdate(true); }, "Check for updates now (version " + App.Version + ")");
            btnUpd.Glyph = Glyph.Update;
            btnMenu = MakeButton("⚙", 13f, delegate { ShowMenu(); }, "Settings: voices, position, keys, exit");
            lblVer = new Label();
            lblVer.Text = "v" + App.Version;
            lblVer.ForeColor = Color.FromArgb(140, 142, 160);
            lblVer.Font = new Font("Segoe UI", 8f);
            lblVer.TextAlign = ContentAlignment.MiddleCenter;
            tips.SetToolTip(lblVer, "ReadBar version " + App.Version);
            lblVer.MouseUp += delegate (object s2, MouseEventArgs e2) { ShowMenu(); };
            flow.Controls.Add(lblVer);
            btnMenu.Font = new Font("Segoe UI Symbol", 13f, FontStyle.Regular);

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
            foreach (Control c in flow.Controls) c.Margin = new Padding(m);
            slider.Vertical = vert;
            if (vert)
            {
                int W = Px(62);
                grip.Size = new Size(W, Px(20)); grip.Text = "⋮⋮⋮";
                btnPlay.Size = new Size(W, Px(62));
                btnStop.Size = new Size(W, Px(40));
                btnPic.Size = new Size(W, Px(44));
                slider.Size = new Size(W, Px(230));
                lblWpm.Size = new Size(W, Px(40));
                btnEn.Size = new Size(W, Px(34));
                btnDa.Size = new Size(W, Px(34));
                btnAuto.Size = new Size(W, Px(34));
                btnMenu.Size = new Size(W, Px(34));
                btnUpd.Size = new Size(W, Px(34));
                lblVer.Size = new Size(W, Px(18));
            }
            else
            {
                int H = Px(44);
                grip.Size = new Size(Px(18), H); grip.Text = "⋮";
                btnPlay.Size = new Size(Px(56), H);
                btnStop.Size = new Size(Px(40), H);
                btnPic.Size = new Size(Px(44), H);
                slider.Size = new Size(Px(240), H);
                lblWpm.Size = new Size(Px(78), H);
                btnEn.Size = new Size(Px(40), H);
                btnDa.Size = new Size(Px(40), H);
                btnAuto.Size = new Size(Px(54), H);
                btnMenu.Size = new Size(Px(40), H);
                btnUpd.Size = new Size(Px(40), H);
                lblVer.Size = new Size(Px(46), H);
            }
            Control[] order = { grip, btnPlay, btnStop, btnPic, slider, lblWpm, btnEn, btnDa, btnAuto, btnUpd, btnMenu, lblVer };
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
            if (settings != null) RegisterAllKeys();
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
            if (m.Msg == WM_HOTKEY) { OnHotkeyId(m.WParam.ToInt32()); return; }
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
            RemoveAppBar();
            UnregisterAllKeys();
            settings.Wpm = wpm;
            settings.Save();
            base.OnFormClosing(e);
        }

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
            }
        }

        void OnHotkey()
        {
            if (speech.Busy) { speech.Stop(); UpdateState(); }
            else ReadSelection(true);
        }

        void ToggleHidden()
        {
            if (!hiddenByUser) { hiddenByUser = true; RemoveAppBar(); Hide(); }
            else { hiddenByUser = false; Show(); DockTo(settings.Edge); }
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
                if (d != null && e != null && LangDetect.Available) { speech.Start(text, d.Id, e.Id); return; }
                if (!LangDetect.Available) Log.Write("AUTO: lang\\lang.tsv is missing, reading in one language.");
            }
            speech.Start(text, v.Id);
        }

        async void ReadSelection(bool fromHotkey)
        {
            if (busyGrabbing) return;
            busyGrabbing = true;
            try
            {
                VoiceInfo v = CurrentVoice();
                if (v == null) { NoVoice(); return; }
                string text = await GetSelectedText(fromHotkey);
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
            if (false && MessageBox.Show("No " + lang + " voice is installed on this PC.\n\nOpen Windows speech settings now? There, choose \"Add voices\" and pick " +
                (settings.Lang == "da" ? "Dansk (Danish)" : "English") + ". Then restart ReadBar.",
                "ReadBar", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                try { Process.Start("ms-settings:speech"); } catch { }
            }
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
                if (!owned) return;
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
