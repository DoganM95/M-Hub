using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MCHub
{
    /// <summary>
    /// The M.O.U.S.9's buttons 6-12 and DPI. Windows' mouse driver passes on buttons 1-5 only, so MCHubFilter (see Driver), a user-mode filter on the
    /// mouse's Bluetooth connection, copies the button bits to the vendor channel, where Input reads them. The sensor's DPI is fixed, so the filter
    /// also scales the mouse's movement to the DPI M Hub sends it. Set up once per PC, as administrator.
    /// </summary>
    static class Filter
    {
        const string HardwareId = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&010738_PID&1715";
        static readonly string[] Files = { "MCHubFilter.dll", "mchubfilter.inf", "mchubfilter.cat", "mchub-driver.cer" };
        static readonly string[] Retired = { "2919D4D788AF91702F6E4930FA5CB59A782E1498" }; // certificates of earlier versions, whose keys are gone too
        static readonly Version WithDpi = new Version(1, 1);
        public const int SensorDpi = 990; // the M.O.U.S.9's own, which the mouse cannot change

        public static bool For(Device d) => d.Id == "MOUS9";

        /// <summary>The version of the driver the mouse uses on this PC, or null if it uses only Windows' own.</summary>
        public static Version Installed
        {
            get
            {
                Version v = null;
                using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHLEDevice"); if (all == null) return null;
                foreach (var n in all.GetSubKeyNames().Where(n => n.StartsWith(HardwareId.Substring(12), StringComparison.OrdinalIgnoreCase)))
                    using (var dev = all.OpenSubKey(n))
                        foreach (var i in dev.GetSubKeyNames())
                            using (var inst = dev.OpenSubKey(i))
                            using (var c = inst?.GetValue("Driver") is string d ? Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + d) : null)
                                // "MC Hub": the provider in the signed driver package, named before the app was renamed M Hub
                                if (c?.GetValue("ProviderName") as string == "MC Hub" && Version.TryParse(c.GetValue("DriverVersion") as string, out var x) && (v == null || x > v)) v = x;
                return v;
            }
        }
        /// <summary>The driver is set up and new enough for DPI.</summary>
        public static bool Current => Installed is Version v && v >= WithDpi;

        /// <summary>Runs "MHub.exe --filter install|remove" as administrator; Windows asks first. Returns what went wrong, or null.</summary>
        public static string Elevate(bool install)
        {
            int code;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--filter " + (install ? "install" : "remove")) { UseShellExecute = true, Verb = "runas" });
                p.WaitForExit(); code = p.ExitCode;
            }
            catch (Win32Exception) { return "Nothing was changed, as Windows did not get permission."; }
            return code == 0 ? null : code == 3010 ? "Done. Restart Windows to finish." : code == unchecked((int)0xE000020B) ? "Connect the mouse to this PC first, then try again." : $"That did not work: {new Win32Exception(code).Message} (0x{code:X8})";
        }

        /// <summary>The elevated half. Returns 0 or the Windows error code.</summary>
        public static int Run(bool install)
        {
            try
            {
                var asm = typeof(Filter).Assembly; byte[] Res(string f) { using var s = asm.GetManifestResourceStream("Driver/" + f); var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
                var cert = new X509Certificate2(Res("mchub-driver.cer"));
                if (install)
                {
                    var ver = Encoding.ASCII.GetString(Res("mchubfilter.inf")).Split('\n').First(l => l.StartsWith("DriverVer")).Trim();
                    var old = Packages().Where(f => !File.ReadAllText(f).Contains(ver)).ToList(); // earlier versions
                    var dir = Path.Combine(Path.GetTempPath(), "MCHubFilter-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
                    try
                    {
                        foreach (var f in Files) File.WriteAllBytes(Path.Combine(dir, f), Res(f));
                        Trust(cert, true); // its private key was deleted right after signing, so it vouches for this driver only
                        if (!UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, HardwareId, Path.Combine(dir, "mchubfilter.inf"), 1, out bool reboot)) { int e = Marshal.GetLastWin32Error(); Trust(cert, false); return e; } // 1: even though Windows' own driver is already in place
                        if (reboot) return 3010; // the earlier version is still in use until then
                        foreach (var f in old) DiUninstallDriver(IntPtr.Zero, f, 0, out _); // replaced, so no device uses it
                        Untrust(Retired);
                        return 0;
                    }
                    finally { Directory.Delete(dir, true); } // Windows keeps its own copy in the driver store
                }
                else
                {
                    bool restart = false;
                    foreach (var inf in Packages())
                    {
                        if (!DiUninstallDriver(IntPtr.Zero, inf, 0, out bool reboot)) return Marshal.GetLastWin32Error(); // the mouse goes back to Windows' own driver
                        restart |= reboot;
                    }
                    Trust(cert, false); Untrust(Retired);
                    return restart ? 3010 : 0;
                }
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is System.Security.Cryptography.CryptographicException) { return x.HResult; }
        }

        // Every version of the driver in Windows' driver store, as Windows names their copies of mchubfilter.inf.
        static string[] Packages() => Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"), "oem*.inf").Where(f => File.ReadAllText(f).Contains("MCHubFilter.dll")).ToArray();

        static readonly StoreName[] Stores = { StoreName.Root, StoreName.TrustedPublisher };
        static void Trust(X509Certificate2 c, bool add)
        {
            foreach (var n in Stores) using (var s = new X509Store(n, StoreLocation.LocalMachine)) { s.Open(OpenFlags.ReadWrite); if (add) s.Add(c); else s.Remove(c); }
        }
        static void Untrust(string[] thumbprints)
        {
            foreach (var n in Stores) using (var s = new X509Store(n, StoreLocation.LocalMachine)) { s.Open(OpenFlags.ReadWrite); foreach (var t in thumbprints) s.RemoveRange(s.Certificates.Find(X509FindType.FindByThumbprint, t, false)); }
        }

        // ---------- DPI ----------
        static readonly object sending = new object();
        /// <summary>The DPI the M.O.U.S.9 should move at; 0 leaves the sensor's own. Send passes it to the driver.</summary>
        public static volatile int Dpi;

        /// <summary>Hands Dpi to the driver. It forgets it when the mouse reconnects, so Input calls this again then.</summary>
        public static void Send()
        {
            lock (sending)
            {
                var d = Device.All.FirstOrDefault(For); if (d == null || !Current) return; // an older driver would pass the report on to the mouse
                var paths = Native.HidPaths().Where(d.Matches).ToList(); string Col(string c) => paths.FirstOrDefault(p => p.IndexOf(c, StringComparison.OrdinalIgnoreCase) > 0);
                var at = Col("col01") is string m ? Layout(m) : null; var vendor = Col(d.VendorChannel); if (at == null || vendor == null) return;
                using var h = Native.CreateFile(vendor, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (!h.IsInvalid) { var r = Report(Dpi, at); HidD_SetOutputReport(h, r, r.Length); }
            }
        }

        /// <summary>The vendor output report (FF) the driver keeps for itself: "MCH", the scale in thousandths, then where X and Y are.</summary>
        public static byte[] Report(int dpi, byte[] at)
        {
            int scale = dpi <= 0 ? 1000 : Math.Min(20000, (dpi * 1000 + SensorDpi / 2) / SensorDpi);
            return new byte[] { 0xFF, (byte)'M', (byte)'C', (byte)'H', (byte)scale, (byte)(scale >> 8), at[0], at[1], at[2], 0 };
        }

        /// <summary>Where X and Y start in report F1 after its id, and their size in bits, from Windows' reading of the mouse's report description.</summary>
        static byte[] Layout(string mouse)
        {
            using var h = Native.CreateFile(mouse, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // no access needed, and Windows holds the mouse itself
            if (h.IsInvalid || !HidD_GetPreparsedData(h, out var pd)) return null;
            try
            {
                var caps = new short[32]; HidP_GetCaps(pd, caps); int len = caps[2]; // InputReportByteLength
                int[] Field(ushort usage) // sets every bit of the value in an empty report and sees which ones they are
                {
                    var r = new byte[Math.Max(len, 9)]; r[0] = 0xF1;
                    if (HidP_SetUsageValue(0, 1, 0, usage, uint.MaxValue, pd, r, len) != 0x110000) return null;
                    ulong v = BitConverter.ToUInt64(r, 1); if (v == 0) return null;
                    int bit = 0, n = 0; while ((v >> bit & 1) == 0) bit++; while (bit + n < 64 && (v >> (bit + n) & 1) != 0) n++;
                    return new[] { bit, n };
                }
                var x = Field(0x30); var y = Field(0x31);
                return x != null && y != null && x[1] == y[1] && x[1] >= 2 ? new[] { (byte)x[0], (byte)y[0], (byte)x[1] } : null;
            }
            finally { HidD_FreePreparsedData(pd); }
        }

        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parent, string hardwareId, string infPath, int flags, out bool reboot);
        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DiUninstallDriver(IntPtr parent, string infPath, int flags, out bool reboot);
        [DllImport("hid")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pd);
        [DllImport("hid")] static extern bool HidD_FreePreparsedData(IntPtr pd);
        [DllImport("hid")] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] report, int length);
        [DllImport("hid")] static extern int HidP_GetCaps(IntPtr pd, [Out] short[] caps);
        [DllImport("hid")] static extern int HidP_SetUsageValue(int type, ushort page, ushort collection, ushort usage, uint value, IntPtr pd, byte[] report, int length);
    }
}
