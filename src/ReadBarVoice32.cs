// ReadBarVoice32 - a small 32-bit helper for ReadBar.
// Some Windows voices (for example voices installed with older 32-bit programs) only work in
// 32-bit programs. ReadBar is 64-bit, so it starts this helper and asks it to speak those voices.
//
// Protocol on stdin/stdout (BinaryReader/BinaryWriter, strings are length-prefixed UTF-8):
//   request  1 = speak:  int 1, string voiceId, int rate (-10..10), string text
//            reply:      int 0, int byteCount, bytes (PCM 22050 Hz, 16-bit, mono)   or   int 1, string error
//   request  2 = list:   int 2
//            reply:      int 0, int count, then per voice: string id, string name, string languageAttribute
//   request  3 = quit
// Every reply starts with the 8-byte marker 52 42 56 31 0D F0 AD 0B, so stray text that a voice engine
// writes to the console can be skipped. The helper also points the console at NUL before loading voices.
//
// Started with "--fake" it answers with a test tone instead of Windows speech (for testing on any OS).

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("ReadBar 32-bit voice helper")]
[assembly: AssemblyVersion("1.0.0.0")]

static class ReadBarVoice32
{
    static object voice;
    static readonly Dictionary<string, object> tokens = new Dictionary<string, object>();
    static readonly List<string[]> list = new List<string[]>();
    static bool fake;
    [DllImport("kernel32.dll")] static extern bool SetStdHandle(int which, IntPtr handle);
    static FileStream nul;

    /// Some voice engines print debug text to the console. Send that to NUL so it can't mix with our replies.
    static void SilenceConsole()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        try
        {
            nul = new FileStream("NUL", FileMode.Open, FileAccess.Write);
            IntPtr h = nul.SafeFileHandle.DangerousGetHandle();
            SetStdHandle(-11, h);   // STD_OUTPUT_HANDLE
            SetStdHandle(-12, h);   // STD_ERROR_HANDLE
        }
        catch { }
    }

    static void Marker(BinaryWriter w) { w.Write(0x31564252); w.Write(0x0BADF00D); }

    static object Create(string progId)
    {
        Type t = Type.GetTypeFromProgID(progId);
        if (t == null) throw new Exception("Windows speech (SAPI) is not available.");
        return Activator.CreateInstance(t);
    }
    static object Call(object o, string name, params object[] a) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, a); }
    static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
    static void Set(object o, string name, object v) { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { v }); }
    static void SetRef(object o, string name, object v) { o.GetType().InvokeMember(name, BindingFlags.PutRefDispProperty, null, o, new object[] { v }); }

    static void LoadVoices()
    {
        if (fake) { list.Add(new string[] { "fake:voice", "Test voice (fake)", "406" }); return; }
        voice = Create("SAPI.SpVoice");
        foreach (string cat in new string[] {
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices",
            @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Speech\Voices" })
        {
            try
            {
                object c = Create("SAPI.SpObjectTokenCategory");
                Call(c, "SetId", cat, false);
                object toks = Call(c, "EnumerateTokens", "", "");
                int n = (int)Get(toks, "Count");
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        object tok = Call(toks, "Item", i);
                        string id = (string)Get(tok, "Id");
                        if (tokens.ContainsKey(id)) continue;
                        string name = (string)Call(tok, "GetDescription", 0);
                        string lang = "";
                        try { lang = (string)Call(tok, "GetAttribute", "Language") ?? ""; } catch { }
                        tokens[id] = tok;
                        list.Add(new string[] { id, name, lang });
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    static object Token(string id)
    {
        object t;
        if (tokens.TryGetValue(id, out t)) return t;
        t = Create("SAPI.SpObjectToken");
        Call(t, "SetId", id, "", false);
        tokens[id] = t;
        return t;
    }

    static byte[] Speak(string id, int rate, string text)
    {
        if (fake)
        {
            // behave like a noisy engine that prints debug text to the console
            Console.Out.Write("set \"mv_da\" redefined\nfreeing diphone_db\n(type SPVA_Speak) text " + text + "\n");
            Console.Out.Flush();
            int n = 22050 * Math.Max(1, text.Length) / 40;
            byte[] b = new byte[n * 2];
            for (int i = 0; i < n; i++) { short s = (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / 22050.0)); b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8); }
            return b;
        }
        object fmt = Create("SAPI.SpAudioFormat");
        Set(fmt, "Type", 22);                    // 22 kHz, 16-bit, mono
        object ms = Create("SAPI.SpMemoryStream");
        SetRef(ms, "Format", fmt);
        SetRef(voice, "Voice", Token(id));
        SetRef(voice, "AudioOutputStream", ms);
        Set(voice, "Rate", Math.Max(-10, Math.Min(10, rate)));
        Set(voice, "Volume", 100);
        Call(voice, "Speak", text, 16);          // plain text, wait until done
        return (byte[])Call(ms, "GetData");
    }

    [STAThread]
    static int Main(string[] args)
    {
        fake = Array.IndexOf(args, "--fake") >= 0;
        Stream stdin = Console.OpenStandardInput(), stdout = Console.OpenStandardOutput();
        BinaryReader r = new BinaryReader(stdin, Encoding.UTF8);
        BinaryWriter w = new BinaryWriter(stdout, Encoding.UTF8);
        SilenceConsole();            // after we hold our own copy of the real output
        try { LoadVoices(); } catch { }
        while (true)
        {
            int cmd;
            try { cmd = r.ReadInt32(); } catch (EndOfStreamException) { return 0; }
            try
            {
                if (cmd == 1)
                {
                    string id = r.ReadString(); int rate = r.ReadInt32(); string text = r.ReadString();
                    byte[] pcm;
                    try { pcm = Speak(id, rate, text); }
                    catch (Exception ex)
                    {
                        while (ex.InnerException != null) ex = ex.InnerException;
                        Marker(w); w.Write(1); w.Write(ex.Message); w.Flush(); continue;
                    }
                    Marker(w); w.Write(0); w.Write(pcm.Length); w.Write(pcm); w.Flush();
                }
                else if (cmd == 2)
                {
                    Marker(w); w.Write(0); w.Write(list.Count);
                    foreach (string[] v in list) { w.Write(v[0]); w.Write(v[1]); w.Write(v[2]); }
                    w.Flush();
                }
                else return 0;
            }
            catch (IOException) { return 0; }
        }
    }
}
