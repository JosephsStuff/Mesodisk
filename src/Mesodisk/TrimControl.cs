// Mesodisk - optional "Skip TRIM" while formatting.
// Some USB SSD enclosures stop responding when Windows sends a whole-volume TRIM during a quick
// format, and Windows then resets the USB device (UASPStor event 129). Windows has no per-format
// switch, so this temporarily sets "fsutil behavior set DisableDeleteNotify 1" and restores the
// previous value afterwards. A marker file makes sure the value is restored after a crash.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Mesodisk
{
    internal static class TrimControl
    {
        private static string MarkerPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mesodisk", "trim-restore.txt");
        }

        private static string Fsutil()
        {
            return Path.Combine(Environment.SystemDirectory, "fsutil.exe");
        }

        // Current NTFS DisableDeleteNotify value (0 = TRIM on, 1 = TRIM off), or null if unreadable.
        public static int? Query()
        {
            string output = Run("behavior query DisableDeleteNotify");
            Match match = Regex.Match(output, @"NTFS\s+DisableDeleteNotify\s*=\s*(\d)", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                match = Regex.Match(output, @"DisableDeleteNotify\s*=\s*(\d)", RegexOptions.IgnoreCase);
            }

            return match.Success ? (int?)Int32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        }

        // Turns TRIM off for the format. Returns a note for the results screen.
        public static string DisableForFormat()
        {
            int? current = Query();
            if (!current.HasValue)
            {
                return "Skip TRIM: could not read the Windows TRIM setting, so it was left unchanged.";
            }

            if (current.Value != 0)
            {
                Diag.Add("trim", "DisableDeleteNotify is already " + current.Value.ToString(CultureInfo.InvariantCulture) + "; nothing to change.");
                return "Skip TRIM: Windows TRIM was already off.";
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath()));
                File.WriteAllText(MarkerPath(), "0");
            }
            catch (Exception ex)
            {
                Diag.Error("trim", "writing restore marker", ex);
                return "Skip TRIM: could not save the restore marker, so the Windows TRIM setting was left unchanged.";
            }

            Run("behavior set DisableDeleteNotify 1");
            int? now = Query();
            Diag.Add("trim", "TRIM turned off for the format (DisableDeleteNotify now " + (now.HasValue ? now.Value.ToString(CultureInfo.InvariantCulture) : "?") + ").");
            return now == 1 ? "Skip TRIM: Windows TRIM was turned off during the format and turned back on afterwards." : "Skip TRIM: Windows did not accept the TRIM setting change.";
        }

        // Puts the setting back if Mesodisk changed it (also called at startup after a crash).
        public static void RestoreIfNeeded(string reason)
        {
            string marker = MarkerPath();
            if (!File.Exists(marker))
            {
                return;
            }

            string original = "0";
            try { original = File.ReadAllText(marker).Trim(); } catch { }
            if (original != "0" && original != "1")
            {
                original = "0";
            }

            Run("behavior set DisableDeleteNotify " + original);
            int? now = Query();
            Diag.Add("trim", "Restored Windows TRIM setting (" + reason + "): DisableDeleteNotify now " + (now.HasValue ? now.Value.ToString(CultureInfo.InvariantCulture) : "?") + ".");
            if (now.HasValue && now.Value.ToString(CultureInfo.InvariantCulture) == original)
            {
                try { File.Delete(marker); } catch { }
            }
        }

        private static string Run(string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(Fsutil(), arguments);
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (Process process = Process.Start(info))
                {
                    string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                    process.WaitForExit(30000);
                    Diag.Block("trim", "fsutil " + arguments + " (exit " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + "):", output);
                    return output;
                }
            }
            catch (Exception ex)
            {
                Diag.Error("trim", "fsutil " + arguments, ex);
                return "";
            }
        }
    }
}
