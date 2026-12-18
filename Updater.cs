using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MCHub
{
    /// <summary>
    /// Updates M Hub from the latest release on GitHub, only when the user switched that on or asks for it: otherwise M Hub never goes online.
    /// The release's MHub-x.y.z.zip must match the SHA-256 GitHub lists for it and hold an MHub.exe of that version. Windows lets a running exe be
    /// renamed, so the running file becomes MHub.old.exe, the new one takes its name, and App restarts into it while the user is away.
    /// </summary>
    static class Updater
    {
        public const string Repo = "DoganM95/M-Hub";
        public static readonly string Exe = typeof(Updater).Assembly.Location; // where this copy started; the name stays even after the file is renamed
        public static readonly Version Mine = Three(typeof(Updater).Assembly.GetName().Version);
        public static string Status { get; private set; }  // the last thing that happened, for Settings
        public static Release Available { get; private set; } // newer than this copy
        public static bool Ready { get; private set; }        // the new version is in place; a restart starts it
        public static bool Busy { get; private set; }
        public static event Action Changed;

        public class Release { public Version Version; public string Url, Sha256; }
        class Json { public string tag_name { get; set; } public List<Asset> assets { get; set; } }
        class Asset { public string name { get; set; } public string browser_download_url { get; set; } public string digest { get; set; } }

        static Version Three(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        static void Say(string s) { Status = s; Changed?.Invoke(); }
        static WebClient Web() { var w = new WebClient { Encoding = Encoding.UTF8 }; w.Headers[HttpRequestHeader.UserAgent] = "M-Hub-updater"; return w; }

        /// <summary>A release from GitHub's API: its version, and the zip with M Hub in it. Null when it has none.</summary>
        public static Release Parse(string json)
        {
            var r = new JavaScriptSerializer().Deserialize<Json>(json);
            if (r?.tag_name == null || !Version.TryParse(r.tag_name.TrimStart('v'), out var v)) return null;
            var zip = r.assets?.FirstOrDefault(a => a.name == $"MHub-{v}.zip");
            return zip?.browser_download_url == null ? null : new Release { Version = Three(v), Url = zip.browser_download_url, Sha256 = zip.digest != null && zip.digest.StartsWith("sha256:") ? zip.digest.Substring(7) : null };
        }

        /// <summary>Puts the release's MHub.exe in place of exe; the running file becomes &lt;name&gt;.old.exe. Returns what went wrong, or null.</summary>
        public static string Install(byte[] zip, Release r, string exe)
        {
            if (r.Sha256 != null) using (var h = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(h.ComputeHash(zip)).Replace("-", ""), r.Sha256, StringComparison.OrdinalIgnoreCase)) return "The download does not match the checksum GitHub lists for it, so it was not installed.";
            string dir = Path.GetDirectoryName(exe), name = Path.GetFileNameWithoutExtension(exe), fresh = Path.Combine(dir, name + ".new.exe"), old = null;
            try
            {
                old = Aside(dir, name);
                using (var a = new ZipArchive(new MemoryStream(zip)))
                {
                    var e = a.Entries.FirstOrDefault(x => x.FullName == "MHub.exe"); if (e == null) return "The release has no MHub.exe in it.";
                    using (var from = e.Open()) using (var to = File.Create(fresh)) from.CopyTo(to);
                }
                var info = FileVersionInfo.GetVersionInfo(fresh);
                if (info.ProductName != "M Hub" || !Version.TryParse(info.FileVersion, out var fv) || Three(fv) != r.Version) { File.Delete(fresh); return "The release holds a different program or version, so it was not installed."; }
                File.Move(exe, old); File.Move(fresh, exe); return null;
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is InvalidDataException)
            {
                try { File.Delete(fresh); if (old != null && !File.Exists(exe) && File.Exists(old)) File.Move(old, exe); } catch (Exception y) when (y is IOException || y is UnauthorizedAccessException) { }
                return "M Hub could not replace its file: " + x.Message;
            }
        }
        /// <summary>A free name for the file being replaced: MHub.old.exe, or MHub.old2.exe and on while an earlier one can't be removed yet,
        /// because it still runs on another PC that shares the folder, or OneDrive holds it.</summary>
        static string Aside(string dir, string name)
        {
            for (int i = 1; ; i++)
            {
                var p = Path.Combine(dir, name + ".old" + (i > 1 ? i.ToString() : "") + ".exe");
                try { File.Delete(p); return p; } catch (Exception x) when ((x is IOException || x is UnauthorizedAccessException) && i < 9) { }
            }
        }

        /// <summary>Looks for a newer release, and with install set puts it in place. Never throws; Status says how it went.</summary>
        public static async Task Check(bool install)
        {
            if (Busy || Ready) return; Busy = true; Say("Checking for updates…");
            try
            {
                Release r; using (var w = Web()) { w.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json"; r = Parse(await w.DownloadStringTaskAsync($"https://api.github.com/repos/{Repo}/releases/latest")); }
                if (r == null || r.Version <= Mine) { Available = null; Say("Up to date."); return; }
                Available = r;
                if (!install) { Say($"Version {r.Version} is available."); return; }
                if (Version.TryParse(FileVersionInfo.GetVersionInfo(Exe).FileVersion, out var disk) && Three(disk) >= r.Version) { Ready = true; Say($"Version {r.Version} is already in M Hub's folder, from another PC that shares it."); return; }
                Say($"Downloading version {r.Version}…");
                byte[] zip; using (var w = Web()) zip = await w.DownloadDataTaskAsync(r.Url);
                var problem = await Task.Run(() => Install(zip, r, Exe));
                if (problem != null) { App.Log("Update: " + problem); Say(problem); return; }
                Ready = true; Say($"Version {r.Version} is installed. M Hub restarts into it once you have been away from the PC for two minutes.");
            }
            catch (Exception x) when (x is WebException || x is InvalidOperationException || x is ArgumentException || x is IOException)
            {
                App.Log("Update: " + x.Message); Say("GitHub could not be reached: " + x.Message);
            }
            finally { Busy = false; Changed?.Invoke(); }
        }

        /// <summary>Deletes the copies earlier updates replaced, once they have ended. One still running on another PC stays until a later start.</summary>
        public static void CleanUp() => Task.Run(async () =>
        {
            for (int i = 0; i < 30; i++)
            {
                var left = Directory.GetFiles(Path.GetDirectoryName(Exe), Path.GetFileNameWithoutExtension(Exe) + ".old*.exe");
                foreach (var f in left) try { File.Delete(f); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { }
                if (!left.Any(File.Exists)) return; await Task.Delay(1000);
            }
        });
    }
}
