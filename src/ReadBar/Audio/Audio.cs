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
}
