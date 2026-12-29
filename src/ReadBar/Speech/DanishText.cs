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
    // Turns numbers and symbols into Danish words (the built-in Danish voice only knows letters)
    static class DanishText
    {
        static readonly string[] Small = { "nul", "en", "to", "tre", "fire", "fem", "seks", "syv", "otte", "ni", "ti",
            "elleve", "tolv", "tretten", "fjorten", "femten", "seksten", "sytten", "atten", "nitten" };
        static readonly string[] Tens = { "", "", "tyve", "tredive", "fyrre", "halvtreds", "tres", "halvfjerds", "firs", "halvfems" };

        public static string Words(long n)
        {
            if (n < 0) return "minus " + Words(-n);
            if (n < 20) return Small[n];
            if (n < 100) { long u = n % 10; return (u > 0 ? (u == 1 ? "en" : Small[u]) + "og" : "") + Tens[n / 10]; }
            if (n < 1000)
            {
                long h = n / 100, r = n % 100;
                return (h == 1 ? "et" : Words(h)) + " hundrede" + (r > 0 ? " og " + Words(r) : "");
            }
            if (n < 1000000)
            {
                long t = n / 1000, r = n % 1000;
                return (t == 1 ? "et" : Words(t)) + " tusind" + (r == 0 ? "" : r < 100 ? " og " + Words(r) : " " + Words(r));
            }
            if (n < 1000000000)
            {
                long m = n / 1000000, r = n % 1000000;
                return (m == 1 ? "en million" : Words(m) + " millioner") + (r == 0 ? "" : r < 100 ? " og " + Words(r) : " " + Words(r));
            }
            return Digits(n.ToString());
        }

        static string Digits(string d)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in d) if (char.IsDigit(c)) { if (sb.Length > 0) sb.Append(' '); sb.Append(Small[c - '0']); }
            return sb.ToString();
        }

        static string Number(Match m)
        {
            string intPart = m.Groups[1].Value, dec = m.Groups[2].Value;
            bool grouped = intPart.Contains(".");
            string digits = intPart.Replace(".", "");
            string res;
            long n;
            if (digits.Length > 9 || !long.TryParse(digits, out n)) res = Digits(digits);
            else if (!grouped && digits.Length == 4 && n >= 1100 && n <= 1999 && dec.Length == 0)
                res = Words(n / 100) + " hundrede" + (n % 100 > 0 ? " og " + Words(n % 100) : "");   // years: nitten hundrede og ...
            else if (digits.Length > 1 && digits[0] == '0') res = Digits(digits);                      // phone numbers, codes
            else res = Words(n);
            if (dec.Length > 1)
            {
                string d = dec.Substring(1);
                long dn;
                res += " komma " + (d.Length <= 2 && d[0] != '0' && long.TryParse(d, out dn) ? Words(dn) : Digits(d));
            }
            return " " + res + " ";
        }

        public static string Normalize(string t)
        {
            t = Regex.Replace(t, @"\bkr\.", "kroner");
            t = t.Replace("%", " procent ").Replace("&", " og ").Replace("+", " plus ").Replace("=", " lig med ")
                 .Replace("§", " paragraf ").Replace("€", " euro ").Replace("$", " dollar ").Replace("°", " grader ")
                 .Replace("/", " ").Replace("\"", "").Replace("“", "").Replace("”", "").Replace("„", "").Replace("«", "").Replace("»", "")
                 .Replace("–", ", ").Replace("—", ", ").Replace("…", ".");
            t = Regex.Replace(t, @"(\d{1,3}(?:\.\d{3})+|\d+)(,\d+)?", Number);
            t = Regex.Replace(t, @"\s+", " ").Trim();
            return t.ToLowerInvariant();
        }
    }
}
