// Quick checks of ReadBar's logic. They need no voices and no Windows: run tests/run.sh (Mono).
// Add a check here when you change text splitting, timing, typing, languages, numbers or updates.
using System;
using System.Collections.Generic;
using System.IO;
using ReadBar;

static class Tests
{
    static int failed, passed;

    static void Check(string name, bool ok, string detail)
    {
        if (ok) passed++; else failed++;
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + name + (ok ? "" : "   -> " + detail));
    }
    static void Eq(string name, object got, object want) { Check(name, Equals(got, want), "got [" + got + "], want [" + want + "]"); }

    static int Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : "..";

        Console.WriteLine("Text splitting");
        string clean = TextSplit.Clean("Overskrift\nDette er en sætning. Og her er en til!\n\n• Punkt et\nEn linje der fort-\nsætter her.");
        List<ReadChunk> ch = TextSplit.Chunks(clean);
        Eq("heading becomes its own sentence", clean.Substring(ch[0].Start, ch[0].Length), "Overskrift");
        Eq("heading gets a full stop for the voice", ch[0].Tts, "Overskrift.");
        Eq("sentences are split", clean.Substring(ch[1].Start, ch[1].Length), "Dette er en sætning.");
        Eq("list bullet is not read", ch[3].Tts, "Punkt et.");
        Check("hyphenated line break is joined", clean.Contains("fortsætter"), clean);

        Console.WriteLine("Word timing");
        Session s = new Session(); s.Text = clean; s.Chunks = ch;
        short[] pcm = new short[22050]; for (int i = 1000; i < 21000; i++) pcm[i] = 3000;
        PieceInfo info = Speech.MakeInfo(s, 1, ch[1].Start, ch[1].End, pcm);
        Eq("one entry per word", info.WordStart.Length, 4);
        Check("words come in order", info.WordFrom[0] == 0 && info.WordTo[3] == 1 && info.WordFrom[1] > info.WordTo[0], "");
        Eq("speech start found", info.SpeechFrom, 1000);
        Eq("chunk lookup by position", s.ChunkAt(clean.IndexOf("til")), 2);

        Console.WriteLine("Read while typing");
        TypingBuffer tb = new TypingBuffer(); tb.Mode = 2;
        List<string> said = new List<string>();
        foreach (char c in "Hej med dig. ") { string r = tb.Char(c, "da"); if (r != null) said.Add(r); }
        Eq("words mode", string.Join("|", said.ToArray()), "Hej|med|dig");
        tb.Mode = 3; tb.Reset(); said.Clear();
        foreach (char c in "Hej med dig. Ok!") { string r = tb.Char(c, "da"); if (r != null) said.Add(r); }
        Eq("sentences mode", string.Join("|", said.ToArray()), "Hej med dig.|Ok!");
        Eq("Danish letter name", TypingBuffer.LetterName('j', "da"), "jåd");
        Eq("English letter name", TypingBuffer.LetterName('h', "en"), "aitch");

        Console.WriteLine("Pronunciation list");
        Lexicon.Entry e = Lexicon.Make("CS2", "C S to", "all");
        Eq("whole word is replaced", e.Rx.Replace("Jeg spiller CS2.", e.Say), "Jeg spiller C S to.");
        Eq("part of a longer word is not", e.Rx.Replace("CS22", e.Say), "CS22");

        Console.WriteLine("Danish numbers");
        Eq("year", DanishText.Normalize("i 1987").Trim(), "i nitten hundrede og syvogfirs");
        Eq("thousands and decimals", DanishText.Normalize("1.250,5").Trim(), "et tusind to hundrede og halvtreds komma fem");
        Eq("percent", DanishText.Normalize("45%").Trim(), "femogfyrre procent");

        Console.WriteLine("AUTO language");
        LangDetect.OverridePath = Path.Combine(root, Path.Combine("ReadBar", Path.Combine("lang", "lang.tsv")));
        if (File.Exists(LangDetect.OverridePath))
        {
            List<KeyValuePair<string, string>> parts = LangDetect.Segment("Jeg synes det er really cool at du kommer.", "da");
            List<string> l = new List<string>();
            foreach (KeyValuePair<string, string> p in parts) l.Add(p.Key + ":" + p.Value.Trim());
            Eq("Danish / English / Danish", string.Join(" | ", l.ToArray()), "da:Jeg synes det er | en:really cool | da:at du kommer.");
            Eq("Danish 'I' at sentence start stays Danish", LangDetect.Segment("I dag er det mandag.", "da").Count, 1);
        }
        else Check("language data found", false, LangDetect.OverridePath);

        Console.WriteLine("Audio");
        short[] tone = new short[22050]; for (int i = 0; i < tone.Length; i++) tone[i] = (short)(8000 * Math.Sin(i * 0.05));
        Check("2x faster is half as long", Math.Abs(Audio.Stretch(tone, 2.0, 22050).Length - 11025) < 30, "");
        Check("pitch change keeps the length", Math.Abs(Audio.PitchAndSpeed(tone, 1.0, 4, 22050).Length - 22050) < 300, "");

        Console.WriteLine("Updates and shortcuts");
        string v;
        Dictionary<string, Updater.Item> m = Updater.Parse("version=9.9.9\n" + new string('a', 64) + " 12 voices/x.onnx\n" + new string('b', 64) + " 3 ../evil.dll\n", out v);
        Eq("update list version", v, "9.9.9");
        Check("files outside the folder are refused", m.Count == 1 && m.ContainsKey("voices/x.onnx"), m.Count.ToString());
        Settings st = new Settings(); Shortcuts.FillDefaults(st);
        Eq("F2 reads", Shortcuts.Describe(st.Keys["read"][0], st.Keys["read"][1]), "F2");
        Eq("F6 repeats (like CD-ORD)", Shortcuts.Describe(st.Keys["repeat"][0], st.Keys["repeat"][1]), "F6");
        Eq("Ctrl+Alt+H hides", Shortcuts.Describe(st.Keys["hide"][0], st.Keys["hide"][1]), "Ctrl + Alt + H");

        Console.WriteLine();
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
