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
            if (s.Layout < 3)
            {
                // 2.4.0: hiding got a key. Give it to people who have no key for it yet.
                int[] hk;
                if (!s.Keys.TryGetValue("hide", out hk) || hk[1] == 0) s.Keys["hide"] = Shortcuts.Default("hide");
                s.Layout = 3;
            }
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
}
