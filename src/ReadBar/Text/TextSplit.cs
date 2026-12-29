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
}
