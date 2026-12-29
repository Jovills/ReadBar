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
}
