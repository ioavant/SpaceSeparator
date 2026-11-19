using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SpaceSeparator.Core
{
    /// <summary>One wall the user had selected, with its extents in host coordinates.</summary>
    public sealed class SelectedWall
    {
        public long Id { get; set; }
        /// <summary>Host document title, or the name of the link it lives in.</summary>
        public string Source { get; set; }
        public bool IsLinked { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MinZ { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double MaxZ { get; set; }
    }

    /// <summary>What the selection turned out to hold, for the log and the window.</summary>
    public sealed class SelectionScopeReport
    {
        /// <summary>Walls listed individually in the log.</summary>
        public const int MaxRows = 40;

        public int HostWalls { get; set; }
        public int LinkedWalls { get; set; }
        /// <summary>Selected elements that were not walls and were ignored.</summary>
        public int OtherElements { get; set; }
        /// <summary>Walls matched but with no readable bounding box.</summary>
        public int NoExtents { get; set; }
        /// <summary>
        /// True on Revit 2022, whose API cannot say which element inside a link was
        /// picked — only that the link itself is selected.
        /// </summary>
        public bool LinkedSelectionUnavailable { get; set; }
        /// <summary>True when a link was selected but nothing inside it could be read.</summary>
        public bool LinkSelectedWholesale { get; set; }
        /// <summary>Picks that pointed at an element inside a link.</summary>
        public int LinkedReferences { get; set; }
        public List<string> Rows { get; } = new List<string>();
        public List<string> IgnoredCategories { get; } = new List<string>();
    }

    /// <summary>
    /// Reads the walls the engineer selected before running — in the active model
    /// or, the case this exists for, inside the architect's link.
    ///
    /// A selected wall answers the question the view cannot: which storey is meant.
    /// Its own top and bottom become the elevation range the trace searches in,
    /// instead of the view range, which on a split level or a mezzanine is the
    /// thing that goes wrong. Where to trace across the plan is asked separately —
    /// the engineer draws it (AreaPicker).
    /// </summary>
    public static class SelectionScope
    {
        /// <summary>
        /// Walls among the selected elements, from the active model and from links.
        /// </summary>
        public static List<SelectedWall> SelectedWalls(UIDocument uiDoc, SelectionScopeReport report)
        {
            report = report ?? new SelectionScopeReport();
            var walls = new List<SelectedWall>();
            if (uiDoc == null) return walls;

            Document doc = uiDoc.Document;

            // Elements of the active model come through as plain ids.
            foreach (ElementId id in uiDoc.Selection.GetElementIds())
            {
                Element element = doc.GetElement(id);
                if (element == null) continue;

                // A link in the selection is the carrier of a pick inside it, not a
                // rejected element: the references below say what was really picked.
                if (element is RevitLinkInstance) continue;

                if (!IsWall(element))
                {
                    Note(element, report);
                    continue;
                }

                SelectedWall wall = Describe(element, Transform.Identity, doc.Title, false, report);
                if (wall != null) walls.Add(wall);
            }

            // A linked element is only identifiable through the references: the id
            // collection answers with the RevitLinkInstance, the same one whichever
            // wall inside it was picked.
            bool referencesSupported;
            List<Reference> references =
                RevitCompat.SelectedReferences(uiDoc.Selection, out referencesSupported);
            var seen = new HashSet<string>();

            foreach (Reference reference in references)
            {
                ElementId linkedId = reference.LinkedElementId;

                // Compared by value rather than against InvalidElementId: it covers
                // null in the same breath and does not depend on which ElementId
                // members this Revit version still has.
                if (RevitCompat.IdValue(linkedId) <= 0) continue;
                report.LinkedReferences++;

                var link = doc.GetElement(reference.ElementId) as RevitLinkInstance;
                if (link == null) continue;

                Document linkDoc;
                try { linkDoc = link.GetLinkDocument(); }
                catch (Exception) { continue; }
                if (linkDoc == null) continue;

                Element element = linkDoc.GetElement(linkedId);
                if (element == null) continue;

                if (!IsWall(element))
                {
                    Note(element, report);
                    continue;
                }

                // The same wall can be referenced twice when it is picked through
                // more than one of its faces.
                string key = RevitCompat.IdValue(link.Id) + ":" + RevitCompat.IdValue(linkedId);
                if (!seen.Add(key)) continue;

                SelectedWall wall = Describe(
                    element, link.GetTotalTransform(), link.Name, true, report);
                if (wall != null) walls.Add(wall);
            }

            // Tell the two ways of ending up with a link and no walls apart: this
            // Revit cannot report what is picked inside a link (2022), or it can and
            // the link itself was picked rather than anything inside it.
            if (walls.Count == 0 && report.LinkedReferences == 0 &&
                SelectionHoldsLink(doc, uiDoc.Selection.GetElementIds()))
            {
                if (referencesSupported) report.LinkSelectedWholesale = true;
                else report.LinkedSelectionUnavailable = true;
            }

            return walls;
        }

        /// <summary>
        /// Elevation range to search in: top and bottom of the selected walls. This
        /// is the half of the job the selection is for — the engineer points at a
        /// wall of the storey they mean, and the trace stops guessing from the view
        /// range.
        /// </summary>
        public static bool Band(IList<SelectedWall> walls, out double min, out double max)
        {
            min = 0;
            max = 0;
            if (walls == null || walls.Count == 0) return false;

            min = walls.Min(w => w.MinZ);
            max = walls.Max(w => w.MaxZ);
            return max > min;
        }

        /// <summary>Where the selected walls live, for the area's name and the log.</summary>
        public static string Origin(IList<SelectedWall> walls)
        {
            if (walls == null || walls.Count == 0) return "—";

            int linked = walls.Count(w => w.IsLinked);
            return linked == walls.Count ? "в связях"
                : linked == 0 ? "в этой модели"
                : "в этой модели и в связях";
        }

        private static bool IsWall(Element element)
        {
            if (element == null || element.Category == null) return false;
            return RevitCompat.IdValue(element.Category.Id) == (long)BuiltInCategory.OST_Walls;
        }

        private static bool SelectionHoldsLink(Document doc, ICollection<ElementId> ids)
        {
            foreach (ElementId id in ids)
                if (doc.GetElement(id) is RevitLinkInstance) return true;
            return false;
        }

        private static void Note(Element element, SelectionScopeReport report)
        {
            report.OtherElements++;

            string category;
            try
            {
                category = element.Category != null ? element.Category.Name : "(без категории)";
            }
            catch (Exception)
            {
                return;
            }

            if (!report.IgnoredCategories.Contains(category))
                report.IgnoredCategories.Add(category);
        }

        private static SelectedWall Describe(Element element, Transform tf, string source,
            bool isLinked, SelectionScopeReport report)
        {
            double minX, minY, minZ, maxX, maxY, maxZ;
            if (!WallCollector.WorldExtents(element, tf,
                    out minX, out minY, out minZ, out maxX, out maxY, out maxZ))
            {
                report.NoExtents++;
                return null;
            }

            var wall = new SelectedWall
            {
                Id = RevitCompat.IdValue(element.Id),
                Source = source,
                IsLinked = isLinked,
                MinX = minX, MinY = minY, MinZ = minZ,
                MaxX = maxX, MaxY = maxY, MaxZ = maxZ
            };

            if (isLinked) report.LinkedWalls++;
            else report.HostWalls++;

            if (report.Rows.Count < SelectionScopeReport.MaxRows)
                report.Rows.Add("id " + wall.Id + ", " + source +
                    ", X " + DiagnosticLog.Mm(minX) + " … " + DiagnosticLog.Mm(maxX) +
                    ", Y " + DiagnosticLog.Mm(minY) + " … " + DiagnosticLog.Mm(maxY) + " мм");

            return wall;
        }
    }
}
