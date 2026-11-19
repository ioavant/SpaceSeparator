using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// One elevation range and the plan area it rules over: either the whole view,
    /// or a single plan region that overrides the view range inside its boundary.
    /// </summary>
    public sealed class ViewBand
    {
        public double Min { get; set; }
        public double Max { get; set; }
        /// <summary>Plan region element id, 0 for the view's own range.</summary>
        public long Id { get; set; }
        public string Name { get; set; }
        /// <summary>True for the view's own range, which rules everywhere else.</summary>
        public bool IsMain { get; set; }
        /// <summary>True when this band came from an element the user selected.</summary>
        public bool IsSelected { get; set; }
        /// <summary>What produced this band: a scope box, a plan region, the view.</summary>
        public string Kind { get; set; } = "Plan Region";
        /// <summary>
        /// True when the elevation range is the view's, not the region's own — the
        /// region restricts the plan area but its range could not be read.
        /// </summary>
        public bool RangeBorrowedFromView { get; set; }
        /// <summary>How the range was obtained, for the log.</summary>
        public string RangeSource { get; set; }
        /// <summary>How the plan boundary was obtained, for the log.</summary>
        public string BoundarySource { get; set; }

        /// <summary>
        /// Boundary as plain segments. Point-in-polygon by crossing parity does not
        /// care in which order the segments arrive, only that together they close,
        /// so sketch curves can be thrown in as they come. Null for the main band,
        /// which covers the whole plan.
        /// </summary>
        public List<XYZ[]> Segments { get; set; }

        /// <summary>
        /// Elevations of the region bounding box. Not used for selection — only
        /// reported, in case Revit turns out to put the region range in there.
        /// </summary>
        public double BoxMinZ { get; set; } = double.NaN;
        public double BoxMaxZ { get; set; } = double.NaN;

        public double MinX { get; set; } = double.NaN;
        public double MinY { get; set; } = double.NaN;
        public double MaxX { get; set; } = double.NaN;
        public double MaxY { get; set; } = double.NaN;

        public string Label
        {
            get
            {
                if (IsMain) return "View Range вида";
                return Kind + (Id != 0 ? " " + Id : "") +
                       (string.IsNullOrEmpty(Name) ? "" : " \"" + Name + "\"");
            }
        }

        public bool ContainsPlan(XYZ p)
        {
            if (Segments == null) return true;          // the whole view
            if (p == null) return false;

            // Bounding box first: cheap rejection for the common case.
            if (!double.IsNaN(MinX) &&
                (p.X < MinX || p.X > MaxX || p.Y < MinY || p.Y > MaxY)) return false;

            bool inside = false;
            foreach (XYZ[] segment in Segments)
            {
                XYZ a = segment[0], b = segment[1];
                if ((a.Y > p.Y) != (b.Y > p.Y))
                {
                    double t = (p.Y - a.Y) / (b.Y - a.Y);
                    if (a.X + t * (b.X - a.X) > p.X) inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>Overlap test for walls: a real overlap, not a touching one.</summary>
        public bool AcceptsWall(double minZ, double maxZ, double minOverlap)
        {
            return minZ < Max - minOverlap && maxZ > Min + minOverlap;
        }

        /// <summary>Overlap test for point-like elements such as grilles.</summary>
        public bool AcceptsSpan(double minZ, double maxZ)
        {
            return maxZ >= Min && minZ <= Max;
        }
    }

    /// <summary>What the plan region scan found, for the log.</summary>
    public sealed class ViewBandReport
    {
        public int PlanRegionsFound { get; set; }
        public int PlanRegionsUsed { get; set; }
        /// <summary>True when the run is restricted to plan regions picked in the selection.</summary>
        public bool ScopedToSelection { get; set; }
        /// <summary>Regions whose own range could not be read and borrowed the view's.</summary>
        public int RangesBorrowed { get; set; }
        /// <summary>Bands taken from selected scope boxes.</summary>
        public int ScopeBoxBands { get; set; }
        /// <summary>Things worth saying out loud in the dialog.</summary>
        public List<string> Notes { get; } = new List<string>();
        /// <summary>One row per plan region, whether usable or not.</summary>
        public List<string> Rows { get; } = new List<string>();
        /// <summary>Regions that could not be used at all.</summary>
        public List<string> Unreadable { get; } = new List<string>();
        /// <summary>Everything the element dump revealed, for working out an unknown case.</summary>
        public List<string> Details { get; } = new List<string>();
        /// <summary>Full parameter dump of the regions, so an unread range can be chased down.</summary>
        public List<string> Parameters { get; } = new List<string>();
    }

    /// <summary>
    /// Builds the set of elevation ranges a plan view actually applies.
    ///
    /// A plan view can carry plan regions, each overriding the view range inside
    /// its own boundary. Judging every wall by the view's single range is then
    /// wrong in both directions: inside a region it either drags in walls of
    /// another storey or drops walls the user can plainly see.
    ///
    /// Two modes:
    ///  - plan regions selected before the run: only those count, and everything
    ///    outside their boundaries is left alone. This is the reliable way to trace
    ///    one split-level area, and the one to reach for when a storey is a
    ///    patchwork of regions.
    ///  - nothing selected: every plan region on the view becomes a band, plus the
    ///    view's own range which rules outside them all.
    ///
    /// Revit forbids nested and intersecting plan regions, so a point falls inside
    /// at most one region.
    /// </summary>
    public static class ViewBands
    {
        /// <summary>Plan regions of other views described in the log, as a sample.</summary>
        private const int MaxForeignSampled = 5;

        /// <summary>A band this far from the level is a misread, not a view range.</summary>
        private const double SaneBandReach = 50000.0 / 304.8;

        /// <summary>A scope box taller than this is probably not one storey.</summary>
        private const double TallScopeBox = 10000.0 / 304.8;

        /// <summary>
        /// Plan regions among the selected elements. This is the user saying "trace
        /// this area with these settings".
        /// </summary>
        public static List<Element> SelectedRegions(Document doc, ICollection<ElementId> selection)
        {
            var regions = new List<Element>();
            if (selection == null) return regions;

            foreach (ElementId id in selection)
            {
                Element element = doc.GetElement(id);
                if (element == null || element.Category == null) continue;
                if (RevitCompat.IdValue(element.Category.Id)
                    != (long)BuiltInCategory.OST_PlanRegion) continue;
                regions.Add(element);
            }

            return regions;
        }

        /// <summary>True when the bands came from a selection and rule nothing outside.</summary>
        public static bool IsScoped(IList<ViewBand> bands)
        {
            return bands != null && bands.Count > 0 && bands.All(b => !b.IsMain);
        }

        public static List<ViewBand> Resolve(Document doc, ViewPlan view,
            ICollection<ElementId> selection, IList<ScopeRegion> scopeBoxes,
            ViewBandReport report)
        {
            report = report ?? new ViewBandReport();
            var bands = new List<ViewBand>();

            double mainMin, mainMax;
            WallCollector.ResolveVisibleBand(doc, view, out mainMin, out mainMax);

            // A selected scope box settles both questions at once: its outline is
            // the working area and its elevations are the storey. That is the whole
            // reason it is preferred over a plan region, whose range the API keeps
            // to itself.
            if (scopeBoxes != null && scopeBoxes.Count > 0)
            {
                report.ScopedToSelection = true;
                report.ScopeBoxBands = scopeBoxes.Count;

                foreach (ScopeRegion box in scopeBoxes)
                {
                    if (box.Segments == null || box.Segments.Count < 3 ||
                        double.IsNaN(box.MinZ) || box.MaxZ <= box.MinZ)
                    {
                        report.Unreadable.Add((box.DerivedFromSelection ? "область" : "scope box") +
                            " \"" + box.Name + "\" не прочиталась (" + box.Source + ")");
                        continue;
                    }

                    bands.Add(new ViewBand
                    {
                        Kind = box.DerivedFromSelection ? "Выбранные стены" : "Scope Box",
                        Name = box.Name,
                        IsMain = false,
                        IsSelected = true,
                        Min = box.MinZ,
                        Max = box.MaxZ,
                        Segments = box.Segments,
                        MinX = box.MinX,
                        MinY = box.MinY,
                        MaxX = box.MaxX,
                        MaxY = box.MaxY,
                        RangeSource = box.DerivedFromSelection
                            ? "диапазон вида (стены задают только контур)"
                            : "отметки scope box",
                        BoundarySource = box.Source
                    });

                    report.Rows.Add(box.Describe());
                    report.Details.Add((box.DerivedFromSelection ? "область" : "scope box") +
                                       " \"" + box.Name + "\" углы: " + box.DescribeCorners());

                    // The height note is about a scope box left at its default
                    // extents; an area derived from a selection borrows the view's
                    // range, so there is nothing to warn about.
                    if (!box.DerivedFromSelection && box.Height > TallScopeBox)
                        report.Notes.Add("Scope box \"" + box.Name + "\" высотой " +
                            DiagnosticLog.Mm(box.Height) +
                            " мм — проверь, что это нужный этаж, а не габарит по умолчанию.");
                    if (!box.Rotated && box.Source != null && box.Source.Contains("потерян"))
                        report.Notes.Add("Scope box \"" + box.Name +
                            "\": геометрия не прочиталась, поворот мог быть потерян.");
                }

                if (bands.Count > 0) return bands;

                report.Unreadable.Add("ни одна выбранная область не пригодилась → работаем по виду");
            }

            List<Element> selected = SelectedRegions(doc, selection);
            report.ScopedToSelection = selected.Count > 0;

            List<Element> regions = report.ScopedToSelection
                ? selected
                : CollectRegions(doc, view, report);

            foreach (Element region in regions)
            {
                report.PlanRegionsFound++;
                Describe(region, report);
                DumpParameters(region, report);

                var band = new ViewBand
                {
                    Id = RevitCompat.IdValue(region.Id),
                    Name = SafeName(region),
                    IsMain = false,
                    IsSelected = report.ScopedToSelection
                };

                // Boundary first: it is the half of the job that always works, and a
                // region restricting the plan area is useful even if its own range
                // has to be borrowed from the view.
                string boundarySource;
                band.Segments = Boundary(region, view, band, out boundarySource);
                band.BoundarySource = boundarySource;

                if (band.Segments == null || band.Segments.Count < 3)
                {
                    report.Unreadable.Add("id " + DiagnosticLog.Id(region.Id) +
                        " — контур не определён (" + boundarySource + ")");
                    continue;
                }

                string rangeSource;
                PlanViewRange range = TryReadRange(doc, region, out rangeSource);

                if (range == null)
                {
                    string relatedSource;
                    range = TryReadRangeFromRelated(doc, region, report, out relatedSource);
                    if (range != null) rangeSource = relatedSource;
                    else rangeSource += "; " + relatedSource;
                }

                if (range != null)
                {
                    double regionMin, regionMax;
                    string howResolved;
                    WallCollector.ResolveBandFromRange(doc, range,
                        WallCollector.ModelElevation(view.GenLevel),
                        out regionMin, out regionMax, out howResolved);
                    band.Min = regionMin;
                    band.Max = regionMax;
                    band.RangeSource = rangeSource + ", " + howResolved;
                }
                else
                {
                    double offsetMin, offsetMax, unusedCut;
                    string offsetSource;
                    if (TryReadOffsets(region, WallCollector.ModelElevation(view.GenLevel),
                            out offsetMin, out offsetMax, out unusedCut, out offsetSource))
                    {
                        band.Min = offsetMin;
                        band.Max = offsetMax;
                        band.RangeSource = offsetSource;
                    }
                    else
                    {
                        // The plan area still counts; the elevation range is the view's.
                        band.Min = mainMin;
                        band.Max = mainMax;
                        band.RangeBorrowedFromView = true;
                        band.RangeSource = "диапазон региона не читается (" + rangeSource +
                                           "; " + offsetSource + ") → взят View Range вида";
                        report.RangesBorrowed++;
                    }
                }

                bands.Add(band);
                report.PlanRegionsUsed++;
                report.Rows.Add(band.Label + ": " +
                    DiagnosticLog.Mm(band.Min) + " … " + DiagnosticLog.Mm(band.Max) + " мм" +
                    (band.RangeBorrowedFromView ? "  (диапазон вида!)" : "") +
                    ", контур " + DiagnosticLog.Mm(band.MinX) + "," + DiagnosticLog.Mm(band.MinY) +
                    " … " + DiagnosticLog.Mm(band.MaxX) + "," + DiagnosticLog.Mm(band.MaxY) +
                    " (" + band.Segments.Count + " сегм., " + boundarySource + "); " +
                    band.RangeSource);
            }

            // Selection mode rules out everything outside the picked regions, so the
            // view's own range is deliberately not added. Without a selection it is
            // the band that rules wherever no region does.
            if (!report.ScopedToSelection || bands.Count == 0)
            {
                if (report.ScopedToSelection)
                    report.Unreadable.Add(
                        "ни один выбранный Plan Region не пригодился → работаем по всему виду");

                bands.Add(new ViewBand
                {
                    Id = 0,
                    Name = view.Name,
                    Min = mainMin,
                    Max = mainMax,
                    IsMain = true,
                    RangeSource = "View Range вида",
                    BoundarySource = "весь вид",
                    Segments = null
                });
            }

            return bands;
        }

        /// <summary>
        /// Bands that decide this element's fate: the regions its plan footprint
        /// touches, plus the view's own band when part of it lies outside them all.
        /// In selection mode there is no view band, so an element outside every
        /// picked region gets no judge at all and is dropped by the caller.
        /// </summary>
        public static List<ViewBand> Governing(IList<ViewBand> bands, IList<XYZ> planSamples)
        {
            var governing = new List<ViewBand>();
            bool anyOutside = false;

            foreach (XYZ sample in planSamples)
            {
                ViewBand region = null;
                foreach (ViewBand band in bands)
                {
                    if (band.IsMain) continue;
                    if (band.ContainsPlan(sample)) { region = band; break; }
                }

                if (region == null) anyOutside = true;
                else if (!governing.Contains(region)) governing.Add(region);
            }

            if (anyOutside || governing.Count == 0)
            {
                ViewBand main = bands.FirstOrDefault(b => b.IsMain);
                if (main != null) governing.Add(main);
            }

            return governing;
        }

        // ──────────────────────────────────────────────────────────────
        // Plan regions
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Plan regions of this view. Two routes, because the managed API has no
        /// PlanRegion class and the elements may or may not answer a view-based
        /// collector: whatever the view returns, plus anything in the document that
        /// names this view as its owner.
        /// </summary>
        private static List<Element> CollectRegions(Document doc, ViewPlan view, ViewBandReport report)
        {
            var found = new Dictionary<long, Element>();

            try
            {
                var onView = new FilteredElementCollector(doc, view.Id)
                    .OfCategory(BuiltInCategory.OST_PlanRegion)
                    .WhereElementIsNotElementType();
                foreach (Element e in onView) found[RevitCompat.IdValue(e.Id)] = e;
                report.Details.Add("коллектор по виду вернул: " + found.Count);
            }
            catch (Exception ex)
            {
                report.Details.Add("коллектор по виду не сработал: " + ex.Message);
            }

            try
            {
                int owned = 0, foreign = 0;
                var all = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_PlanRegion)
                    .WhereElementIsNotElementType();

                foreach (Element e in all)
                {
                    if (e.OwnerViewId == view.Id)
                    {
                        found[RevitCompat.IdValue(e.Id)] = e;
                        owned++;
                    }
                    else
                    {
                        foreign++;
                        // Sampled, because a region the plugin cannot tie to this view
                        // is exactly the case that needs working out from the log.
                        if (foreign <= MaxForeignSampled)
                            report.Details.Add("не привязан к этому виду: id " +
                                DiagnosticLog.Id(e.Id) + ", класс " + e.GetType().Name +
                                ", имя \"" + SafeName(e) + "\", OwnerViewId " +
                                DiagnosticLog.Id(e.OwnerViewId));
                    }
                }
                report.Details.Add("по документу: этого вида " + owned + ", других видов " + foreign);
            }
            catch (Exception ex)
            {
                report.Details.Add("коллектор по документу не сработал: " + ex.Message);
            }

            return found.Values.ToList();
        }

        /// <summary>
        /// View range of a plan region through the object model. Every plausible
        /// route is tried in turn and the one that worked is reported: a direct
        /// ViewPlan cast, a GetViewRange found by reflection, or the
        /// PLAN_REGION_VIEW_RANGE parameter pointing at an element that owns one.
        ///
        /// On the models seen so far a plan region comes back as a plain Element
        /// with none of these, which is what TryReadOffsets is for.
        /// </summary>
        private static PlanViewRange TryReadRange(Document doc, Element region, out string source)
        {
            var asPlan = region as ViewPlan;
            if (asPlan != null)
            {
                try
                {
                    PlanViewRange range = asPlan.GetViewRange();
                    if (range != null)
                    {
                        source = "ViewPlan.GetViewRange()";
                        return range;
                    }
                }
                catch (Exception ex)
                {
                    source = "ViewPlan.GetViewRange() упал: " + ex.Message;
                    return null;
                }
            }

            try
            {
                MethodInfo method = region.GetType().GetMethod("GetViewRange",
                    BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (method != null && typeof(PlanViewRange).IsAssignableFrom(method.ReturnType))
                {
                    var range = method.Invoke(region, null) as PlanViewRange;
                    if (range != null)
                    {
                        source = "рефлексия: " + region.GetType().Name + ".GetViewRange()";
                        return range;
                    }
                }
            }
            catch (Exception)
            {
                // fall through to the parameter route
            }

            try
            {
                Parameter p = region.get_Parameter(BuiltInParameter.PLAN_REGION_VIEW_RANGE);
                if (p != null && p.StorageType == StorageType.ElementId)
                {
                    var owner = doc.GetElement(p.AsElementId()) as ViewPlan;
                    if (owner != null)
                    {
                        PlanViewRange range = owner.GetViewRange();
                        if (range != null)
                        {
                            source = "PLAN_REGION_VIEW_RANGE → ViewPlan " +
                                     DiagnosticLog.Id(owner.Id);
                            return range;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // give up below
            }

            source = "ни ViewPlan, ни GetViewRange, ни PLAN_REGION_VIEW_RANGE (класс "
                     + region.GetType().Name + ")";
            return null;
        }

        /// <summary>
        /// Last places a plan region could be keeping its range: an element it owns,
        /// or its own type. Everything looked at is written to the log, because a
        /// plain Element with a value-less PLAN_REGION_VIEW_RANGE parameter leaves
        /// nowhere else to look.
        /// </summary>
        private static PlanViewRange TryReadRangeFromRelated(Document doc, Element region,
            ViewBandReport report, out string source)
        {
            var looked = new List<string>();

            try
            {
                ICollection<ElementId> dependents = region.GetDependentElements(null);
                looked.Add("зависимых элементов " + (dependents == null ? 0 : dependents.Count));

                if (dependents != null)
                {
                    foreach (ElementId id in dependents)
                    {
                        if (id == region.Id) continue;

                        Element dependent = doc.GetElement(id);
                        if (dependent == null) continue;

                        report.Details.Add("  зависимый от " + DiagnosticLog.Id(region.Id) +
                            ": id " + DiagnosticLog.Id(id) +
                            ", класс " + dependent.GetType().Name +
                            ", категория " + (dependent.Category != null ? dependent.Category.Name : "—") +
                            ", имя \"" + SafeName(dependent) + "\"");

                        var asPlan = dependent as ViewPlan;
                        if (asPlan == null) continue;

                        PlanViewRange range = asPlan.GetViewRange();
                        if (range == null) continue;

                        source = "зависимый ViewPlan " + DiagnosticLog.Id(id) + ".GetViewRange()";
                        return range;
                    }
                }
            }
            catch (Exception ex)
            {
                looked.Add("зависимые элементы не прочитались: " + ex.Message);
            }

            try
            {
                Element type = doc.GetElement(region.GetTypeId());
                looked.Add("тип " + (type == null ? "нет" : type.GetType().Name));

                var typeAsPlan = type as ViewPlan;
                if (typeAsPlan != null)
                {
                    PlanViewRange range = typeAsPlan.GetViewRange();
                    if (range != null)
                    {
                        source = "тип региона ViewPlan.GetViewRange()";
                        return range;
                    }
                }
            }
            catch (Exception ex)
            {
                looked.Add("тип не прочитался: " + ex.Message);
            }

            source = "ни у зависимых элементов, ни у типа (" + string.Join(", ", looked) + ")";
            return null;
        }

        /// <summary>
        /// View range of a plan region read from its offset parameters, which is what
        /// a plain Element does carry. The offsets are measured from the level of the
        /// parent view, so the band is that elevation plus each offset.
        ///
        /// The result is sanity-checked before use: an inverted band, or one further
        /// than SaneBandReach from the level, means the parameters do not mean what
        /// this code assumes and the range is better borrowed from the view than
        /// guessed. Every value read is written to the log next to the band it
        /// produced, so a wrong reading is one glance away.
        /// </summary>
        private static bool TryReadOffsets(Element region, double levelZ,
            out double bandMin, out double bandMax, out double cutPlane, out string source)
        {
            bandMin = bandMax = cutPlane = double.NaN;

            double? top = Offset(region, BuiltInParameter.VIEWER_BOUND_OFFSET_TOP);
            double? bottom = Offset(region, BuiltInParameter.VIEWER_BOUND_OFFSET_BOTTOM);
            double? depth = Offset(region, BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
            double? cut = Offset(region, BuiltInParameter.PLAN_VIEW_CUT_PLANE_HEIGHT);

            var seen = new List<string>();
            if (top.HasValue) seen.Add("верх " + DiagnosticLog.Mm(top.Value));
            if (bottom.HasValue) seen.Add("низ " + DiagnosticLog.Mm(bottom.Value));
            if (depth.HasValue) seen.Add("глубина " + DiagnosticLog.Mm(depth.Value));
            if (cut.HasValue) seen.Add("секущая " + DiagnosticLog.Mm(cut.Value));

            if (!top.HasValue || !bottom.HasValue)
            {
                source = "смещения не найдены" +
                         (seen.Count > 0 ? " (есть только: " + string.Join(", ", seen) + ")" : "");
                return false;
            }

            bandMax = levelZ + top.Value;
            bandMin = levelZ + bottom.Value;
            if (depth.HasValue) bandMin = Math.Min(bandMin, levelZ + depth.Value);
            if (cut.HasValue) cutPlane = levelZ + cut.Value;

            if (bandMax <= bandMin ||
                Math.Abs(bandMax - levelZ) > SaneBandReach ||
                Math.Abs(bandMin - levelZ) > SaneBandReach)
            {
                source = "смещения дали бессмысленный диапазон (" + string.Join(", ", seen) +
                         " мм от " + DiagnosticLog.Mm(levelZ) + ")";
                bandMin = bandMax = cutPlane = double.NaN;
                return false;
            }

            source = "по параметрам смещений: " + string.Join(", ", seen) +
                     " мм от уровня " + DiagnosticLog.Mm(levelZ) + " мм";
            return true;
        }

        private static double? Offset(Element region, BuiltInParameter id)
        {
            try
            {
                Parameter p = region.get_Parameter(id);
                if (p == null || !p.HasValue || p.StorageType != StorageType.Double) return null;
                return p.AsDouble();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Everything worth knowing about a plan region element, so an unhandled
        /// case can be worked out from the log instead of another round of guessing.
        /// </summary>
        private static void Describe(Element region, ViewBandReport report)
        {
            try
            {
                var rows = new List<string>
                {
                    "id " + DiagnosticLog.Id(region.Id),
                    "класс " + region.GetType().FullName,
                    "имя \"" + SafeName(region) + "\"",
                    "OwnerViewId " + DiagnosticLog.Id(region.OwnerViewId),
                    "категория " + (region.Category != null ? region.Category.Name : "—")
                };

                Parameter p = region.get_Parameter(BuiltInParameter.PLAN_REGION_VIEW_RANGE);
                string asValueString = null;
                if (p != null)
                {
                    try { asValueString = p.AsValueString(); }
                    catch (Exception) { asValueString = null; }
                }
                rows.Add("PLAN_REGION_VIEW_RANGE " + (p == null
                    ? "нет"
                    : p.StorageType + " = " + DescribeParameter(p) +
                      ", AsValueString = " + (asValueString ?? "null")));

                report.Details.Add(string.Join(", ", rows));
            }
            catch (Exception ex)
            {
                report.Details.Add("описание элемента не прочиталось: " + ex.Message);
            }
        }

        /// <summary>
        /// Every parameter the plan region carries. This is the map for finding the
        /// view range when the object model does not hand it over.
        /// </summary>
        private static void DumpParameters(Element region, ViewBandReport report)
        {
            try
            {
                report.Parameters.Add("id " + DiagnosticLog.Id(region.Id) + ":");

                var rows = new List<string>();
                foreach (Parameter p in region.Parameters)
                {
                    string name;
                    try { name = p.Definition != null ? p.Definition.Name : "?"; }
                    catch (Exception) { name = "?"; }

                    string builtIn = "—";
                    try
                    {
                        var definition = p.Definition as InternalDefinition;
                        if (definition != null &&
                            definition.BuiltInParameter != BuiltInParameter.INVALID)
                            builtIn = definition.BuiltInParameter.ToString();
                    }
                    catch (Exception)
                    {
                        // keep the dash
                    }

                    rows.Add("    " + name + " [" + builtIn + "] " +
                             p.StorageType + " = " + DescribeParameter(p));
                }

                rows.Sort(StringComparer.OrdinalIgnoreCase);
                if (rows.Count == 0) rows.Add("    (параметров нет)");
                report.Parameters.AddRange(rows);
            }
            catch (Exception ex)
            {
                report.Parameters.Add("    дамп параметров не удался: " + ex.Message);
            }
        }

        private static string DescribeParameter(Parameter p)
        {
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.ElementId: return DiagnosticLog.Id(p.AsElementId());
                    case StorageType.Integer: return p.AsInteger().ToString();
                    case StorageType.Double:
                        return DiagnosticLog.Mm(p.AsDouble()) + " мм (" +
                               p.AsDouble().ToString("0.####",
                                   System.Globalization.CultureInfo.InvariantCulture) + " фт)";
                    case StorageType.String: return p.AsString() ?? "—";
                    default: return "(None)";
                }
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string SafeName(Element element)
        {
            try { return element.Name ?? string.Empty; }
            catch (Exception) { return string.Empty; }
        }

        // ──────────────────────────────────────────────────────────────
        // Boundary
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Plan boundary of the region as segments. View-specific geometry first,
        /// since it follows an L-shaped or notched region exactly; the bounding box
        /// is the fallback and is exact only for a rectangle.
        /// </summary>
        private static List<XYZ[]> Boundary(Element region, ViewPlan view, ViewBand band,
            out string source)
        {
            var segments = new List<XYZ[]>();

            // The boundary sketch itself: the region owns the detail lines it was
            // drawn with, and they follow an L-shaped or notched outline exactly,
            // where the bounding box would quietly square it off.
            int sketchCurves = SketchBoundary(region, segments);
            if (segments.Count >= 3)
            {
                SetExtents(band, segments);
                source = "эскиз контура, " + sketchCurves + " линий";
                return segments;
            }

            try
            {
                var options = new Options
                {
                    View = view,
                    ComputeReferences = false,
                    IncludeNonVisibleObjects = true
                };
                GeometryElement geometry = region.get_Geometry(options);
                if (geometry != null) CollectSegments(geometry, segments);
            }
            catch (Exception)
            {
                // fall back to the box
            }

            if (segments.Count >= 3)
            {
                SetExtents(band, segments);
                source = "геометрия вида, " + segments.Count + " сегм.";
                return segments;
            }

            BoundingBoxXYZ box = null;
            try { box = region.get_BoundingBox(view); }
            catch (Exception) { }
            if (box == null)
            {
                try { box = region.get_BoundingBox(null); }
                catch (Exception) { }
            }

            if (box == null)
            {
                source = "ни геометрии, ни габарита";
                return null;
            }

            Transform t = box.Transform ?? Transform.Identity;
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            double minZ = double.MaxValue, maxZ = double.MinValue;

            for (int i = 0; i < 8; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z);
                XYZ w = t.OfPoint(local);
                if (w.X < minX) minX = w.X;
                if (w.Y < minY) minY = w.Y;
                if (w.Z < minZ) minZ = w.Z;
                if (w.X > maxX) maxX = w.X;
                if (w.Y > maxY) maxY = w.Y;
                if (w.Z > maxZ) maxZ = w.Z;
            }

            band.BoxMinZ = minZ;
            band.BoxMaxZ = maxZ;

            var a = new XYZ(minX, minY, 0);
            var b = new XYZ(maxX, minY, 0);
            var c = new XYZ(maxX, maxY, 0);
            var d = new XYZ(minX, maxY, 0);

            var rect = new List<XYZ[]>
            {
                new[] { a, b }, new[] { b, c }, new[] { c, d }, new[] { d, a }
            };

            SetExtents(band, rect);
            source = (segments.Count > 0
                    ? "габарит (геометрия дала лишь " + segments.Count + " сегм.)"
                    : "габарит")
                + ", отметки габарита " + DiagnosticLog.Mm(minZ) + " … " + DiagnosticLog.Mm(maxZ);
            return rect;
        }

        /// <summary>
        /// Curves of the region boundary sketch, taken from the curve elements the
        /// region owns. Returns how many curves were found.
        /// </summary>
        private static int SketchBoundary(Element region, List<XYZ[]> segments)
        {
            int found = 0;

            try
            {
                ICollection<ElementId> dependents = region.GetDependentElements(
                    new ElementClassFilter(typeof(CurveElement)));
                if (dependents == null) return 0;

                Document doc = region.Document;
                foreach (ElementId id in dependents)
                {
                    var curveElement = doc.GetElement(id) as CurveElement;
                    if (curveElement == null) continue;

                    Curve curve = curveElement.GeometryCurve;
                    if (curve == null) continue;

                    found++;
                    Tessellate(curve, segments);
                }
            }
            catch (Exception)
            {
                segments.Clear();
                return 0;
            }

            return found;
        }

        private static void CollectSegments(GeometryElement geometry, List<XYZ[]> segments)
        {
            foreach (GeometryObject go in geometry)
            {
                var curve = go as Curve;
                if (curve != null)
                {
                    Tessellate(curve, segments);
                    continue;
                }

                var instance = go as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement nested = instance.GetInstanceGeometry();
                    if (nested != null) CollectSegments(nested, segments);
                }
            }
        }

        private static void Tessellate(Curve curve, List<XYZ[]> segments)
        {
            try
            {
                IList<XYZ> points = curve.Tessellate();
                for (int i = 1; i < points.Count; i++)
                {
                    XYZ a = points[i - 1], b = points[i];
                    if (Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9) continue;
                    segments.Add(new[] { new XYZ(a.X, a.Y, 0), new XYZ(b.X, b.Y, 0) });
                }
            }
            catch (Exception)
            {
                // skip this curve
            }
        }

        private static void SetExtents(ViewBand band, List<XYZ[]> segments)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;

            foreach (XYZ[] segment in segments)
                foreach (XYZ p in segment)
                {
                    if (p.X < minX) minX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y > maxY) maxY = p.Y;
                }

            band.MinX = minX; band.MinY = minY;
            band.MaxX = maxX; band.MaxY = maxY;
        }
    }
}
