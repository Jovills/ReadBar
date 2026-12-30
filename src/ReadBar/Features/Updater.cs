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
    /// Keeps the ReadBar folder the same as the newest version on GitHub.
    /// update.txt lists every file with its SHA-256; only files that changed are downloaded,
    /// each one is checked before it is used, and the running program is swapped by renaming.
    static class Updater
    {
        public static string Base = "https://raw.githubusercontent.com/Jovills/ReadBar/main/ReadBar/";
        const string ManifestName = "update.txt";
        public const string NewSuffix = ".rbnew", OldSuffix = ".rbold";

        public class Item { public string Hash, Path; public long Size; }

        public static string Dir { get { return System.IO.Path.GetDirectoryName(Application.ExecutablePath); } }

        public static Dictionary<string, Item> Parse(string text, out string version)
        {
            version = "";
            Dictionary<string, Item> d = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            if (text == null) return d;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("version=")) { version = line.Substring(8).Trim(); continue; }
                string[] f = line.Split(new char[] { ' ' }, 3);
                long size;
                if (f.Length == 3 && f[0].Length == 64 && long.TryParse(f[1], out size))
                {
                    Item it = new Item(); it.Hash = f[0].ToLowerInvariant(); it.Size = size; it.Path = f[2].Trim();
                    if (it.Path.Contains("..") || System.IO.Path.IsPathRooted(it.Path)) continue;   // never write outside the folder
                    d[it.Path] = it;
                }
            }
            return d;
        }

        public static string LocalManifestText()
        {
            string p = System.IO.Path.Combine(Dir, ManifestName);
            try { return File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : null; } catch { return null; }
        }

        public static string LocalVersion()
        {
            string v; Parse(LocalManifestText(), out v);
            return v.Length > 0 ? v : "(unknown)";
        }

        static string Local(string rel) { return System.IO.Path.Combine(Dir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)); }

        static HttpWebResponse Get(string url)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = 30000; r.ReadWriteTimeout = 60000;
            r.UserAgent = "ReadBar-updater";
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return (HttpWebResponse)r.GetResponse();
        }

        static string Hash(string file)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = File.OpenRead(file))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// The update waiting to be installed (files already downloaded and checked).
        public class Pending { public string ManifestText, Version; public List<Item> Changed = new List<Item>(); public List<string> Removed = new List<string>(); }

        /// Looks for a newer version and downloads the changed files next to the old ones (*.rbnew).
        /// Returns null when ReadBar is already up to date.
        public static Pending CheckAndDownload()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string remoteText;
            // Ask GitHub for the newest commit, then read the files of exactly that commit.
            // Those addresses never change, so GitHub's 5-minute cache can't give us an old version.
            string baseUrl = Base;
            try
            {
                HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/Jovills/ReadBar/commits/main");
                r.Timeout = 10000; r.UserAgent = "ReadBar-updater"; r.Accept = "application/vnd.github.sha";
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                {
                    string sha = sr.ReadToEnd().Trim();
                    if (System.Text.RegularExpressions.Regex.IsMatch(sha, "^[0-9a-f]{40}$") && Base.Contains("/main/"))
                        baseUrl = Base.Replace("/main/", "/" + sha + "/");
                }
            }
            catch (Exception ex) { Log.Write("Update: could not ask GitHub for the newest commit (" + ex.Message + "), using main."); }
            using (HttpWebResponse resp = Get(baseUrl + ManifestName + "?t=" + DateTime.UtcNow.Ticks))
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                remoteText = sr.ReadToEnd();
            string rv, lv;
            Dictionary<string, Item> remote = Parse(remoteText, out rv);
            Dictionary<string, Item> local = Parse(LocalManifestText(), out lv);
            if (remote.Count == 0) throw new Exception("The update list on GitHub could not be read.");

            Pending p = new Pending(); p.ManifestText = remoteText; p.Version = rv;
            foreach (Item it in remote.Values)
            {
                Item li;
                string path = Local(it.Path);
                bool same = local.TryGetValue(it.Path, out li) && li.Hash == it.Hash && File.Exists(path) && new FileInfo(path).Length == it.Size;
                if (!same) p.Changed.Add(it);
            }
            foreach (string old in local.Keys) if (!remote.ContainsKey(old)) p.Removed.Add(old);
            if (p.Changed.Count == 0 && p.Removed.Count == 0)
            {
                if (lv != rv) WriteManifest(remoteText);
                return null;
            }

            foreach (Item it in p.Changed)
            {
                string target = Local(it.Path);
                string tmp = target + NewSuffix;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                // already downloaded earlier and still correct?
                if (File.Exists(tmp) && new FileInfo(tmp).Length == it.Size && Hash(tmp) == it.Hash) continue;
                using (HttpWebResponse resp = Get(baseUrl + Uri.EscapeUriString(it.Path) + "?v=" + it.Hash.Substring(0, 12)))
                using (Stream src = resp.GetResponseStream())
                using (FileStream dst = File.Create(tmp))
                    src.CopyTo(dst);
                if (Hash(tmp) != it.Hash)
                {
                    try { File.Delete(tmp); } catch { }
                    throw new Exception("A downloaded file was not correct (" + it.Path + "). Will try again later.");
                }
            }
            Log.Write("Update " + rv + " downloaded: " + p.Changed.Count + " file(s) changed, " + p.Removed.Count + " removed.");
            return p;
        }

        static void WriteManifest(string text)
        {
            File.WriteAllText(System.IO.Path.Combine(Dir, ManifestName), text, new UTF8Encoding(false));
        }

        /// Swaps in the downloaded files. Files in use (like ReadBar.exe itself) are renamed out of the way.
        public static void Apply(Pending p)
        {
            foreach (Item it in p.Changed)
            {
                string target = Local(it.Path);
                MoveAside(target);
                File.Move(target + NewSuffix, target);
            }
            foreach (string rel in p.Removed)
            {
                string target = Local(rel);
                if (File.Exists(target)) MoveAside(target);
            }
            WriteManifest(p.ManifestText);
            Log.Write("Update " + p.Version + " installed.");
        }

        static void MoveAside(string target)
        {
            if (!File.Exists(target)) return;
            try { File.Delete(target); return; } catch { }
            string old = target + OldSuffix;
            try { if (File.Exists(old)) File.Delete(old); } catch { old = target + "." + DateTime.Now.Ticks + OldSuffix; }
            File.Move(target, old);
        }

        /// Deletes the old files left over from the last update (they were in use then).
        public static void CleanUp()
        {
            try
            {
                foreach (string f in Directory.GetFiles(Dir, "*" + OldSuffix, SearchOption.AllDirectories))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }
}
