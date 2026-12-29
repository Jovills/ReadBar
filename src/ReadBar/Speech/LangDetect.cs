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
    /// Works out, word by word, whether text is Danish or English, so each part gets the right voice.
    /// Uses word frequencies for both languages and keeps neighbouring words together (Viterbi).
    static class LangDetect
    {
        class Entry { public float Da, En; public bool HasDa, HasEn; }
        static Dictionary<string, Entry> words;
        static Dictionary<string, float[]> tri;
        static float triDefault = -14.5f;
        static readonly object lk = new object();
#pragma warning disable 0649   // set by tests only
        public static string OverridePath;
#pragma warning restore 0649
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
}
