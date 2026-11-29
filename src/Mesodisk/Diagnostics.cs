// Mesodisk - diagnostics log used for the Debug report tab.
// Everything Mesodisk does to a disk is recorded here so a failure can be pasted and diagnosed.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Mesodisk
{
    internal static class Diag
    {
        private static readonly object sync = new object();
        private static readonly List<string> session = new List<string>();
        private static List<string> job = new List<string>();
        private static string jobTitle = "";
        private const int MaxSessionLines = 400;

        public static readonly DateTime Started = DateTime.Now;

        public static void Add(string category, string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + category + "] " + (message ?? "");
            lock (sync)
            {
                session.Add(line);
                if (session.Count > MaxSessionLines)
                {
                    session.RemoveRange(0, session.Count - MaxSessionLines);
                }

                job.Add(line);
            }
        }

        // Multi-line block (diskpart script/output, report sections), indented under a header line.
        public static void Block(string category, string header, string text)
        {
            StringBuilder b = new StringBuilder(header);
            foreach (string l in (text ?? "").Replace("\r", "").TrimEnd().Split('\n'))
            {
                b.Append("\r\n        | ").Append(l);
            }

            Add(category, b.ToString());
        }

        public static void Error(string category, string context, Exception ex)
        {
            Add(category, "EXCEPTION in " + context + ": " + (ex == null ? "(null)" : ex.ToString()));
        }

        public static void BeginJob(string title)
        {
            lock (sync)
            {
                job = new List<string>();
                jobTitle = title;
            }
        }

        public static string JobLog()
        {
            lock (sync)
            {
                return "== Job: " + jobTitle + " ==\r\n" + String.Join("\r\n", job.ToArray());
            }
        }

        public static string SessionTail(int lines)
        {
            lock (sync)
            {
                int start = Math.Max(0, session.Count - lines);
                return String.Join("\r\n", session.GetRange(start, session.Count - start).ToArray());
            }
        }

        public static string Environment()
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine("Mesodisk:        " + System.Windows.Forms.Application.ProductVersion + "  (" + typeof(Diag).Assembly.Location + ")");
            b.AppendLine("Windows:         " + WindowsVersion());
            b.AppendLine(".NET Framework:  " + DotNetRelease() + "  (CLR " + System.Environment.Version + ")");
            b.AppendLine("64-bit OS/proc:  " + System.Environment.Is64BitOperatingSystem + " / " + System.Environment.Is64BitProcess);
            b.AppendLine("Culture:         " + CultureInfo.CurrentCulture.Name + " / UI " + CultureInfo.CurrentUICulture.Name);
            b.AppendLine("Session started: " + Started.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            return b.ToString();
        }

        private static string WindowsVersion()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        return Convert.ToString(key.GetValue("ProductName")) + " " + Convert.ToString(key.GetValue("DisplayVersion")) +
                            " (build " + Convert.ToString(key.GetValue("CurrentBuild")) + "." + Convert.ToString(key.GetValue("UBR")) + ")";
                    }
                }
            }
            catch
            {
            }

            return System.Environment.OSVersion.VersionString;
        }

        private static string DotNetRelease()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (key != null)
                    {
                        return "release " + Convert.ToString(key.GetValue("Release")) + " (" + Convert.ToString(key.GetValue("Version")) + ")";
                    }
                }
            }
            catch
            {
            }

            return "unknown";
        }

        public static string DescribeDisk(DiskInfo d)
        {
            if (d == null)
            {
                return "(none)";
            }

            return "Disk " + d.Number.ToString(CultureInfo.InvariantCulture) +
                " | " + d.FriendlyName +
                " | serial '" + d.SerialNumber + "'" +
                " | size " + d.Size.ToString(CultureInfo.InvariantCulture) + " (" + DiskService.FormatBytes(d.Size) + ")" +
                " | bus " + d.BusType +
                " | style " + d.PartitionStyle +
                " | boot " + d.IsBoot + " system " + d.IsSystem + " readonly " + d.IsReadOnly + " offline " + d.IsOffline +
                " | health " + d.HealthStatusText + "/" + d.OperationalStatusText +
                " | api " + d.Source +
                " | key " + DiskService.GetDiskKey(d);
        }

        public static string DescribeVolume(VolumeSummary v)
        {
            if (v == null)
            {
                return "(none)";
            }

            return "letter '" + v.DriveLetter + "' ready " + v.Ready + " fs '" + v.FileSystem + "' label '" + v.Label +
                "' total " + v.TotalBytes.ToString(CultureInfo.InvariantCulture) + " free " + v.FreeBytes.ToString(CultureInfo.InvariantCulture) +
                " partitions-with-letters " + v.VolumeCount.ToString(CultureInfo.InvariantCulture);
        }

        // Saves text under %LOCALAPPDATA%\Mesodisk\logs and returns the path (or "" on failure).
        public static string Save(string text, string name)
        {
            try
            {
                string folder = LogFolder();
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, name);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                return path;
            }
            catch
            {
                return "";
            }
        }

        // Windows System event log entries about disks/USB/storage since a time (resets, surprise removals, VDS errors).
        public static string SystemEvents(DateTime since)
        {
            StringBuilder b = new StringBuilder();
            string[] interesting = { "disk", "usb", "uasp", "stor", "partmgr", "volmgr", "kernel-pnp", "ntfs", "exfat", "fastfat", "vds", "virtual disk", "volsnap", "kernel-power" };
            try
            {
                using (System.Diagnostics.EventLog log = new System.Diagnostics.EventLog("System"))
                {
                    int count = log.Entries.Count;
                    List<string> lines = new List<string>();
                    for (int i = count - 1; i >= 0 && lines.Count < 60; i--)
                    {
                        System.Diagnostics.EventLogEntry entry;
                        try { entry = log.Entries[i]; } catch { continue; }
                        if (entry.TimeGenerated < since)
                        {
                            break;
                        }

                        string source = (entry.Source ?? "").ToLowerInvariant();
                        bool match = false;
                        foreach (string word in interesting)
                        {
                            if (source.Contains(word)) { match = true; break; }
                        }

                        if (!match)
                        {
                            continue;
                        }

                        string message = (entry.Message ?? "").Replace("\r", " ").Replace("\n", " ");
                        if (message.Length > 300)
                        {
                            message = message.Substring(0, 300) + "…";
                        }

                        lines.Add(entry.TimeGenerated.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + entry.EntryType + " " + entry.Source +
                            " id " + (entry.InstanceId & 0xFFFF).ToString(CultureInfo.InvariantCulture) + ": " + message);
                    }

                    lines.Reverse();
                    b.Append(lines.Count == 0 ? "(no disk/USB/storage events since " + since.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ")" : String.Join("\r\n", lines.ToArray()));
                }
            }
            catch (Exception ex)
            {
                b.Append("Could not read the System event log: " + ex.Message);
            }

            return b.ToString();
        }

        public static string LogFolder()
        {
            return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Mesodisk", "logs");
        }
    }
}
