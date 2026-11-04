using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// The window settings that outlive one run, kept per user in
    /// %APPDATA%\Vixeldorf\SpaceSeparator\settings.txt.
    ///
    /// Per user rather than per model on purpose: the transfer-grille families an
    /// office uses are the same from project to project, and that choice is the
    /// one that is tedious to make again. Everything that only means something
    /// inside one model — which links to trace, the rebuild mode, the highlight —
    /// is deliberately not saved.
    ///
    /// The format is plain key = value lines, so it can be read and fixed in a
    /// text editor, and an unreadable file is simply replaced by the defaults
    /// rather than reported: settings must never stop the add-in from opening.
    /// </summary>
    public sealed class UserSettings
    {
        private const string GrilleFamilyKey = "grille.family";

        public bool IncludeHostWalls { get; set; } = true;
        public bool OnlyRoomBounding { get; set; } = true;
        public double MinWallHeightMm { get; set; } = 1500;

        public bool CutGrilleOpenings { get; set; } = true;
        public List<string> GrilleFamilies { get; set; } =
            new List<string> { OpeningCutter.DefaultFamilyNamePart };
        public double GrilleCutSizeMm { get; set; } = 500;
        public double GrilleSnapToleranceMm { get; set; } = 500;

        public static string Path
        {
            get
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Vixeldorf", "SpaceSeparator", "settings.txt");
            }
        }

        public static UserSettings Load()
        {
            var settings = new UserSettings();

            try
            {
                string path = Path;
                if (!File.Exists(path)) return settings;

                var families = new List<string>();
                bool sawFamilyKey = false;

                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;

                    int split = line.IndexOf('=');
                    if (split <= 0) continue;

                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();

                    switch (key)
                    {
                        case "walls.host": settings.IncludeHostWalls = Flag(value, true); break;
                        case "walls.roomBounding": settings.OnlyRoomBounding = Flag(value, true); break;
                        case "walls.minHeightMm": settings.MinWallHeightMm = Number(value, 1500); break;
                        case "grille.cut": settings.CutGrilleOpenings = Flag(value, true); break;
                        case "grille.widthMm": settings.GrilleCutSizeMm = Number(value, 500); break;
                        case "grille.toleranceMm": settings.GrilleSnapToleranceMm = Number(value, 500); break;
                        case GrilleFamilyKey:
                            sawFamilyKey = true;
                            if (value.Length > 0 && !families.Contains(value)) families.Add(value);
                            break;
                    }
                }

                // An empty list is a real choice (cut nothing), so it is only the
                // absence of the key that falls back to the default family.
                if (sawFamilyKey) settings.GrilleFamilies = families;
            }
            catch (Exception)
            {
                return new UserSettings();
            }

            return settings;
        }

        public void Save()
        {
            try
            {
                string path = Path;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));

                var text = new StringBuilder();
                text.AppendLine("# Space Separator — window settings. Deleting this file restores the defaults.");
                text.AppendLine("walls.host = " + Flag(IncludeHostWalls));
                text.AppendLine("walls.roomBounding = " + Flag(OnlyRoomBounding));
                text.AppendLine("walls.minHeightMm = " + Number(MinWallHeightMm));
                text.AppendLine("grille.cut = " + Flag(CutGrilleOpenings));
                text.AppendLine("grille.widthMm = " + Number(GrilleCutSizeMm));
                text.AppendLine("grille.toleranceMm = " + Number(GrilleSnapToleranceMm));

                // One line per family: a Revit family name may hold any separator
                // character a single line would need.
                text.AppendLine("# One line per transfer-grille family. An empty list cuts nothing.");
                text.AppendLine("# A name with no match in the model is kept, so it survives a project switch.");
                foreach (string family in GrilleFamilies.Where(f => !string.IsNullOrWhiteSpace(f)))
                    text.AppendLine(GrilleFamilyKey + " = " + family.Trim());

                if (GrilleFamilies.Count == 0) text.AppendLine(GrilleFamilyKey + " = ");

                File.WriteAllText(path, text.ToString(), Encoding.UTF8);
            }
            catch (Exception)
            {
                // Settings are a convenience; failing to store them is not worth
                // interrupting the user over.
            }
        }

        private static bool Flag(string value, bool fallback)
        {
            if (string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "no", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static string Flag(bool value) { return value ? "yes" : "no"; }

        private static double Number(string value, double fallback)
        {
            double parsed;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                ? parsed : fallback;
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
