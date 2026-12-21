using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickLauncher
{
    internal static class WebsiteLaunch
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(uint flags, uint query, string association, string extra,
            StringBuilder output, ref uint length);

        static string DefaultBrowser(string scheme)
        {
            uint length = 32768;
            var output = new StringBuilder((int)length);
            // ASSOCF_IS_PROTOCOL | ASSOCSTR_EXECUTABLE: honor each protocol's user association.
            return AssocQueryString(0x1000, 2, scheme, "open", output, ref length) == 0 ? output.ToString() : null;
        }

        internal static ProcessStartInfo LocalPageInfo(string page)
        {
            string browser = DefaultBrowser("https");
            if (string.IsNullOrEmpty(browser))
                return new ProcessStartInfo { FileName = Launcher.Normalize(page), UseShellExecute = true };
            return new ProcessStartInfo { FileName = browser, UseShellExecute = false,
                Arguments = "\"" + Launcher.Normalize(page).Replace("\"", "%22") + "\"" };
        }

        internal static ProcessStartInfo BatchInfo(string[] urls, Func<string, string> resolve)
        {
            if (urls.Length < 2 || urls.Any(url => !Launcher.IsWebsite(url) || !Launcher.Exists(url))) return null;
            // Local pages use the HTTPS browser, just as in LocalPageInfo.
            var browsers = urls.Select(url => Launcher.IsLocalPage(url) ? Uri.UriSchemeHttps : new Uri(url).Scheme)
                .Distinct().Select(resolve).ToArray();
            string executable = browsers[0];
            if (string.IsNullOrEmpty(executable)) return null;
            string name = Path.GetFileName(executable).ToLowerInvariant();
            if (name != "chrome.exe" && name != "msedge.exe" && name != "brave.exe"
                && name != "vivaldi.exe" && name != "chromium.exe") return null;
            if (browsers.Any(path => !string.Equals(path, executable, StringComparison.OrdinalIgnoreCase))) return null;
            string arguments = "--new-window " + string.Join(" ", urls.Select(url => "\"" + Launcher.Normalize(url).Replace("\"", "%22") + "\""));
            if (arguments.Length > 30000) return null;
            return new ProcessStartInfo { FileName = executable, Arguments = arguments,
                UseShellExecute = false, WindowStyle = ProcessWindowStyle.Normal,
                WorkingDirectory = Path.GetDirectoryName(executable) };
        }

        internal static bool TryOpen(string[] urls)
        {
            return TryOpen(urls, DefaultBrowser, StartAndCheck);
        }

        internal static bool TryOpen(string[] urls, Func<string, string> resolve, Func<ProcessStartInfo, bool> start)
        {
            var info = BatchInfo(urls, resolve);
            if (info == null) return false;
            return start(info);
        }

        static bool StartAndCheck(ProcessStartInfo info)
        {
            using (Process process = Process.Start(info))
            {
                if (process == null) return false;
                // Chrome forwards requests to an existing instance and then exits. A process
                // being created does not mean that the request was accepted successfully.
                if (!process.WaitForExit(1500))
                {
                    return true;
                }
                return process.ExitCode == 0;
            }
        }

        internal static int GroupLength(string[] paths, int[] delays, int start)
        {
            if (!Launcher.IsWebsite(paths[start])) return 1;
            int end = start + 1;
            while (end < paths.Length && delays[end] == delays[start] && Launcher.IsWebsite(paths[end])) end++;
            return end - start;
        }
    }

}
