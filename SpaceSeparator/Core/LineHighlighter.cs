using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// Colours separation lines by provenance through view graphic overrides.
    ///
    /// Overrides live on the view, not on the lines, so turning the highlight off
    /// puts the drawing back exactly as it was and nothing is left in the model.
    /// </summary>
    public static class LineHighlighter
    {
        public static readonly Color PluginColor = new Color(80, 140, 220);   // blue
        public static readonly Color ModifiedColor = new Color(240, 150, 40); // orange
        public static readonly Color UserColor = new Color(60, 170, 90);      // green
        public static readonly Color PinnedColor = new Color(150, 90, 200);   // purple

        private const int HighlightWeight = 5;

        /// <summary>Colour every tracked line. Runs its own transaction.</summary>
        public static int Apply(Document doc, View view, IList<TrackedLine> tracked)
        {
            return Paint(doc, view, tracked, false, "Space Separator: highlight lines");
        }

        /// <summary>Drop the overrides again. Runs its own transaction.</summary>
        public static int Clear(Document doc, View view, IList<TrackedLine> tracked)
        {
            return Paint(doc, view, tracked, true, "Space Separator: clear highlight");
        }

        private static int Paint(Document doc, View view, IList<TrackedLine> tracked,
            bool clear, string transactionName)
        {
            if (tracked == null || tracked.Count == 0) return 0;

            int touched = 0;

            using (var t = new Transaction(doc, transactionName))
            {
                t.Start();

                foreach (TrackedLine line in tracked)
                {
                    OverrideGraphicSettings settings = clear
                        ? new OverrideGraphicSettings()
                        : Highlight(line);
                    try
                    {
                        view.SetElementOverrides(line.Element.Id, settings);
                        touched++;
                    }
                    catch (Exception)
                    {
                        // A line deleted behind our back is not worth failing over.
                    }
                }

                t.Commit();
            }

            return touched;
        }

        private static OverrideGraphicSettings Highlight(TrackedLine line)
        {
            // A pin outranks provenance: it is the reason the line will be skipped.
            if (line.Pinned) return Settings(PinnedColor);

            switch (line.Origin)
            {
                case LineOrigin.PluginModified: return Settings(ModifiedColor);
                case LineOrigin.User: return Settings(UserColor);
                default: return Settings(PluginColor);
            }
        }

        private static OverrideGraphicSettings Settings(Color color)
        {
            var settings = new OverrideGraphicSettings();
            settings.SetProjectionLineColor(color);
            settings.SetProjectionLineWeight(HighlightWeight);
            return settings;
        }

        /// <summary>Counts behind the legend; the four buckets do not overlap.</summary>
        public static void Tally(IList<TrackedLine> tracked,
            out int plugin, out int modified, out int user, out int pinned)
        {
            plugin = tracked.Count(l => l.Origin == LineOrigin.Plugin && !l.Pinned);
            modified = tracked.Count(l => l.Origin == LineOrigin.PluginModified && !l.Pinned);
            user = tracked.Count(l => l.Origin == LineOrigin.User && !l.Pinned);
            pinned = tracked.Count(l => l.Pinned);
        }
    }
}
