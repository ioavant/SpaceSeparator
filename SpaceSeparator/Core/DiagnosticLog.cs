using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// Plain-text log of a single Trace Walls run, written next to nothing the
    /// model cares about: %LOCALAPPDATA%\Vixeldorf\SpaceSeparator\diag.
    ///
    /// The summary dialog only carries counters, which is enough to see that
    /// something went missing but never enough to see which element and at which
    /// stage. This log carries one row per candidate wall and one row per grille
    /// all the way through the pipeline, so a miss can be traced back to the exact
    /// filter that dropped it.
    ///
    /// Everything is buffered and written on Flush, so a crash mid-run still
    /// leaves whatever was recorded before it.
    /// </summary>
    public sealed class DiagnosticLog
    {
        private readonly StringBuilder buffer = new StringBuilder();
        private readonly DateTime started = DateTime.Now;

        /// <summary>Full path of the log file, null when logging could not start.</summary>
        public string Path { get; private set; }

        public static DiagnosticLog Create(string modelTitle, string viewName)
        {
            var log = new DiagnosticLog();
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Vixeldorf", "SpaceSeparator", "diag");
                Directory.CreateDirectory(dir);

                string name = string.Format(CultureInfo.InvariantCulture,
                    "{0:yyyyMMdd_HHmmss}_{1}_{2}.log",
                    log.started, Sanitize(modelTitle), Sanitize(viewName));

                log.Path = System.IO.Path.Combine(dir, name);
            }
            catch (Exception)
            {
                log.Path = null; // logging must never break the command
            }
            return log;
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unnamed";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
                sb.Append(char.IsLetterOrDigit(c) ? c : '-');
            string cleaned = sb.ToString().Trim('-');
            if (cleaned.Length == 0) cleaned = "unnamed";
            return cleaned.Length > 40 ? cleaned.Substring(0, 40) : cleaned;
        }

        // ──────────────────────────────────────────────────────────────
        // Writing
        // ──────────────────────────────────────────────────────────────

        public void Section(string title)
        {
            buffer.AppendLine();
            buffer.AppendLine("=== " + title + " " + new string('=', Math.Max(0, 66 - title.Length)));
        }

        public void Line(string text)
        {
            buffer.AppendLine(text ?? string.Empty);
        }

        public void Pair(string key, object value)
        {
            buffer.AppendLine("  " + key.PadRight(34) + ": " + (value ?? "—"));
        }

        public void Blank()
        {
            buffer.AppendLine();
        }

        public void Error(string stage, Exception ex)
        {
            buffer.AppendLine();
            buffer.AppendLine("!!! EXCEPTION in " + stage + ": " + ex.GetType().Name + ": " + ex.Message);
            buffer.AppendLine(ex.StackTrace);
        }

        /// <summary>Writes everything buffered so far. Safe to call repeatedly.</summary>
        public void Flush()
        {
            if (Path == null) return;
            try { File.WriteAllText(Path, buffer.ToString(), Encoding.UTF8); }
            catch (Exception) { Path = null; }
        }

        // ──────────────────────────────────────────────────────────────
        // Formatting helpers — everything user-facing is millimetres
        // ──────────────────────────────────────────────────────────────

        public static string Mm(double internalUnits)
        {
            if (double.IsNaN(internalUnits)) return "?";
            if (internalUnits == double.MaxValue || internalUnits == double.MinValue) return "—";
            return UnitUtils.ConvertFromInternalUnits(internalUnits, UnitTypeId.Millimeters)
                .ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>Plan position in millimetres, model coordinates.</summary>
        public static string Xy(XYZ p)
        {
            return p == null ? "—" : "(" + Mm(p.X) + ", " + Mm(p.Y) + ")";
        }

        public static string Id(ElementId id)
        {
            return id == null ? "—" : RevitCompat.IdValue(id).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Compact "name × count" tally, most frequent first.</summary>
        public static IEnumerable<string> Tally(IDictionary<string, int> counts, int max)
        {
            var rows = new List<KeyValuePair<string, int>>(counts);
            rows.Sort((a, b) => b.Value != a.Value
                ? b.Value.CompareTo(a.Value)
                : string.CompareOrdinal(a.Key, b.Key));

            int shown = 0;
            foreach (var row in rows)
            {
                if (shown++ >= max)
                {
                    yield return "  … и ещё " + (rows.Count - max) + " имён";
                    yield break;
                }
                yield return "  " + row.Value.ToString(CultureInfo.InvariantCulture).PadLeft(5)
                             + " × " + row.Key;
            }
        }
    }
}
