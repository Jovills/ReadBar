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
}
