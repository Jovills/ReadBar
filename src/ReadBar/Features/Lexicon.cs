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
}
