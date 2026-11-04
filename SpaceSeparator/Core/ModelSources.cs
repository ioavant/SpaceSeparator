using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// One top-level RVT link visible on the view, with whatever is nested inside
    /// it folded in. Revit places an instance of every nested link in the host
    /// document as well, so the raw collector returns the whole tree flat; a
    /// nested link is part of its parent as far as the user is concerned, and is
    /// ticked and traced together with it.
    /// </summary>
    public sealed class LinkSource
    {
        public long Id { get; set; }
        /// <summary>Instance name as the Manage Links dialog shows it.</summary>
        public string Name { get; set; }
        /// <summary>Title of the linked document, empty when it is not loaded.</summary>
        public string DocumentTitle { get; set; }
        public bool Loaded { get; set; }
        /// <summary>
        /// Walls of the Walls category reachable through this link, its nested
        /// links included - the number that says which link carries the building.
        /// </summary>
        public int WallCount { get; set; }

        /// <summary>Instance ids of the links nested inside this one, at any depth.</summary>
        public List<long> NestedIds { get; } = new List<long>();

        /// <summary>Document titles of those nested links, for the tooltip.</summary>
        public List<string> NestedNames { get; } = new List<string>();

        /// <summary>This instance together with everything nested in it.</summary>
        public IEnumerable<long> AllIds
        {
            get { return new[] { Id }.Concat(NestedIds); }
        }
    }

    /// <summary>One family name offered as a transfer-grille filter.</summary>
    public sealed class FamilySource
    {
        public string Name { get; set; }
        /// <summary>Placed instances found, across the host document and the chosen links.</summary>
        public int Instances { get; set; }
        /// <summary>Documents the name was seen in.</summary>
        public List<string> Sources { get; } = new List<string>();
        /// <summary>False for a name kept from the saved settings but absent here.</summary>
        public bool InModel { get; set; } = true;
    }

    /// <summary>
    /// What the window offers to choose from: the links visible on the view and
    /// the family names actually placed in them.
    ///
    /// Kept apart from the pipeline because it answers a different question. The
    /// collectors here mirror the ones in WallCollector and OpeningCutter exactly
    /// — same view-based collector for the host document, same full scan for a
    /// link — so a name that shows up in the list is a name the trace will see.
    /// </summary>
    public static class ModelSources
    {
        /// <summary>Links are listed in full; families are capped so one huge link cannot hang the list.</summary>
        public const int MaxFamilies = 2000;

        public static List<LinkSource> Links(Document doc, View view)
        {
            List<RevitLinkInstance> instances = new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            var topLevel = new List<RevitLinkInstance>();
            var nested = new List<RevitLinkInstance>();

            foreach (RevitLinkInstance link in instances)
            {
                var type = doc.GetElement(link.GetTypeId()) as RevitLinkType;
                if (type != null && type.IsNestedLink) nested.Add(link);
                else topLevel.Add(link);
            }

            var result = new List<LinkSource>();

            foreach (RevitLinkInstance link in topLevel)
                result.Add(Describe(link, RevitCompat.IdValue(link.GetTypeId()), doc, nested));

            // A nested link whose parent is not on this view has nothing to hang
            // under, so it is listed in its own right rather than quietly dropped.
            var claimed = new HashSet<long>(result.SelectMany(l => l.NestedIds));
            foreach (RevitLinkInstance link in nested)
            {
                if (claimed.Contains(RevitCompat.IdValue(link.Id))) continue;
                result.Add(Describe(link, 0, doc, null));
            }

            return result.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Reads one link and gathers the nested instances belonging to it: a
        /// nested link type names the top of its chain through GetRootId, so
        /// everything whose root is this link's type sits inside it, however deep.
        ///
        /// Where one link is placed more than once, the nested instances of all
        /// those placements share a single root type and are therefore attributed
        /// to each of them. Ticking one placement then also traces the other's
        /// nested links - over-collecting rather than silently losing walls, and in
        /// any normal setup (one placement of the architectural link, positioned by
        /// shared coordinates) the question does not arise.
        /// </summary>
        private static LinkSource Describe(RevitLinkInstance link, long rootTypeId,
            Document doc, IList<RevitLinkInstance> nested)
        {
            Document linkDoc = LinkDocument(link);

            var source = new LinkSource
            {
                Id = RevitCompat.IdValue(link.Id),
                Name = link.Name,
                Loaded = linkDoc != null,
                DocumentTitle = linkDoc != null ? linkDoc.Title : string.Empty,
                WallCount = WallCount(linkDoc)
            };

            if (nested == null || rootTypeId == 0) return source;

            foreach (RevitLinkInstance child in nested)
            {
                var childType = doc.GetElement(child.GetTypeId()) as RevitLinkType;
                if (childType == null) continue;
                if (RevitCompat.IdValue(childType.GetRootId()) != rootTypeId) continue;

                source.NestedIds.Add(RevitCompat.IdValue(child.Id));

                Document childDoc = LinkDocument(child);
                source.NestedNames.Add(childDoc != null ? childDoc.Title : child.Name);

                int walls = WallCount(childDoc);
                if (walls > 0 && source.WallCount >= 0) source.WallCount += walls;
            }

            return source;
        }

        private static Document LinkDocument(RevitLinkInstance link)
        {
            try { return link.GetLinkDocument(); }
            catch (Exception) { return null; }
        }

        /// <summary>Walls in one linked document; -1 when it could not be read.</summary>
        private static int WallCount(Document linkDoc)
        {
            if (linkDoc == null) return 0;
            try
            {
                return new FilteredElementCollector(linkDoc)
                    .OfCategory(BuiltInCategory.OST_Walls)
                    .WhereElementIsNotElementType()
                    .GetElementCount();
            }
            catch (Exception)
            {
                return -1;
            }
        }

        /// <summary>
        /// Family names of the instances the grille scan would look at: the host
        /// document as the view shows it, plus the chosen links in full.
        ///
        /// This walks every family instance, which on a large architectural link is
        /// the most expensive thing the window does — so it is called once, when
        /// the list is first opened, not on every run.
        /// </summary>
        public static List<FamilySource> Families(Document doc, View view, ICollection<long> linkIds)
        {
            var tally = new Dictionary<string, FamilySource>(StringComparer.CurrentCultureIgnoreCase);

            Add(new FilteredElementCollector(doc, view.Id), doc.Title, tally);

            var links = new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>();

            foreach (RevitLinkInstance link in links)
            {
                if (linkIds != null && !linkIds.Contains(RevitCompat.IdValue(link.Id))) continue;

                Document linkDoc = null;
                try { linkDoc = link.GetLinkDocument(); }
                catch (Exception) { }
                if (linkDoc == null) continue;

                Add(new FilteredElementCollector(linkDoc), link.Name, tally);
            }

            return tally.Values
                .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static void Add(FilteredElementCollector collector, string sourceName,
            Dictionary<string, FamilySource> tally)
        {
            IEnumerable<FamilyInstance> instances;
            try
            {
                instances = collector.OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>();
            }
            catch (Exception)
            {
                return;
            }

            foreach (FamilyInstance instance in instances)
            {
                FamilySymbol symbol;
                try { symbol = instance.Symbol; }
                catch (Exception) { continue; }
                if (symbol == null) continue;

                string name = symbol.FamilyName;
                if (string.IsNullOrWhiteSpace(name)) continue;

                FamilySource entry;
                if (!tally.TryGetValue(name, out entry))
                {
                    if (tally.Count >= MaxFamilies) continue;
                    entry = new FamilySource { Name = name };
                    tally[name] = entry;
                }

                entry.Instances++;
                if (!entry.Sources.Contains(sourceName)) entry.Sources.Add(sourceName);
            }
        }
    }
}
