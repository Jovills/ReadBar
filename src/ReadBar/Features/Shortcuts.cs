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
    static class Shortcuts
    {
        public const int MOD_ALT = 1, MOD_CTRL = 2, MOD_SHIFT = 4;
        // id, name shown to the user, default modifiers, default key
        public static readonly string[] Ids = { "read", "pause", "stop", "picture", "toggle", "back", "forward", "repeat", "save",
                                                "faster", "slower", "lang", "reader", "typing", "copyread", "hide" };
        public static readonly string[] Names = {
            "Read highlighted text",
            "Pause / continue",
            "Stop reading",
            "Read text in a picture (draw a box)",
            "Read / stop (one key does both)",
            "Back one sentence",
            "Forward one sentence",
            "Repeat the sentence",
            "Save highlighted text as a sound file",
            "Faster",
            "Slower",
            "Switch language (DA / EN / AUTO)",
            "Reading window on / off",
            "Read while typing on / off",
            "Read when I copy on / off",
            "Show / hide ReadBar" };
        static readonly int[][] Defaults = {
            new int[] { 0, 0x71 },                          // F2  read
            new int[] { 0, 0x72 },                          // F3  pause
            new int[] { 0, 0x73 },                          // F4  stop
            new int[] { 0, 0x76 },                          // F7  picture
            new int[] { MOD_CTRL | MOD_SHIFT, 0x20 },       // Ctrl+Shift+Space
            new int[] { 0, 0 },                             // back
            new int[] { 0, 0 },                             // forward
            new int[] { 0, 0x75 },                          // F6  repeat (like CD-ORD)
            new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 },
            new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { 0, 0 }, new int[] { MOD_CTRL | MOD_ALT, 0x48 } /* hide: Ctrl+Alt+H */ };

        public static int[] Default(string id) { int i = Array.IndexOf(Ids, id); return new int[] { Defaults[i][0], Defaults[i][1] }; }

        public static void FillDefaults(Settings s)
        {
            foreach (string id in Ids)
            {
                if (s.Keys.ContainsKey(id)) continue;
                int[] d = Default(id);
                if (!s.CdordKeys && (id == "read" || id == "pause" || id == "stop")) d = new int[] { 0, 0 };
                s.Keys[id] = d;
            }
        }

        public static string Describe(int mods, int vk)
        {
            if (vk == 0) return "(none)";
            StringBuilder sb = new StringBuilder();
            if ((mods & MOD_CTRL) != 0) sb.Append("Ctrl + ");
            if ((mods & MOD_ALT) != 0) sb.Append("Alt + ");
            if ((mods & MOD_SHIFT) != 0) sb.Append("Shift + ");
            sb.Append(KeyName(vk));
            return sb.ToString();
        }

        static string KeyName(int vk)
        {
            Keys k = (Keys)vk;
            switch (k)
            {
                case System.Windows.Forms.Keys.Space: return "Space";
                case System.Windows.Forms.Keys.Return: return "Enter";
                case System.Windows.Forms.Keys.Pause: return "Pause";
                case System.Windows.Forms.Keys.Prior: return "Page Up";
                case System.Windows.Forms.Keys.Next: return "Page Down";
                case System.Windows.Forms.Keys.Left: return "Left arrow";
                case System.Windows.Forms.Keys.Right: return "Right arrow";
                case System.Windows.Forms.Keys.Up: return "Up arrow";
                case System.Windows.Forms.Keys.Down: return "Down arrow";
                case System.Windows.Forms.Keys.Oemplus: return "+";
                case System.Windows.Forms.Keys.OemMinus: return "-";
                case System.Windows.Forms.Keys.Add: return "Num +";
                case System.Windows.Forms.Keys.Subtract: return "Num -";
            }
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            return k.ToString();
        }
    }
}
