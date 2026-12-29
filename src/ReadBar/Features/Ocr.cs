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
    static class Ocr
    {
        public const string Dll = "tesseract55-a353c6df28c139558755a8cce82db953.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr TessBaseAPICreate();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] static extern int TessBaseAPIInit3(IntPtr h, string datapath, string language);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetPageSegMode(IntPtr h, int mode);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetImage(IntPtr h, byte[] data, int w, int ht, int bytesPerPixel, int bytesPerLine);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPISetSourceResolution(IntPtr h, int ppi);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr h);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessDeleteText(IntPtr text);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void TessBaseAPIDelete(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, int flags);

        static readonly object lk = new object();
        static IntPtr api = IntPtr.Zero;
        static string apiLang;
        static bool loaded;
#pragma warning disable 0649   // set by tests only
        public static string OverrideDir;   // for testing
#pragma warning restore 0649

        public static string Dir { get { return OverrideDir ?? Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ocr"); } }
        public static bool Available { get { return OverrideDir != null || File.Exists(Path.Combine(Dir, Dll)); } }

        static void Load()
        {
            if (loaded || OverrideDir != null) { loaded = true; return; }
            // load the engine together with its helper DLLs from the ocr folder
            IntPtr m = LoadLibraryEx(Path.Combine(Dir, Dll), IntPtr.Zero, 0x8 /*LOAD_WITH_ALTERED_SEARCH_PATH*/);
            if (m == IntPtr.Zero) throw new Exception("Could not start the picture reader (error " + Marshal.GetLastWin32Error() + ").");
            loaded = true;
        }

        /// Reads the text in a picture. langs like "dan+eng".
        public static string Recognize(Bitmap src, string langs)
        {
            lock (lk)
            {
                Load();
                if (api == IntPtr.Zero || apiLang != langs)
                {
                    if (api != IntPtr.Zero) TessBaseAPIDelete(api);
                    api = TessBaseAPICreate();
                    string data = Sherpa.SafePath(Path.Combine(Dir, "tessdata"));
                    if (TessBaseAPIInit3(api, data, langs) != 0)
                    {
                        TessBaseAPIDelete(api); api = IntPtr.Zero;
                        throw new Exception("Could not load the picture reader's language files (" + langs + ").");
                    }
                    apiLang = langs;
                    TessBaseAPISetPageSegMode(api, 3);   // automatic page layout
                }
                int w, h;
                byte[] gray = Prepare(src, out w, out h);
                TessBaseAPISetImage(api, gray, w, h, 1, w);
                TessBaseAPISetSourceResolution(api, 300);
                IntPtr t = TessBaseAPIGetUTF8Text(api);
                if (t == IntPtr.Zero) return "";
                try
                {
                    int n = 0;
                    while (Marshal.ReadByte(t, n) != 0) n++;
                    byte[] b = new byte[n];
                    Marshal.Copy(t, b, 0, n);
                    return Encoding.UTF8.GetString(b);
                }
                finally { TessDeleteText(t); }
            }
        }

        /// Grey-scale, enlarge small screen text, and make it dark-on-light (what the OCR engine reads best).
        static byte[] Prepare(Bitmap src, out int w, out int h)
        {
            double scale = src.Height < 300 ? 3.0 : src.Height < 900 ? 2.0 : 1.0;
            w = Math.Max(1, (int)(src.Width * scale)); h = Math.Max(1, (int)(src.Height * scale));
            w = (w + 3) & ~3;
            using (Bitmap big = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(big))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, (int)(src.Width * scale), h));
                }
                System.Drawing.Imaging.BitmapData bd = big.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                byte[] px = new byte[bd.Stride * h];
                Marshal.Copy(bd.Scan0, px, 0, px.Length);
                big.UnlockBits(bd);
                byte[] gray = new byte[w * h];
                long sum = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * bd.Stride + x * 4;
                        int v = (px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) >> 8;   // B,G,R
                        gray[y * w + x] = (byte)v; sum += v;
                    }
                if (sum / (long)(w * h) < 120)   // dark background with light text: flip it
                    for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(255 - gray[i]);
                return gray;
            }
        }
    }
}
