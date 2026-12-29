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
}
