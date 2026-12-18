using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace MCHub
{
    /// <summary>
    /// The M.O.U.S.9's buttons 6-12. Windows' mouse driver passes on buttons 1-5 only, so MCHubFilter (see Driver), a user-mode filter on the
    /// mouse's Bluetooth connection, copies the button bits to the vendor channel, where Input reads them. Set up once per PC, as administrator.
    /// </summary>
    static class Filter
    {
        const string HardwareId = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&010738_PID&1715";
        static readonly string[] Files = { "MCHubFilter.dll", "mchubfilter.inf", "mchubfilter.cat", "mchub-driver.cer" };

        public static bool For(Device d) => d.Id == "MOUS9";

        /// <summary>The filter is in the mouse's driver stack on this PC.</summary>
        public static bool Installed
        {
            get
            {
                using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHLEDevice"); if (all == null) return false;
                foreach (var n in all.GetSubKeyNames().Where(n => n.StartsWith(HardwareId.Substring(12), StringComparison.OrdinalIgnoreCase)))
                    using (var dev = all.OpenSubKey(n))
                        foreach (var i in dev.GetSubKeyNames())
                            using (var w = dev.OpenSubKey(i + @"\Device Parameters\WUDF"))
                                if ((w?.GetValue("DriverList") as string[])?.Contains("MCHubFilter") == true) return true;
                return false;
            }
        }

        /// <summary>Runs "MCHub.exe --filter install|remove" as administrator; Windows asks first. Returns what went wrong, or null.</summary>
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
                    var dir = Path.Combine(Path.GetTempPath(), "MCHubFilter-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
                    try
                    {
                        foreach (var f in Files) File.WriteAllBytes(Path.Combine(dir, f), Res(f));
                        Trust(cert, true); // its private key was deleted right after signing, so it vouches for this driver only
                        if (!UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, HardwareId, Path.Combine(dir, "mchubfilter.inf"), 1, out bool reboot)) { int e = Marshal.GetLastWin32Error(); Trust(cert, false); return e; } // 1: even though Windows' own driver is already in place
                        return reboot ? 3010 : 0;
                    }
                    finally { Directory.Delete(dir, true); } // Windows keeps its own copy in the driver store
                }
                else
                {
                    bool restart = false;
                    foreach (var inf in Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"), "oem*.inf").Where(f => File.ReadAllText(f).Contains("MCHubFilter.dll")))
                    {
                        if (!DiUninstallDriver(IntPtr.Zero, inf, 0, out bool reboot)) return Marshal.GetLastWin32Error(); // the mouse goes back to Windows' own driver
                        restart |= reboot;
                    }
                    Trust(cert, false);
                    return restart ? 3010 : 0;
                }
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is System.Security.Cryptography.CryptographicException) { return x.HResult; }
        }

        static void Trust(X509Certificate2 c, bool add)
        {
            foreach (var n in new[] { StoreName.Root, StoreName.TrustedPublisher })
                using (var s = new X509Store(n, StoreLocation.LocalMachine)) { s.Open(OpenFlags.ReadWrite); if (add) s.Add(c); else s.Remove(c); }
        }

        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parent, string hardwareId, string infPath, int flags, out bool reboot);
        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DiUninstallDriver(IntPtr parent, string infPath, int flags, out bool reboot);
    }
}
