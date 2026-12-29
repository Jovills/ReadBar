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
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion(ReadBar.App.Version)]

namespace ReadBar
{
    static class App
    {
        /// The version shown on the bar. tools/make_manifest.py copies it into update.txt.
        public const string Version = "2.0.0";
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

        [StructLayout(LayoutKind.Sequential)]
        public struct MMTIME { public uint wType; public uint u; public uint pad; }
        [DllImport("winmm.dll")]
        public static extern int waveOutGetPosition(IntPtr h, ref MMTIME t, int size);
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
        // reading window (follow along)
        public bool ShowReader = true, HighlightWord = true, HighlightSentence = true;
        public int ReaderFontSize = 22;
        public string ReaderFont = "Segoe UI", ReaderTheme = "cream";
        public int ReaderX = -1, ReaderY = -1, ReaderW = 720, ReaderH = 420;
        // other features
        public bool NavButtons = true;       // back / forward buttons on the bar
        public int TypingMode = 0;           // 0 off, 1 letters, 2 words, 3 sentences, 4 words and sentences
        public bool ReadOnCopy = false;
        public bool UseLexicon = true;
        public int BarSize = 100;            // percent
        public string AudioFolder = "";
        public Dictionary<string, int[]> Keys = new Dictionary<string, int[]>();   // action id -> {mods, vk}
        public int Layout = 0;

