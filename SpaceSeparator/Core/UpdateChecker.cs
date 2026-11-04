using System;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

namespace SpaceSeparator.Core
{
    internal class UpdateInfo
    {
        public string Version { get; set; }
        public string DownloadUrl { get; set; }
        public string ReleaseNotes { get; set; }
    }

    /// <summary>
    /// Background version check against the version.json published in the public
    /// repository. No JSON library dependency (hand-rolled string scan), never
    /// throws into Revit, and the result is only ever surfaced as a clickable
    /// banner — nothing is downloaded or installed on the user's behalf.
    /// </summary>
    internal static class UpdateChecker
    {
        private const string VersionUrl =
            "https://raw.githubusercontent.com/ioavant/SpaceSeparator/main/version.json";

        // HttpClient rather than WebClient: WebClient is obsolete on .NET 8
        // (SYSLIB0014) and would fail the zero-warning bar in the net8 build.
        // One instance for the process, as the class is designed to be used.
        private static readonly HttpClient Http = CreateClient();

        public static UpdateInfo AvailableUpdate { get; private set; }

        public static void CheckInBackground()
        {
            // TES builds are handed out internally and have no public release feed
            // to poll, so the check never leaves the machine there.
            if (!Brand.UpdateCheckEnabled) return;

            Task.Run(() =>
            {
                try { DoCheck(); }
                catch { /* offline, repository not published yet, … — ignore */ }
            });
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.Add("User-Agent", "SpaceSeparator-UpdateChecker/1.0");
            return client;
        }

        private static void DoCheck()
        {
            // Already on a background thread, so blocking here costs nothing that
            // the synchronous call it replaces did not.
            string json = Http.GetStringAsync(VersionUrl).GetAwaiter().GetResult();

            UpdateInfo info = ParseJson(json);
            if (info == null || info.Version == null) return;

            Version current = Assembly.GetExecutingAssembly().GetName().Version;
            Version remote;
            if (Version.TryParse(info.Version, out remote) && remote > current)
                AvailableUpdate = info;
        }

        /// <summary>
        /// Minimal value extractor — a flat three-key object does not justify a
        /// JSON dependency inside a Revit add-in.
        /// </summary>
        private static UpdateInfo ParseJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            return new UpdateInfo
            {
                Version = ExtractString(json, "version"),
                DownloadUrl = ExtractString(json, "downloadUrl"),
                ReleaseNotes = ExtractString(json, "releaseNotes")
            };
        }

        private static string ExtractString(string json, string key)
        {
            string marker = "\"" + key + "\"";
            int i = json.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;

            int colon = json.IndexOf(':', i + marker.Length);
            if (colon < 0) return null;

            int q1 = json.IndexOf('"', colon + 1);
            if (q1 < 0) return null;
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;

            return json.Substring(q1 + 1, q2 - q1 - 1);
        }

        /// <summary>Banner text for a newer published version, or null when there is none.</summary>
        public static string BannerText()
        {
            UpdateInfo update = AvailableUpdate;
            if (update == null) return null;

            string text = "Version " + update.Version + " is available — click to download.";
            if (!string.IsNullOrEmpty(update.ReleaseNotes))
                text += "  (" + update.ReleaseNotes + ")";
            return text;
        }

        public static void OpenDownloadPage()
        {
            UpdateInfo update = AvailableUpdate;
            if (update == null || string.IsNullOrEmpty(update.DownloadUrl)) return;

            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(update.DownloadUrl)
                    { UseShellExecute = true });
            }
            catch
            {
                /* no browser or a bad URL — nothing useful to say about it */
            }
        }

        /// <summary>Running version, for the window title.</summary>
        public static string CurrentVersion()
        {
            Version version = Assembly.GetExecutingAssembly().GetName().Version;
            return version == null
                ? string.Empty
                : "v" + version.Major + "." + version.Minor + "." + version.Build;
        }
    }
}
