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
    class WavePlayer
    {
        public const int SampleRate = 22050;
        readonly object lk = new object();
        IntPtr h = IntPtr.Zero;
        int gen;
        bool paused;
        int volume = 100;
        readonly int hdrSize = Marshal.SizeOf(typeof(Native.WAVEHDR));
        readonly int flagsOffset = (int)Marshal.OffsetOf(typeof(Native.WAVEHDR), "dwFlags");

        class Buf { public IntPtr hdr, data; public double secs; }
        readonly List<Buf> bufs = new List<Buf>();

        // what was queued, in order, so we can tell which piece of text is playing right now
        class Mark { public long Start; public int Length; public object Tag; }
        readonly List<Mark> marks = new List<Mark>();
        long queuedSamples;

        long PlayedSamples()
        {
            if (h == IntPtr.Zero) return 0;
            Native.MMTIME t = new Native.MMTIME();
            t.wType = 2;   // TIME_SAMPLES
            if (Native.waveOutGetPosition(h, ref t, Marshal.SizeOf(typeof(Native.MMTIME))) != 0) return 0;
            if (t.wType == 4) return t.u / 2;   // TIME_BYTES
            return t.u;
        }

        /// The tag of the piece playing now and how many samples into it we are.
        public bool Current(out object tag, out int offset, out int length)
        {
            lock (lk)
            {
                tag = null; offset = 0; length = 0;
                if (marks.Count == 0) return false;
                long pos = PlayedSamples();
                for (int i = 0; i < marks.Count; i++)
                {
                    Mark m = marks[i];
                    if (pos < m.Start + m.Length || i == marks.Count - 1)
                    {
                        tag = m.Tag; length = m.Length;
                        offset = (int)Math.Max(0, Math.Min(m.Length, pos - m.Start));
                        // forget pieces that finished long ago
                        if (i > 20) marks.RemoveRange(0, i - 20);
                        return true;
                    }
                }
                return false;
            }
        }

        public int Volume { set { lock (lk) volume = value; } }

        public void Reset(int newGen)
        {
            lock (lk)
            {
                gen = newGen;
                paused = false;
                marks.Clear();
                queuedSamples = 0;
                if (h != IntPtr.Zero)
                {
                    Native.waveOutReset(h);
                    FreeDone(true);
                    Native.waveOutClose(h);
                    h = IntPtr.Zero;
                }
            }
        }

        void Open()
        {
            Native.WAVEFORMATEX f = new Native.WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = SampleRate;
            f.wBitsPerSample = 16; f.nBlockAlign = 2; f.nAvgBytesPerSec = SampleRate * 2; f.cbSize = 0;
            int r = Native.waveOutOpen(out h, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) { h = IntPtr.Zero; throw new Exception("Could not open the sound output (waveOutOpen error " + r + ")."); }
        }

        public void Enqueue(short[] pcm, int g) { Enqueue(pcm, g, null); }

        public void Enqueue(short[] pcm, int g, object tag)
        {
            if (pcm == null || pcm.Length == 0) return;
            lock (lk)
            {
                if (g != gen) return;
                Mark mk = new Mark(); mk.Start = queuedSamples; mk.Length = pcm.Length; mk.Tag = tag;
                marks.Add(mk);
                queuedSamples += pcm.Length;
                if (h == IntPtr.Zero) { Open(); if (paused) Native.waveOutPause(h); }
                if (volume < 100)
                {
                    pcm = (short[])pcm.Clone();
                    double v = volume / 100.0; v = v * v;
                    for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(pcm[i] * v);
                }
                Buf b = new Buf();
                int bytes = pcm.Length * 2;
                b.data = Marshal.AllocHGlobal(bytes);
                Marshal.Copy(pcm, 0, b.data, pcm.Length);
                b.hdr = Marshal.AllocHGlobal(hdrSize);
                Native.WAVEHDR wh = new Native.WAVEHDR();
                wh.lpData = b.data; wh.dwBufferLength = (uint)bytes;
                Marshal.StructureToPtr(wh, b.hdr, false);
                b.secs = pcm.Length / (double)SampleRate;
                Native.waveOutPrepareHeader(h, b.hdr, hdrSize);
                Native.waveOutWrite(h, b.hdr, hdrSize);
                bufs.Add(b);
            }
        }

        void FreeDone(bool all)
        {
            for (int i = bufs.Count - 1; i >= 0; i--)
            {
                Buf b = bufs[i];
                uint flags = (uint)Marshal.ReadInt32(b.hdr, flagsOffset);
                if (all || (flags & Native.WHDR_DONE) != 0)
                {
                    Native.waveOutUnprepareHeader(h, b.hdr, hdrSize);
                    Marshal.FreeHGlobal(b.hdr);
                    Marshal.FreeHGlobal(b.data);
                    bufs.RemoveAt(i);
                }
            }
        }

        public void Poll() { lock (lk) { if (h != IntPtr.Zero) FreeDone(false); } }

        public double QueuedSeconds
        {
            get
            {
                lock (lk)
                {
                    if (h != IntPtr.Zero) FreeDone(false);
                    double s = 0;
                    foreach (Buf b in bufs) s += b.secs;
                    return s;
                }
            }
        }

        public bool Idle { get { lock (lk) { if (h != IntPtr.Zero) FreeDone(false); return bufs.Count == 0; } } }
        public bool Paused { get { lock (lk) return paused; } }

        public void Pause() { lock (lk) { paused = true; if (h != IntPtr.Zero) Native.waveOutPause(h); } }
        public void Resume() { lock (lk) { paused = false; if (h != IntPtr.Zero) Native.waveOutRestart(h); } }
    }
}