        static string FilePath { get { return Path.Combine(Log.Dir, "settings.txt"); } }
        static string B(bool b) { return b ? "1" : "0"; }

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
                        case "showReader": s.ShowReader = v != "0"; break;
                        case "highlightWord": s.HighlightWord = v != "0"; break;
                        case "highlightSentence": s.HighlightSentence = v != "0"; break;
                        case "readerFontSize": if (int.TryParse(v, out n)) s.ReaderFontSize = Math.Max(12, Math.Min(60, n)); break;
                        case "readerFont": if (v.Length > 0) s.ReaderFont = v; break;
                        case "readerTheme": if (v.Length > 0) s.ReaderTheme = v; break;
                        case "readerX": if (int.TryParse(v, out n)) s.ReaderX = n; break;
                        case "readerY": if (int.TryParse(v, out n)) s.ReaderY = n; break;
                        case "readerW": if (int.TryParse(v, out n)) s.ReaderW = Math.Max(300, n); break;
                        case "readerH": if (int.TryParse(v, out n)) s.ReaderH = Math.Max(200, n); break;
                        case "navButtons": s.NavButtons = v != "0"; break;
                        case "typingMode": if (int.TryParse(v, out n)) s.TypingMode = Math.Max(0, Math.Min(4, n)); break;
                        case "readOnCopy": s.ReadOnCopy = v != "0"; break;
                        case "useLexicon": s.UseLexicon = v != "0"; break;
                        case "barSize": if (int.TryParse(v, out n)) s.BarSize = Math.Max(60, Math.Min(200, n)); break;
                        case "audioFolder": s.AudioFolder = v; break;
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
                    "hotkey=" + Hotkey, "volume=" + Volume, "cdordKeys=" + (CdordKeys ? 1 : 0), "layout=" + Layout, "autoUpdate=" + (AutoUpdate ? 1 : 0),
                    "showReader=" + B(ShowReader), "highlightWord=" + B(HighlightWord), "highlightSentence=" + B(HighlightSentence),
                    "readerFontSize=" + ReaderFontSize, "readerFont=" + ReaderFont, "readerTheme=" + ReaderTheme,
                    "readerX=" + ReaderX, "readerY=" + ReaderY, "readerW=" + ReaderW, "readerH=" + ReaderH,
                    "navButtons=" + B(NavButtons), "typingMode=" + TypingMode, "readOnCopy=" + B(ReadOnCopy),
                    "useLexicon=" + B(UseLexicon), "barSize=" + BarSize, "audioFolder=" + AudioFolder });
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

        // what was queued, in order, so we can tell which piece of text is playing right now
        class Mark { public long Start; public int Length; public object Tag; }
        readonly List<Mark> marks = new List<Mark>();
        long queuedSamples;

        long PlayedSamples()
        {
            if (h == IntPtr.Zero) return 0;
            Native.MMTIME t = new Native.MMTIME();
            t.wType = 2;   // TIME_SAMPLES
            if (Native.waveOutGetPosition(h, ref t, Marshal.SizeOf(typeof(Native.MMTIME))) != 0) return 0;
            if (t.wType == 4) return t.u / 2;   // TIME_BYTES
            return t.u;
        }

        /// The tag of the piece playing now and how many samples into it we are.
        public bool Current(out object tag, out int offset, out int length)
        {
            lock (lk)
            {
                tag = null; offset = 0; length = 0;
                if (marks.Count == 0) return false;
                long pos = PlayedSamples();
                for (int i = 0; i < marks.Count; i++)
                {
                    Mark m = marks[i];
                    if (pos < m.Start + m.Length || i == marks.Count - 1)
                    {
                        tag = m.Tag; length = m.Length;
                        offset = (int)Math.Max(0, Math.Min(m.Length, pos - m.Start));
                        // forget pieces that finished long ago
                        if (i > 20) marks.RemoveRange(0, i - 20);
                        return true;
                    }
                }
                return false;
            }
        }

        public int Volume { set { lock (lk) volume = value; } }

        public void Reset(int newGen)
        {
            lock (lk)
            {
                gen = newGen;
                paused = false;
                marks.Clear();
                queuedSamples = 0;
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

        public void Enqueue(short[] pcm, int g) { Enqueue(pcm, g, null); }

        public void Enqueue(short[] pcm, int g, object tag)
        {
            if (pcm == null || pcm.Length == 0) return;
            lock (lk)
            {
                if (g != gen) return;
                Mark mk = new Mark(); mk.Start = queuedSamples; mk.Length = pcm.Length; mk.Tag = tag;
                marks.Add(mk);
                queuedSamples += pcm.Length;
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

        public Session Current;                              // the text being read (reading window, back/forward)
        public Func<string, string, string> ApplyLexicon;    // (text, "da"/"en") -> text with your pronunciations

        public Session MakeSession(string raw, string voiceId, string enVoiceId)
        {
            Session s = new Session();
            s.Text = TextSplit.Clean(raw);
            s.Chunks = TextSplit.Chunks(s.Text);
            s.Voice = voiceId; s.EnVoice = enVoiceId;
            return s;
        }

        public void Start(string text, string voiceId) { Start(text, voiceId, null); }

        /// enVoiceId != null: automatic language - voiceId is the Danish voice, enVoiceId the English one.
        public void Start(string text, string voiceId, string enVoiceId)
        {
            Session s = MakeSession(text, voiceId, enVoiceId);
            Current = s;
            StartAt(s, 0, -1);
        }

        /// Short speech that does not replace the text in the reading window (used when typing).
        public void Say(string text, string voiceId, string enVoiceId)
        {
            StartAt(MakeSession(text, voiceId, enVoiceId), 0, -1);
        }

        /// Reads a session from a sentence (and optionally from a character inside it).
        public void StartAt(Session s, int chunk, int fromChar)
        {
            int g = Interlocked.Increment(ref gen);
            Player.Reset(g);
            if (s == null || s.Chunks.Count == 0 || chunk >= s.Chunks.Count) return;
            producing = g;
            queue.Add(delegate
            {
                try
                {
                    Produce(s, chunk, fromChar, delegate (short[] pcm, PieceInfo info)
                    {
                        // keep only a few seconds of audio ready, so speed changes apply quickly
                        while (gen == g && Player.QueuedSeconds > 3.0) Thread.Sleep(40);
                        if (gen != g) return false;
                        Player.Enqueue(pcm, g, info);
                        return true;
                    }, delegate { return gen != g; }, null);
                }
                finally
                {
                    if (producing == g) producing = 0;
                }
            });
        }

        delegate bool PieceSink(short[] pcm, PieceInfo info);

        /// Makes the audio for a session, sentence by sentence, and hands each piece to the sink.
        void Produce(Session s, int startChunk, int fromChar, PieceSink sink, Func<bool> cancelled, Action<int> progress)
        {
            for (int ci = Math.Max(0, startChunk); ci < s.Chunks.Count; ci++)
            {
                if (cancelled()) return;
                ReadChunk c = s.Chunks[ci];
                int a = c.Start, b = c.End;
                string tts = c.Tts;
                if (ci == startChunk && fromChar > c.Start && fromChar < c.End)
                {
                    a = fromChar;
                    tts = s.Text.Substring(a, b - a);
                    if (c.Tts.EndsWith(".") && !tts.TrimEnd().EndsWith(".")) tts += ".";
                }

                List<KeyValuePair<string, string>> parts;
                if (s.EnVoice == null) { parts = new List<KeyValuePair<string, string>>(); parts.Add(new KeyValuePair<string, string>("", tts)); }
                else
                {
                    try { parts = LangDetect.Segment(tts, "da"); }
                    catch (Exception ex) { Log.Write("Language detection: " + ex.Message); parts = new List<KeyValuePair<string, string>>(); parts.Add(new KeyValuePair<string, string>("da", tts)); }
                }

                int cursor = a;
                for (int pi = 0; pi < parts.Count; pi++)
                {
                    string vid = parts[pi].Key == "en" && s.EnVoice != null ? s.EnVoice : s.Voice;
                    string piece = parts[pi].Value.Trim();
                    if (piece.Length == 0) continue;
                    bool last = pi == parts.Count - 1;

                    // where this piece is in the shown text
                    int ra = cursor, rb = b;
                    if (parts.Count > 1)
                    {
                        string find = piece;
                        int at = s.Text.IndexOf(find, cursor, b - cursor, StringComparison.Ordinal);
                        if (at < 0 && find.EndsWith(".")) { find = find.TrimEnd('.'); at = find.Length > 0 ? s.Text.IndexOf(find, cursor, b - cursor, StringComparison.Ordinal) : -1; }
                        if (at >= 0) { ra = at; rb = last ? b : at + find.Length; }
                        else if (!last) rb = cursor;   // not found: highlight nothing for this piece
                    }
                    cursor = Math.Max(cursor, rb);

                    VoiceInfo vinfo = FindVoice(vid);
                    string lang = vinfo != null ? vinfo.Lang : "da";
                    string say = ApplyLexicon != null ? ApplyLexicon(piece, lang) : piece;

                    int wpm = GetWpm != null ? GetWpm() : 200;
                    int rate; double stretch;
                    Plan(vid, wpm, out rate, out stretch);
                    if (cancelled()) return;
                    short[] pcm = Synthesize(vid, say, rate);
                    // inside a sentence the voices hand over with only a short gap
                    int pauseMs = GetPauseMs != null ? GetPauseMs() : 220;
                    pcm = Audio.TrimSilence(pcm, WavePlayer.SampleRate, last ? 15 : 5, last ? (int)(pauseMs * stretch) : 60);
                    float[] tune = GetTune != null ? GetTune(vid) : new float[] { 0, 58, 0 };
                    pcm = Audio.PitchAndSpeed(pcm, stretch, tune[0], WavePlayer.SampleRate);
                    pcm = Audio.Treble(pcm, tune[2], WavePlayer.SampleRate);
                    if (cancelled()) return;
                    if (!sink(pcm, MakeInfo(s, ci, ra, rb, pcm))) return;
                }
                if (progress != null) progress(ci);
            }
        }

        static readonly Regex WordRx = new Regex(@"\S+", RegexOptions.Compiled);

        /// Works out roughly when each word is spoken: longer words take longer, punctuation adds a pause.
        public static PieceInfo MakeInfo(Session s, int chunk, int ra, int rb, short[] pcm)
        {
            PieceInfo info = new PieceInfo();
            info.S = s; info.Chunk = chunk;
            List<int> ws = new List<int>(), we = new List<int>();
            List<double> w = new List<double>(), gap = new List<double>();
            if (rb > ra)
                foreach (Match m in WordRx.Matches(s.Text.Substring(ra, rb - ra)))
                {
                    string word = m.Value;
                    int letters = 0;
                    foreach (char ch in word) if (char.IsLetterOrDigit(ch)) letters++;
                    ws.Add(ra + m.Index); we.Add(ra + m.Index + m.Length);
                    w.Add(Math.Max(1, letters) + 1.0);
                    char lastc = word[word.Length - 1];
                    gap.Add(".!?".IndexOf(lastc) >= 0 ? 4.0 : ",;:".IndexOf(lastc) >= 0 ? 2.5 : 0.6);
                }
            int n = ws.Count;
            info.WordStart = ws.ToArray(); info.WordEnd = we.ToArray();
            info.WordFrom = new double[n]; info.WordTo = new double[n];
            double total = 0;
            for (int i = 0; i < n; i++) total += w[i] + (i < n - 1 ? gap[i] : 0);
            double cum = 0;
            for (int i = 0; i < n; i++)
            {
                info.WordFrom[i] = total > 0 ? cum / total : 0;
                cum += w[i];
                info.WordTo[i] = total > 0 ? cum / total : 1;
                if (i < n - 1) cum += gap[i];
            }
            int from, to;
            Audio.SpeechBounds(pcm, out from, out to);
            info.SpeechFrom = from; info.SpeechTo = to;
            return info;
        }

        /// The piece playing now, the word being spoken (index into WordStart), and the sentence.
        public PieceInfo Playing(out int word)
        {
            word = -1;
            object tag; int off, len;
            if (!Player.Current(out tag, out off, out len)) return null;
            PieceInfo info = tag as PieceInfo;
            if (info == null) return null;
            int span = Math.Max(1, info.SpeechTo - info.SpeechFrom);
            double t = (off - info.SpeechFrom) / (double)span;
            for (int i = 0; i < info.WordFrom.Length; i++)
            {
                if (t < info.WordTo[i] || i == info.WordFrom.Length - 1) { word = t < -0.05 ? -1 : i; break; }
            }
            return info;
        }

        /// Writes the text as a WAV sound file instead of playing it.
        public void RenderToFile(string text, string voiceId, string enVoiceId, string path, Action<int, int> progress, Func<bool> cancelled, Action<Exception> done)
        {
            Stop();
            Session s = MakeSession(text, voiceId, enVoiceId);
            queue.Add(delegate
            {
                Exception err = null;
                string tmp = path + ".part";
                try
                {
                    using (FileStream fs = File.Create(tmp))
                    using (BinaryWriter bw = new BinaryWriter(fs))
                    {
                        WavHeader(bw, 0);
                        long samples = 0;
                        Produce(s, 0, -1, delegate (short[] pcm, PieceInfo info)
                        {
                            byte[] bytes = new byte[pcm.Length * 2];
                            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
                            bw.Write(bytes);
                            samples += pcm.Length;
                            return !cancelled();
                        }, cancelled, delegate (int ci) { if (progress != null) progress(ci + 1, s.Chunks.Count); });
                        bw.Seek(0, SeekOrigin.Begin);
                        WavHeader(bw, samples);
                    }
                    if (cancelled()) { File.Delete(tmp); }
                    else
                    {
                        if (File.Exists(path)) File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                catch (Exception ex)
                {
                    err = ex;
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                if (done != null) done(err);
            });
        }

        static void WavHeader(BinaryWriter w, long samples)
        {
            int sr = WavePlayer.SampleRate;
            long data = samples * 2;
            w.Write(new char[] { 'R', 'I', 'F', 'F' }); w.Write((int)(36 + data));
            w.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(sr); w.Write(sr * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new char[] { 'd', 'a', 't', 'a' }); w.Write((int)data);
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

        /// Finds where speech starts and ends (in samples).
        public static void SpeechBounds(short[] x, out int from, out int to)
        {
            const int thr = 600;
            from = 0; to = x.Length;
            int i = 0;
            while (i < x.Length && Math.Abs((int)x[i]) < thr) i++;
            if (i < x.Length) from = i;
            int j = x.Length - 1;
            while (j > from && Math.Abs((int)x[j]) < thr) j--;
            to = Math.Max(from + 1, j + 1);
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
    /// One sentence (or part of a long one) to read, with its place in the text.
    class ReadChunk
    {
        public int Start, Length;   // position in Session.Text
        public string Tts;          // what is sent to the voice (may differ a little from the text shown)
        public int End { get { return Start + Length; } }
    }

    /// The text being read: shown in the reading window, used for back / forward / repeat.
    class Session
    {
        public string Text;
        public List<ReadChunk> Chunks;
        public string Voice, EnVoice;   // EnVoice != null: AUTO language
        public int ChunkAt(int charIndex)
        {
            for (int i = 0; i < Chunks.Count; i++) if (charIndex < Chunks[i].End) return i;
            return Chunks.Count - 1;
        }
    }

    /// A piece of audio that has been queued, and the words it contains (for highlighting).
    class PieceInfo
    {
        public Session S;
        public int Chunk;
        public int[] WordStart, WordEnd;   // positions in S.Text
        public double[] WordFrom, WordTo;  // 0..1 of the spoken part
        public int SpeechFrom, SpeechTo;   // samples where speech starts / ends in the piece
    }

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

        static readonly Regex SentenceEnd = new Regex(@"[.!?:;]+[""”’)\]]*(?=\s)", RegexOptions.Compiled);

        /// Splits clean text (from Clean) into sentences. Each chunk knows where it is in the text,
        /// so the reading window can highlight it and you can jump back and forward.
        public static List<ReadChunk> Chunks(string clean)
        {
            List<ReadChunk> list = new List<ReadChunk>();
            int p = 0;
            while (p < clean.Length)
            {
                int nl = clean.IndexOf('\n', p);
                int pe = nl < 0 ? clean.Length : nl;
                AddParagraph(clean, p, pe, list);
                p = pe + 1;
            }
            return list;
        }

        static void AddParagraph(string text, int ps, int pe, List<ReadChunk> list)
        {
            while (ps < pe && char.IsWhiteSpace(text[ps])) ps++;
            while (pe > ps && char.IsWhiteSpace(text[pe - 1])) pe--;
            if (pe <= ps) return;
            string para = text.Substring(ps, pe - ps);
            List<int[]> ranges = new List<int[]>();
            int start = 0;
            foreach (Match m in SentenceEnd.Matches(para))
            {
                int end = m.Index + m.Length;
                if (end > start) ranges.Add(new int[] { start, end });
                start = end;
            }
            if (start < para.Length) ranges.Add(new int[] { start, para.Length });
            bool first = true;
            for (int i = 0; i < ranges.Count; i++)
            {
                int s0 = ranges[i][0], s1 = ranges[i][1];
                while (s0 < s1 && char.IsWhiteSpace(para[s0])) s0++;
                while (s1 > s0 && char.IsWhiteSpace(para[s1 - 1])) s1--;
                if (s1 <= s0) continue;
                // very long sentences are cut at a comma or space
                while (s1 - s0 > 260)
                {
                    int cut = para.LastIndexOfAny(new char[] { ',', ')', '–' }, s0 + 220, 220 - 80);
                    if (cut < 0) cut = para.LastIndexOf(' ', s0 + 220, 220 - 40);
                    if (cut < 0) cut = s0 + 220;
                    Add(text, ps + s0, ps + cut + 1, first, false, list);
                    first = false;
                    s0 = cut + 1;
                    while (s0 < s1 && char.IsWhiteSpace(para[s0])) s0++;
                }
                if (s1 > s0) { Add(text, ps + s0, ps + s1, first, i == ranges.Count - 1, list); first = false; }
            }
        }

        static void Add(string text, int a, int b, bool paraStart, bool paraEnd, List<ReadChunk> list)
        {
            ReadChunk c = new ReadChunk();
            c.Start = a; c.Length = b - a;
            string tts = text.Substring(a, b - a);
            if (paraStart) tts = Regex.Replace(tts, @"^[•·*–-]\s*", "");            // list bullets are not read
            if (paraEnd && tts.Length > 0 && ".!?:;,".IndexOf(tts[tts.Length - 1]) < 0) tts += ".";   // headings: pause after
            c.Tts = tts;
            list.Add(c);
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
        public static readonly string[] Ids = { "read", "pause", "stop", "picture", "toggle", "back", "forward", "repeat", "save",
                                                "faster", "slower", "lang", "reader", "typing", "copyread", "hide" };
        public static readonly string[] Names = {
            "Read highlighted text",
            "Pause / continue",
            "Stop reading",
            "Read text in a picture (draw a box)",
            "Read / stop (one key does both)",
            "Back one sentence",
            "Forward one sentence",
            "Repeat the sentence",
            "Save highlighted text as a sound file",
            "Faster",
            "Slower",
            "Switch language (DA / EN / AUTO)",
            "Reading window on / off",
            "Read while typing on / off",
            "Read when I copy on / off",
            "Show / hide ReadBar" };
        static readonly int[][] Defaults = {
            new int[] { 0, 0x71 },                          // F2  read
            new int[] { 0, 0x72 },                          // F3  pause
            new int[] { 0, 0x73 },                          // F4  stop
            new int[] { 0, 0x76 },                          // F7  picture
            new int[] { MOD_CTRL | MOD_SHIFT, 0x20 },       // Ctrl+Shift+Space
            new int[] { 0, 0 },                             // back
            new int[] { 0, 0 },                             // forward
            new int[] { 0, 0x75 },                          // F6  repeat (like CD-ORD)
            new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 },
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

    // ------------------------------------------------------------------ Read while typing
    /// Keeps track of what you type and decides what to say: letters, words and/or sentences.
    class TypingBuffer
    {
        readonly StringBuilder word = new StringBuilder(), sentence = new StringBuilder();
        public int Mode;   // 1 letters (+ words), 2 words, 3 sentences, 4 words and sentences

        public void Reset() { word.Length = 0; sentence.Length = 0; }

        public void Backspace()
        {
            if (word.Length > 0) word.Length--;
            if (sentence.Length > 0) sentence.Length--;
        }

        /// Returns what to say for this character, or null.
        public string Char(char c, string lang)
        {
            if (char.IsLetterOrDigit(c) || ((c == '\'' || c == '-') && word.Length > 0))
            {
                word.Append(c); sentence.Append(c);
                return Mode == 1 ? LetterName(c, lang) : null;
            }
            sentence.Append(c);
            return Boundary(".!?".IndexOf(c) >= 0);
        }

        /// Enter: the sentence (and word) is finished.
        public string Enter() { string r = Boundary(true); sentence.Length = 0; return r; }

        string Boundary(bool end)
        {
            string w = word.ToString(); word.Length = 0;
            string sent = sentence.ToString().Trim();
            string say = null;
            if ((Mode == 1 || Mode == 2) && w.Length > 0) say = w;
            else if (Mode == 3 && end && sent.Length > 0) say = sent;
            else if (Mode == 4) say = end && sent.Length > 0 ? sent : (w.Length > 0 ? w : null);
            if (end) sentence.Length = 0;
            return say;
        }

        static readonly Dictionary<char, string> DaLetters = new Dictionary<char, string> {
            {'a',"a"},{'b',"be"},{'c',"se"},{'d',"de"},{'e',"e"},{'f',"æf"},{'g',"ge"},{'h',"hå"},{'i',"i"},{'j',"jåd"},
            {'k',"kå"},{'l',"æl"},{'m',"æm"},{'n',"æn"},{'o',"o"},{'p',"pe"},{'q',"ku"},{'r',"ær"},{'s',"æs"},{'t',"te"},
            {'u',"u"},{'v',"ve"},{'w',"dobbelt-ve"},{'x',"æks"},{'y',"y"},{'z',"sæt"},{'æ',"æ"},{'ø',"ø"},{'å',"å"} };
        static readonly Dictionary<char, string> EnLetters = new Dictionary<char, string> {
            {'a',"ay"},{'b',"bee"},{'c',"see"},{'d',"dee"},{'e',"ee"},{'f',"eff"},{'g',"gee"},{'h',"aitch"},{'i',"eye"},{'j',"jay"},
            {'k',"kay"},{'l',"el"},{'m',"em"},{'n',"en"},{'o',"oh"},{'p',"pee"},{'q',"cue"},{'r',"ar"},{'s',"ess"},{'t',"tee"},
            {'u',"you"},{'v',"vee"},{'w',"double you"},{'x',"ex"},{'y',"why"},{'z',"zed"} };
        static readonly string[] DaDigits = { "nul", "en", "to", "tre", "fire", "fem", "seks", "syv", "otte", "ni" };
        static readonly string[] EnDigits = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };

        public static string LetterName(char c, string lang)
        {
            char l = char.ToLowerInvariant(c);
            if (char.IsDigit(c)) return (lang == "en" ? EnDigits : DaDigits)[c - '0'];
            string n;
            if (lang == "en" && EnLetters.TryGetValue(l, out n)) return n;
            if (DaLetters.TryGetValue(l, out n)) return n;
            return c.ToString();
        }
    }

    /// Watches the keyboard (only while "read while typing" is on) and turns key presses into characters.
    /// Nothing is saved or sent anywhere: the characters only go to the TypingBuffer.
    static class TypingHook
    {
        delegate IntPtr LowLevelProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct GUITHREADINFO { public int cbSize, flags; public IntPtr active, focus, capture, menuOwner, moveSize, caret; public Native.RECT rc; }
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buf, int size, uint flags, IntPtr hkl);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);

        static IntPtr hook = IntPtr.Zero;
        static LowLevelProc proc;          // kept so it isn't garbage collected
        public static Action<uint, uint, int> KeyDown;   // vk, scan, modifiers at the moment of the key press (called on the UI thread)
        public const int MShift = 1, MCtrl = 2, MAlt = 4, MWin = 8;
        static Control invoker;

        public static bool On { get { return hook != IntPtr.Zero; } }

        public static void Start(Control ui)
        {
            if (hook != IntPtr.Zero) return;
            invoker = ui;
            proc = Callback;
            hook = SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) Log.Write("Read while typing: could not watch the keyboard (" + Marshal.GetLastWin32Error() + ").");
        }

        public static void Stop()
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        static IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && (wParam.ToInt32() == 0x100 || wParam.ToInt32() == 0x104))
            {
                KBD k = (KBD)Marshal.PtrToStructure(lParam, typeof(KBD));
                if ((k.flags & 0x10) == 0 && KeyDown != null && invoker != null)   // skip keys sent by programs (like our own Ctrl+C)
                {
                    uint vk = k.vk, sc = k.scan;
                    int mods = ((Native.GetAsyncKeyState(0x10) & 0x8000) != 0 ? MShift : 0) | ((Native.GetAsyncKeyState(0x11) & 0x8000) != 0 ? MCtrl : 0) |
                               ((Native.GetAsyncKeyState(0x12) & 0x8000) != 0 ? MAlt : 0) |
                               (((Native.GetAsyncKeyState(0x5B) | Native.GetAsyncKeyState(0x5C)) & 0x8000) != 0 ? MWin : 0);
                    try { invoker.BeginInvoke(KeyDown, vk, sc, mods); } catch { }
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        /// The character a key makes in the program you are typing in ('\0' if none).
        public static string CharFor(uint vk, uint scan, int mods, out bool skip)
        {
            skip = false;
            IntPtr fg = GetForegroundWindow();
            uint pid;
            uint thread = GetWindowThreadProcessId(fg, out pid);
            if (pid == (uint)Process.GetCurrentProcess().Id) { skip = true; return null; }   // typing in ReadBar's own windows
            if (IsPasswordField(thread)) { skip = true; return null; }
            byte[] state = new byte[256];
            bool shift = (mods & MShift) != 0, ctrl = (mods & MCtrl) != 0, alt = (mods & MAlt) != 0;
            if (shift) state[0x10] = 0x80;
            if (ctrl) state[0x11] = 0x80;
            if (alt) state[0x12] = 0x80;
            if (ctrl && alt) { state[0xA2] = 0x80; state[0xA5] = 0x80; }   // AltGr (Danish @ £ $ € { [ ] })
            if ((GetKeyState(0x14) & 1) != 0) state[0x14] = 1;              // Caps Lock
            StringBuilder sb = new StringBuilder(8);
            int n = ToUnicodeEx(vk, scan, state, sb, sb.Capacity, 4 /*don't change the keyboard state*/, GetKeyboardLayout(thread));
            return n > 0 ? sb.ToString(0, n) : null;
        }

        /// Never read aloud what you type into a password box (works for normal Windows password boxes).
        static bool IsPasswordField(uint thread)
        {
            GUITHREADINFO gi = new GUITHREADINFO();
            gi.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (!GetGUIThreadInfo(thread, ref gi) || gi.focus == IntPtr.Zero) return false;
            StringBuilder cls = new StringBuilder(64);
            GetClassName(gi.focus, cls, 64);
            string c = cls.ToString().ToLowerInvariant();
            return c.Contains("edit") && (GetWindowLong(gi.focus, -16) & 0x20) != 0;   // ES_PASSWORD
        }
    }

    // ------------------------------------------------------------------ Pronunciation list
    /// Your own list of words and how they should be said, e.g. "CS2" -> "C S to".
    static class Lexicon
    {
        public class Entry { public string Write, Say, Lang; public Regex Rx; }
        static volatile List<Entry> entries = new List<Entry>();
        static string FilePath { get { return Path.Combine(Log.Dir, "pronunciation.txt"); } }

        public static List<Entry> Entries { get { return new List<Entry>(entries); } }

        public static void Load()
        {
            List<Entry> l = new List<Entry>();
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        if (line.Trim().Length == 0 || line.StartsWith("#")) continue;
                        string[] f = line.Split('\t');
                        if (f.Length >= 2 && f[0].Trim().Length > 0) l.Add(Make(f[0], f[1], f.Length >= 3 ? f[2] : "all"));
                    }
            }
            catch (Exception ex) { Log.Write("Pronunciation list: " + ex.Message); }
            Set(l);
        }

        public static Entry Make(string write, string say, string lang)
        {
            Entry e = new Entry();
            e.Write = write.Trim(); e.Say = say.Trim(); e.Lang = (lang ?? "all").Trim().ToLowerInvariant();
            if (e.Lang != "da" && e.Lang != "en") e.Lang = "all";
            e.Rx = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(e.Write) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return e;
        }

        static void Set(List<Entry> l)
        {
            l.Sort(delegate (Entry a, Entry b) { return b.Write.Length.CompareTo(a.Write.Length); });   // longest first
            entries = l;
        }

        public static void Save(List<Entry> l)
        {
            Set(new List<Entry>(l));
            try
            {
                Directory.CreateDirectory(Log.Dir);
                List<string> lines = new List<string>();
                lines.Add("# ReadBar pronunciation list: written<TAB>say it as<TAB>all/da/en");
                foreach (Entry e in l) lines.Add(e.Write.Replace("\t", " ") + "\t" + e.Say.Replace("\t", " ") + "\t" + e.Lang);
                File.WriteAllLines(FilePath, lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("Pronunciation list save: " + ex.Message); }
        }

        public static string Apply(string text, string lang)
        {
            List<Entry> l = entries;
            foreach (Entry e in l)
                if (e.Lang == "all" || e.Lang == lang) text = e.Rx.Replace(text, e.Say.Replace("$", "$$"));
            return text;
        }
    }

    /// Window for editing the pronunciation list.
    class PronunciationForm : Form
    {
        readonly DataGridView grid = new DataGridView();
        public Action<string, string> Test;   // (text, lang)

        public PronunciationForm()
        {
            Text = "ReadBar - how words are said";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(760, 520); MinimumSize = new Size(560, 360);
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;

            Label help = new Label();
            help.Text = "Write a word the way it is written, and how ReadBar should say it. For example: \"CS2\" → \"C S to\", or a name the voice says wrong.";
            help.Dock = DockStyle.Top; help.Height = 56; help.Padding = new Padding(12, 10, 12, 0);

            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Color.FromArgb(44, 46, 60);
            grid.BorderStyle = BorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(52, 54, 70);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            grid.DefaultCellStyle.BackColor = Color.FromArgb(44, 46, 60);
            grid.DefaultCellStyle.ForeColor = Color.White;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(40, 110, 200);
            grid.RowHeadersVisible = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.RowTemplate.Height = 34;
            grid.ColumnHeadersHeight = 34;
            grid.Columns.Add("write", "Written");
            grid.Columns.Add("say", "Say it as");
            DataGridViewComboBoxColumn lang = new DataGridViewComboBoxColumn();
            lang.Name = "lang"; lang.HeaderText = "Language";
            lang.Items.AddRange(new object[] { "Both", "Danish", "English" });
            lang.FlatStyle = FlatStyle.Flat;
            grid.Columns.Add(lang);
            grid.Columns[2].FillWeight = 50;
            foreach (Lexicon.Entry e in Lexicon.Entries)
                grid.Rows.Add(e.Write, e.Say, e.Lang == "da" ? "Danish" : e.Lang == "en" ? "English" : "Both");
            grid.DefaultValuesNeeded += delegate (object s, DataGridViewRowEventArgs e) { e.Row.Cells[2].Value = "Both"; };

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(10, 8, 10, 8); bottom.FlowDirection = FlowDirection.RightToLeft;
            Button save = B("Save", Color.FromArgb(38, 132, 64)); save.Click += delegate { SaveList(); DialogResult = DialogResult.OK; Close(); };
            Button cancel = B("Cancel", Color.FromArgb(52, 54, 70)); cancel.Click += delegate { Close(); };
            Button del = B("Delete row", Color.FromArgb(52, 54, 70));
            del.Click += delegate { foreach (DataGridViewRow r in grid.SelectedRows) if (!r.IsNewRow) grid.Rows.Remove(r); if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow && grid.SelectedRows.Count == 0) grid.Rows.Remove(grid.CurrentRow); };
            Button test = B("▶ Test", Color.FromArgb(38, 132, 64));
            test.Click += delegate
            {
                if (grid.CurrentRow == null || Test == null) return;
                object say = grid.CurrentRow.Cells[1].Value; object lg = grid.CurrentRow.Cells[2].Value;
                if (say != null) Test(say.ToString(), "" + lg == "English" ? "en" : "" + lg == "Danish" ? "da" : "");
            };
            bottom.Controls.Add(save); bottom.Controls.Add(cancel); bottom.Controls.Add(del); bottom.Controls.Add(test);

            Controls.Add(grid); Controls.Add(help); Controls.Add(bottom);
        }

        static Button B(string t, Color c)
        {
            Button b = new Button(); b.Text = t; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = c; b.ForeColor = Color.White; b.Size = new Size(130, 40); b.Margin = new Padding(6, 0, 0, 0);
            return b;
        }

        void SaveList()
        {
            grid.EndEdit();
            List<Lexicon.Entry> l = new List<Lexicon.Entry>();
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (r.IsNewRow) continue;
                string w = "" + r.Cells[0].Value, sy = "" + r.Cells[1].Value, lg = "" + r.Cells[2].Value;
                if (w.Trim().Length == 0) continue;
                l.Add(Lexicon.Make(w, sy, lg == "Danish" ? "da" : lg == "English" ? "en" : "all"));
            }
            Lexicon.Save(l);
        }
    }

    /// "Features" window: every extra feature can be switched on and off here (like CD-ORD's settings).
    class FeaturesForm : Form
    {
        readonly Settings st;
        readonly Action changed;
        public Action EditLexicon, SaveSound;
        readonly FlowLayoutPanel body = new FlowLayoutPanel();
        static readonly string[] FontNames = { "Segoe UI", "Verdana", "Arial", "Calibri", "Tahoma", "Comic Sans MS" };
        static readonly string[] ThemeIds = { "cream", "yellow", "white", "blue", "dark" };
        static readonly string[] ThemeNames = { "Cream", "Yellow", "White", "Light blue", "Dark" };
        static readonly int[] Sizes = { 80, 100, 125, 150 };
        static readonly string[] SizeNames = { "Small", "Normal", "Large", "Extra large" };

        public FeaturesForm(Settings st, Action changed)
        {
            this.st = st; this.changed = changed;
            Text = "ReadBar - features";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = false; MinimizeBox = false;
            TopMost = true;
            Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(680, Math.Min(860, Screen.PrimaryScreen.WorkingArea.Height - 40));

            body.Dock = DockStyle.Fill; body.FlowDirection = FlowDirection.TopDown; body.WrapContents = false;
            body.AutoScroll = true; body.Padding = new Padding(18, 8, 18, 8);

            Head("Follow along (reading window)");
            Check("Show the reading window when ReadBar reads", st.ShowReader, delegate (bool v) { st.ShowReader = v; });
            Check("Highlight the word being read", st.HighlightWord, delegate (bool v) { st.HighlightWord = v; });
            Check("Highlight the whole sentence", st.HighlightSentence, delegate (bool v) { st.HighlightSentence = v; });
            Row("Text size", Slider(12, 60, st.ReaderFontSize, delegate (int v) { st.ReaderFontSize = v; }, " pt"));
            Row("Font", Combo(FontNames, Array.IndexOf(FontNames, st.ReaderFont), delegate (int i) { st.ReaderFont = FontNames[i]; }));
            Row("Colours", Combo(ThemeNames, Array.IndexOf(ThemeIds, st.ReaderTheme), delegate (int i) { st.ReaderTheme = ThemeIds[i]; }));
            Note("Click any word in the reading window to read from there.");

            Head("The bar");
            Check("Show back and forward buttons on the bar", st.NavButtons, delegate (bool v) { st.NavButtons = v; });
            Row("Bar size", Combo(SizeNames, Array.IndexOf(Sizes, st.BarSize), delegate (int i) { st.BarSize = Sizes[i]; }));

            Head("Read while typing");
            string[] modes = { "Off", "Letters (and the word when it is finished)", "Words", "Sentences", "Words and sentences" };
            for (int i = 0; i < modes.Length; i++)
            {
                int mode = i;
                RadioButton rb = new RadioButton();
                rb.Text = modes[i]; rb.AutoSize = true; rb.Checked = st.TypingMode == i; rb.Margin = new Padding(14, 2, 3, 2);
                rb.CheckedChanged += delegate { if (rb.Checked) { st.TypingMode = mode; Changed(); } };
                body.Controls.Add(rb);
            }
            Note("ReadBar never reads normal Windows password boxes. Turn this off when you type a password in a web browser.");

            Head("Read when copying");
            Check("Read text when I copy it (Ctrl + C)", st.ReadOnCopy, delegate (bool v) { st.ReadOnCopy = v; });

            Head("How words are said");
            Check("Use my pronunciation list", st.UseLexicon, delegate (bool v) { st.UseLexicon = v; });
            body.Controls.Add(Btn("Edit the list...", delegate { if (EditLexicon != null) EditLexicon(); }));

            Head("Sound files");
            body.Controls.Add(Btn("Save highlighted text as a sound file...", delegate { if (SaveSound != null) SaveSound(); }));
            Note("You can also use \"Save sound\" in the reading window. Files are saved as WAV, which plays on phones and computers.");

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.Height = 60; bottom.Padding = new Padding(12, 8, 12, 8); bottom.FlowDirection = FlowDirection.RightToLeft;
            Button close = new Button(); close.Text = "Close"; close.FlatStyle = FlatStyle.Flat; close.FlatAppearance.BorderSize = 0;
            close.BackColor = Color.FromArgb(38, 132, 64); close.ForeColor = Color.White; close.Size = new Size(130, 40);
            close.Click += delegate { Close(); };
            bottom.Controls.Add(close);
            Controls.Add(body); Controls.Add(bottom);
        }

        void Changed() { st.Save(); if (changed != null) changed(); }

        void Head(string t)
        {
            Label l = new Label(); l.Text = t; l.AutoSize = true; l.Font = new Font("Segoe UI", 12.5f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(120, 190, 255); l.Margin = new Padding(0, 16, 0, 4);
            body.Controls.Add(l);
        }
        void Note(string t)
        {
            Label l = new Label(); l.Text = t; l.AutoSize = true; l.MaximumSize = new Size(580, 0); l.ForeColor = Color.FromArgb(170, 172, 190);
            l.Font = new Font("Segoe UI", 10f); l.Margin = new Padding(14, 2, 0, 4);
            body.Controls.Add(l);
        }
        void Check(string t, bool val, Action<bool> set)
        {
            CheckBox c = new CheckBox(); c.Text = t; c.AutoSize = true; c.Checked = val; c.Margin = new Padding(14, 3, 3, 3);
            c.CheckedChanged += delegate { set(c.Checked); Changed(); };
            body.Controls.Add(c);
        }
        void Row(string label, Control ctl)
        {
            FlowLayoutPanel r = new FlowLayoutPanel(); r.AutoSize = true; r.WrapContents = false; r.Margin = new Padding(14, 2, 0, 2);
            Label l = new Label(); l.Text = label; l.Width = 110; l.TextAlign = ContentAlignment.MiddleLeft; l.Height = 34;
            r.Controls.Add(l); r.Controls.Add(ctl);
            body.Controls.Add(r);
        }
        Control Slider(int min, int max, int val, Action<int> set, string unit)
        {
            FlowLayoutPanel p = new FlowLayoutPanel(); p.AutoSize = true; p.WrapContents = false; p.Margin = Padding.Empty;
            TrackBar t = new TrackBar(); t.Minimum = min; t.Maximum = max; t.Value = Math.Max(min, Math.Min(max, val));
            t.TickStyle = TickStyle.None; t.Width = 300; t.BackColor = BackColor;
            Label v = new Label(); v.Text = t.Value + unit; v.Width = 70; v.Height = 34; v.TextAlign = ContentAlignment.MiddleLeft;
            t.ValueChanged += delegate { v.Text = t.Value + unit; set(t.Value); Changed(); };
            p.Controls.Add(t); p.Controls.Add(v);
            return p;
        }
        Control Combo(string[] items, int sel, Action<int> set)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = 300;
            c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, sel);
            c.SelectedIndexChanged += delegate { if (c.SelectedIndex >= 0) { set(c.SelectedIndex); Changed(); } };
            return c;
        }
        Button Btn(string t, EventHandler click)
        {
            Button b = new Button(); b.Text = t; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0; b.AutoSize = true;
            b.Padding = new Padding(10, 4, 10, 4); b.BackColor = Color.FromArgb(52, 54, 70); b.ForeColor = Color.White; b.Margin = new Padding(14, 4, 3, 4);
            b.Click += click;
            return b;
        }
    }

    /// Small window that shows progress while a sound file is made.
    class ProgressForm : Form
    {
        public readonly ProgressBar Bar = new ProgressBar();
        public readonly Label Info = new Label();
        public volatile bool Cancelled;

        public ProgressForm(string title)
        {
            Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; TopMost = true; ShowInTaskbar = true;
            ClientSize = new Size(460, 150); Font = new Font("Segoe UI", 11f);
            BackColor = Color.FromArgb(36, 37, 50); ForeColor = Color.White;
            Info.SetBounds(16, 14, 428, 30); Info.Text = "Starting...";
            Bar.SetBounds(16, 50, 428, 26); Bar.Maximum = 100;
            Button c = new Button(); c.Text = "Cancel"; c.FlatStyle = FlatStyle.Flat; c.FlatAppearance.BorderSize = 0;
            c.BackColor = Color.FromArgb(150, 44, 44); c.ForeColor = Color.White; c.SetBounds(324, 92, 120, 40);
            c.Click += delegate { Cancelled = true; Info.Text = "Stopping..."; };
            Controls.Add(Info); Controls.Add(Bar); Controls.Add(c);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { Cancelled = true; base.OnFormClosing(e); }
    }

    /// Shows the text being read in big letters, with the word and sentence being read highlighted.
    class ReaderView : Control
    {
        string content = "";
        public int WordStart = -1, WordEnd = -1, SentStart = -1, SentEnd = -1;
        public Color Back = Color.FromArgb(251, 246, 233), Fore = Color.FromArgb(27, 27, 27),
                     WordBack = Color.FromArgb(249, 200, 70), WordFore = Color.Black, SentBack = Color.FromArgb(255, 240, 179);
        public bool ShowWord = true, ShowSentence = true;
        public event Action<int> WordClicked;
        Font font = new Font("Segoe UI", 22f);
        class Tok { public int Start, End; public string S; public float X, W; public int Line; }
        readonly List<Tok> toks = new List<Tok>();
        readonly List<float> lineTop = new List<float>();
        readonly List<int> lineFirst = new List<int>();
        readonly Dictionary<string, float> widths = new Dictionary<string, float>();
        float lineH = 30, spaceW = 6, margin = 24;
        int contentH;
        readonly VScrollBar bar = new VScrollBar();
        DateTime userScrolled = DateTime.MinValue;
        bool needLayout = true;

        public ReaderView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            bar.Dock = DockStyle.Right;
            bar.Scroll += delegate { userScrolled = DateTime.Now; Invalidate(); };
            Controls.Add(bar);
            Cursor = Cursors.Hand;
        }

        public string Content { get { return content; } set { content = value ?? ""; WordStart = WordEnd = SentStart = SentEnd = -1; bar.Value = 0; needLayout = true; Invalidate(); } }

        public void SetFont(string family, float size)
        {
            try { font = new Font(family, size); } catch { font = new Font("Segoe UI", size); }
            widths.Clear(); needLayout = true; Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); needLayout = true; }

        float Measure(string w)
        {
            float f;
            if (widths.TryGetValue(w, out f)) return f;
            f = TextRenderer.MeasureText(w, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            widths[w] = f;
            return f;
        }

        void DoLayout()
        {
            needLayout = false;
            toks.Clear(); lineTop.Clear(); lineFirst.Clear();
            spaceW = Math.Max(3, Measure("a a") - Measure("aa"));
            lineH = font.Height * 1.5f;
            margin = Math.Max(16, font.Height * 0.8f);
            float maxW = Math.Max(50, ClientSize.Width - bar.Width - margin * 2);
            float x = 0, y = margin;
            int line = 0;
            lineTop.Add(y); lineFirst.Add(0);
            int i = 0, n = content.Length;
            bool lineHasWords = false;
            while (i < n)
            {
                if (char.IsWhiteSpace(content[i]))
                {
                    if (content[i] == '\n' && lineHasWords)
                    {
                        y += lineH * 1.5f; x = 0; line++; lineTop.Add(y); lineFirst.Add(toks.Count); lineHasWords = false;
                    }
                    i++; continue;
                }
                int j = i;
                while (j < n && !char.IsWhiteSpace(content[j])) j++;
                string w = content.Substring(i, j - i);
                float ww = Measure(w);
                if (lineHasWords && x + ww > maxW)
                {
                    y += lineH; x = 0; line++; lineTop.Add(y); lineFirst.Add(toks.Count);
                }
                Tok t = new Tok(); t.Start = i; t.End = j; t.S = w; t.X = margin + x; t.W = ww; t.Line = line;
                toks.Add(t);
                x += ww + spaceW; lineHasWords = true;
                i = j;
            }
            contentH = (int)(y + lineH + margin);
            bar.Minimum = 0;
            bar.Maximum = Math.Max(0, contentH);
            bar.LargeChange = Math.Max(1, ClientSize.Height);
            bar.SmallChange = (int)lineH;
            if (bar.Value > Math.Max(0, bar.Maximum - bar.LargeChange)) bar.Value = Math.Max(0, bar.Maximum - bar.LargeChange);
        }

        int Scroll { get { return bar.Value; } set { bar.Value = Math.Max(0, Math.Min(Math.Max(0, bar.Maximum - bar.LargeChange + 1), value)); } }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Scroll = Scroll - (int)(e.Delta / 120.0 * lineH * 3);
            userScrolled = DateTime.Now;
            Invalidate();
        }

        /// Highlights a word and sentence, and scrolls so the word can be seen.
        public void SetHighlight(int ws, int we, int ss, int se)
        {
            if (ws == WordStart && we == WordEnd && ss == SentStart && se == SentEnd) return;
            WordStart = ws; WordEnd = we; SentStart = ss; SentEnd = se;
            if (needLayout) DoLayout();
            int at = ws >= 0 ? ws : ss;
            if (at >= 0 && (DateTime.Now - userScrolled).TotalSeconds > 4)
            {
                for (int i = 0; i < toks.Count; i++)
                    if (toks[i].End > at)
                    {
                        float top = lineTop[toks[i].Line];
                        if (top < Scroll + lineH * 0.5f || top > Scroll + ClientSize.Height - lineH * 2.2f)
                            Scroll = (int)(top - ClientSize.Height / 3f);
                        break;
                    }
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || WordClicked == null) return;
            float y = e.Y + Scroll;
            foreach (Tok t in toks)
            {
                float top = lineTop[t.Line];
                if (y >= top && y < top + lineH && e.X >= t.X - spaceW / 2 && e.X < t.X + t.W + spaceW / 2) { WordClicked(t.Start); return; }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (needLayout) DoLayout();
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Back);
            int sc = Scroll;
            int textTop = (int)((lineH - font.Height) / 2);
            using (SolidBrush sentB = new SolidBrush(SentBack))
            using (SolidBrush wordB = new SolidBrush(WordBack))
            {
                for (int li = 0; li < lineTop.Count; li++)
                {
                    float y = lineTop[li] - sc;
                    if (y + lineH < 0) continue;
                    if (y > ClientSize.Height) break;
                    int first = lineFirst[li], last = li + 1 < lineFirst.Count ? lineFirst[li + 1] : toks.Count;
                    for (int k = first; k < last; k++)
                    {
                        Tok t = toks[k];
                        bool inSent = ShowSentence && SentStart >= 0 && t.Start >= SentStart && t.End <= SentEnd;
                        bool inWord = ShowWord && WordStart >= 0 && t.Start < WordEnd && t.End > WordStart;
                        if (inSent)
                        {
                            bool nextIn = k + 1 < last && toks[k + 1].End <= SentEnd;
                            g.FillRectangle(sentB, t.X - 3, y + 2, t.W + (nextIn ? spaceW : 0) + 6, lineH - 4);
                        }
                        if (inWord)
                            using (System.Drawing.Drawing2D.GraphicsPath gp = FlatButton.Rounded(new RectangleF(t.X - 5, y + 1, t.W + 10, lineH - 2), lineH * 0.2f))
                                g.FillPath(wordB, gp);
                        TextRenderer.DrawText(g, t.S, font, new Point((int)t.X, (int)y + textTop), inWord ? WordFore : Fore, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    }
                }
            }
            if (content.Length == 0)
                TextRenderer.DrawText(g, "Highlight some text and press Read. It will show up here, and you can follow the words as they are read.",
                    font, new Rectangle(24, 24, Math.Max(10, ClientSize.Width - bar.Width - 48), ClientSize.Height - 48), Fore, TextFormatFlags.WordBreak);
        }
    }

    /// The reading window: the text with the current word highlighted, plus back / play / forward / repeat.
    class ReaderForm : Form
    {
        public readonly ReaderView View = new ReaderView();
        public readonly FlatButton BtnBack, BtnPlay, BtnFwd, BtnRepeat, BtnSmaller, BtnBigger, BtnTheme, BtnSave;
        public Action OnBack, OnPlay, OnForward, OnRepeat, OnSave, OnSettingsChanged;
        readonly Settings settings;
        static readonly string[] Themes = { "cream", "yellow", "white", "blue", "dark" };

        public ReaderForm(Settings settings)
        {
            this.settings = settings;
            Text = "ReadBar - follow along";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(360, 220);
            Size = new Size(settings.ReaderW, settings.ReaderH);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Point p = settings.ReaderX > -30000 && settings.ReaderX != -1 ? new Point(settings.ReaderX, settings.ReaderY) : new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + wa.Height / 4);
            bool visible = false;
            foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(new Rectangle(p, Size))) visible = true;
            Location = visible ? p : new Point(wa.Left + 80, wa.Top + 120);
            BackColor = Color.FromArgb(30, 31, 42);

            FlowLayoutPanel tb = new FlowLayoutPanel();
            tb.Dock = DockStyle.Top; tb.Height = 48; tb.Padding = new Padding(4); tb.BackColor = Color.FromArgb(30, 31, 42); tb.WrapContents = false;
            ToolTip tips = new ToolTip(); tips.ShowAlways = true;
            BtnBack = Btn(tb, tips, "", Glyph.Back, 44, "Back one sentence", delegate { if (OnBack != null) OnBack(); });
            BtnPlay = Btn(tb, tips, "", Glyph.Play, 52, "Pause / continue", delegate { if (OnPlay != null) OnPlay(); });
            BtnFwd = Btn(tb, tips, "", Glyph.Forward, 44, "Forward one sentence", delegate { if (OnForward != null) OnForward(); });
            BtnRepeat = Btn(tb, tips, "", Glyph.Update, 44, "Read this sentence again", delegate { if (OnRepeat != null) OnRepeat(); });
            BtnRepeat.GlyphColor = Color.FromArgb(220, 220, 230);
            Spacer(tb, 16);
            BtnSmaller = Btn(tb, tips, "A−", Glyph.None, 44, "Smaller text", delegate { ChangeSize(-2); });
            BtnBigger = Btn(tb, tips, "A+", Glyph.None, 44, "Bigger text", delegate { ChangeSize(2); });
            BtnTheme = Btn(tb, tips, "◐", Glyph.None, 44, "Change colours", delegate { NextTheme(); });
            Spacer(tb, 16);
            BtnSave = Btn(tb, tips, "Save sound", Glyph.None, 110, "Save this text as a sound file", delegate { if (OnSave != null) OnSave(); });

            View.Dock = DockStyle.Fill;
            Controls.Add(View);
            Controls.Add(tb);
            ApplyLook();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE: never steals focus from your document*/ | 0x8 /*TOPMOST*/;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }   // just hide; it comes back next time you read
            base.OnFormClosing(e);
        }

        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); RememberPlace(); }
        protected override void OnMove(EventArgs e) { base.OnMove(e); if (Visible) RememberPlace(); }

        void RememberPlace()
        {
            if (WindowState != FormWindowState.Normal) return;
            settings.ReaderX = Left; settings.ReaderY = Top; settings.ReaderW = Width; settings.ReaderH = Height;
        }

        static FlatButton Btn(FlowLayoutPanel tb, ToolTip tips, string text, Glyph g, int w, string tip, EventHandler click)
        {
            FlatButton b = new FlatButton();
            b.Text = text; b.Glyph = g; b.Size = new Size(w, 38); b.Margin = new Padding(3, 1, 3, 1);
            b.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            b.Click += click;
            tips.SetToolTip(b, tip);
            tb.Controls.Add(b);
            return b;
        }
        static void Spacer(FlowLayoutPanel tb, int w) { Panel p = new Panel(); p.Size = new Size(w, 10); p.Margin = Padding.Empty; tb.Controls.Add(p); }

        void ChangeSize(int d)
        {
            settings.ReaderFontSize = Math.Max(12, Math.Min(60, settings.ReaderFontSize + d));
            ApplyLook();
            if (OnSettingsChanged != null) OnSettingsChanged();
        }

        void NextTheme()
        {
            int i = Array.IndexOf(Themes, settings.ReaderTheme);
            settings.ReaderTheme = Themes[(i + 1 + Themes.Length) % Themes.Length];
            ApplyLook();
            if (OnSettingsChanged != null) OnSettingsChanged();
        }

        /// Text size, font and colours from the settings.
        public void ApplyLook()
        {
            View.SetFont(settings.ReaderFont, settings.ReaderFontSize);
            View.ShowWord = settings.HighlightWord; View.ShowSentence = settings.HighlightSentence;
            switch (settings.ReaderTheme)
            {
                case "yellow": Look(0xFFF8C6, 0x111111, 0xFFE38A, 0x2B7DE9, 0xFFFFFF); break;
                case "white": Look(0xFFFFFF, 0x111111, 0xE3EEFF, 0x2B7DE9, 0xFFFFFF); break;
                case "blue": Look(0xE8F0FA, 0x102030, 0xFFF5C2, 0xF9C846, 0x000000); break;
                case "dark": Look(0x1E1F2A, 0xECECEC, 0x2E3550, 0x2B7DE9, 0xFFFFFF); break;
                default: Look(0xFBF6E9, 0x1B1B1B, 0xFFF0B3, 0xF9C846, 0x000000); break;   // cream
            }
            View.Invalidate();
        }

        void Look(int back, int fore, int sent, int word, int wordFore)
        {
            View.Back = Color.FromArgb(back | unchecked((int)0xFF000000)); View.Fore = Color.FromArgb(fore | unchecked((int)0xFF000000));
            View.SentBack = Color.FromArgb(sent | unchecked((int)0xFF000000)); View.WordBack = Color.FromArgb(word | unchecked((int)0xFF000000));
            View.WordFore = Color.FromArgb(wordFore | unchecked((int)0xFF000000));
        }
    }

    enum Glyph { None, Play, Pause, Stop, Picture, Update, Back, Forward }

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
            else if (Glyph == Glyph.Back || Glyph == Glyph.Forward)
            {
                // |◀  and  ▶|  : one sentence back / forward
                float h = size * 0.7f, w = size * 0.55f, bw = Math.Max(2f, size * 0.12f);
                float dir = Glyph == Glyph.Back ? -1 : 1;
                PointF tip = new PointF(cx + dir * w * 0.45f, cy);
                PointF[] tri = { new PointF(cx - dir * w * 0.45f, cy - h / 2), new PointF(cx - dir * w * 0.45f, cy + h / 2), tip };
                using (SolidBrush b = new SolidBrush(Color.FromArgb(225, 225, 235)))
                {
                    g.FillPolygon(b, tri);
                    float bx = Glyph == Glyph.Back ? cx - w * 0.45f - bw * 1.6f : cx + w * 0.45f + bw * 0.6f;
                    g.FillRectangle(b, bx, cy - h / 2, bw, h);
                }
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
        float S;
        int appBarMsg;
        bool appBarRegistered, docking;
        volatile int wpm;

        FlowLayoutPanel flow;
        Label grip, lblWpm;
        FlatButton btnPlay, btnStop, btnPic, btnEn, btnDa, btnAuto, btnUpd, btnMenu, btnBack, btnFwd;
        ReaderForm reader;
        Session readerSession;
        System.Windows.Forms.Timer readerTimer, clipTimer;
        int lastChunk;
        readonly TypingBuffer typing = new TypingBuffer();
        IntPtr typingWindow;
        DateTime ignoreClipUntil = DateTime.MinValue;
        int lastTypingMode = 2;
        float dpiScale = 1;
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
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
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            S = dpiScale * settings.BarSize / 100f;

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
            Lexicon.Load();
            speech.ApplyLexicon = delegate (string t, string lang) { return settings.UseLexicon ? Lexicon.Apply(t, lang) : t; };
            speech.OnError = delegate (string msg) { try { BeginInvoke((Action)delegate { Flash("Error"); MessageBox.Show(this, "Could not read the text:\n\n" + msg, "ReadBar", MessageBoxButtons.OK, MessageBoxIcon.Warning); }); } catch { } };
            speech.Player.Volume = settings.Volume;

            BuildControls();
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 120;
            tick.Tick += delegate { UpdateState(); };
            tick.Start();
            StartUpdateTimer();
            readerTimer = new System.Windows.Forms.Timer();
            readerTimer.Interval = 50;
            readerTimer.Tick += delegate { ReaderTick(); };
            readerTimer.Start();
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
            b.Tag = fontSize;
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
            grip.Font = new Font("Segoe UI", 11f, FontStyle.Bold); grip.Tag = 11f;
            grip.Cursor = Cursors.SizeAll;
            grip.MouseDown += GripDown;
            grip.MouseMove += GripMove;
            grip.MouseUp += GripUp;
            tips.SetToolTip(grip, "Drag to move the bar. Drop it at a screen edge to dock it there.");
            flow.Controls.Add(grip);

            // the big read button (turns into pause while reading)
            btnBack = MakeButton("", 10f, delegate { GoBack(); }, "Back one sentence");
            btnBack.Glyph = Glyph.Back;
            btnFwd = MakeButton("", 10f, delegate { GoForward(); }, "Forward one sentence");
            btnFwd.Glyph = Glyph.Forward;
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
            lblWpm.Font = new Font("Segoe UI", 11f, FontStyle.Bold); lblWpm.Tag = 11f;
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
            lblVer.Font = new Font("Segoe UI", 8f); lblVer.Tag = 8f;
            lblVer.TextAlign = ContentAlignment.MiddleCenter;
            tips.SetToolTip(lblVer, "ReadBar version " + App.Version);
            lblVer.MouseUp += delegate (object s2, MouseEventArgs e2) { ShowMenu(); };
            flow.Controls.Add(lblVer);
            btnMenu.Font = new Font("Segoe UI Symbol", 13f, FontStyle.Regular); btnMenu.Tag = 13f;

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
            foreach (Control c in flow.Controls)
            {
                c.Margin = new Padding(m);
                if (c.Tag is float) c.Font = new Font(c.Font.FontFamily, (float)c.Tag * settings.BarSize / 100f, c.Font.Style);
            }
            slider.Vertical = vert;
            btnBack.Visible = btnFwd.Visible = settings.NavButtons;
            if (vert)
            {
                int W = Px(62);
                grip.Size = new Size(W, Px(20)); grip.Text = "⋮⋮⋮";
                btnPlay.Size = new Size(W, Px(62));
                btnBack.Size = new Size(W, Px(34)); btnFwd.Size = new Size(W, Px(34));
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
                btnBack.Size = new Size(Px(36), H); btnFwd.Size = new Size(Px(36), H);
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
            Control[] order = { grip, btnBack, btnPlay, btnFwd, btnStop, btnPic, slider, lblWpm, btnEn, btnDa, btnAuto, btnUpd, btnMenu, lblVer };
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
                if ((c == btnBack || c == btnFwd) && !settings.NavButtons) continue;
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
            if (settings != null) { RegisterAllKeys(); BeginInvoke((Action)delegate { ApplyTyping(); ApplyCopyRead(); }); }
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
            if (m.Msg == 0x031D) { OnClipboardChanged(); return; }   // WM_CLIPBOARDUPDATE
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
            TypingHook.Stop();
            try { RemoveClipboardFormatListener(Handle); } catch { }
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
