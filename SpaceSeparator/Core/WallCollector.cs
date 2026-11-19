using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// A wall together with the transform that maps it into host document coordinates.
    /// Host walls carry an identity transform.
    /// </summary>
    public sealed class WallRef
    {
        /// <summary>
        /// Any element of the Walls category — a Wall, or a loaded/in-place family
        /// categorised as Walls (those have a LocationPoint and no level).
        /// </summary>
        public Element Element { get; set; }
        public Wall AsWall { get { return Element as Wall; } }
        public Transform Transform { get; set; }
        public string SourceName { get; set; }
        /// <summary>Base level name as it is called in the wall's own document.</summary>
        public string LevelName { get; set; }
        /// <summary>Base level elevation mapped into host coordinates.</summary>
        public double LevelElevationHost { get; set; }
        public bool IsLinked { get; set; }
    }

    public sealed class CollectOptions
    {
        public bool IncludeHostWalls { get; set; } = true;

        /// <summary>
        /// RVT link instances whose walls are traced, by element id. null means
        /// every link visible on the view; an empty set means none of them.
        /// </summary>
        public HashSet<long> LinkIds { get; set; }

        /// <summary>Link names behind <see cref="LinkIds"/>, carried for the log only.</summary>
        public List<string> LinkNames { get; set; } = new List<string>();
        /// <summary>Skip walls whose "Room Bounding" flag is off.</summary>
        public bool OnlyRoomBounding { get; set; } = true;
        /// <summary>
        /// Walls shorter than this are ignored. Stubs and offcuts left over in a
        /// model are not real space boundaries, and near the top of the view range
        /// they leak fragments of the storey above into the contour.
        /// </summary>
        public double MinWallHeight { get; set; } = 1500.0 / 304.8;

        /// <summary>
        /// Scope boxes picked before the run. Empty means no plan restriction;
        /// otherwise a wall has to overlap at least one of them.
        /// </summary>
        public List<ScopeRegion> ScopeBoxes { get; set; } = new List<ScopeRegion>();

        public bool AcceptsLink(long linkId)
        {
            return LinkIds == null || LinkIds.Contains(linkId);
        }

        /// <summary>True when no link can pass, so the links need not be walked at all.</summary>
        public bool AnyLinks
        {
            get { return LinkIds == null || LinkIds.Count > 0; }
        }
    }

    /// <summary>One candidate wall and the verdict the filters passed on it.</summary>
    public sealed class WallProbe
    {
        public long Id { get; set; }
        public string Source { get; set; }
        public string TypeName { get; set; }
        public string LevelName { get; set; }
        /// <summary>False for families merely categorised as Walls.</summary>
        public bool IsWall { get; set; }
        public bool RoomBounding { get; set; }
        /// <summary>Location curve length, NaN for point-located elements.</summary>
        public double Length { get; set; } = double.NaN;
        public double MinZ { get; set; } = double.NaN;
        public double MaxZ { get; set; } = double.NaN;
        public double MinX { get; set; } = double.NaN;
        public double MinY { get; set; } = double.NaN;
        public double MaxX { get; set; } = double.NaN;
        public double MaxY { get; set; } = double.NaN;
        public bool Accepted { get; set; }
        /// <summary>Why it was dropped; null when accepted.</summary>
        public string Reason { get; set; }
        /// <summary>Band that decided the outcome: a plan region, or the view range.</summary>
        public string Band { get; set; }
        public double BandMin { get; set; } = double.NaN;
        public double BandMax { get; set; } = double.NaN;
    }

    /// <summary>Why walls were rejected — the first thing to look at when the
    /// contour comes out wrong.</summary>
    public sealed class CollectReport
    {
        /// <summary>Upper bound on recorded probes, so a huge link cannot blow up the log.</summary>
        public const int MaxProbes = 40000;

        public int NotRoomBounding { get; set; }
        public int NoBoundingBox { get; set; }
        public int TooShort { get; set; }
        public int OutsideBand { get; set; }
        public int OutsideCrop { get; set; }
        public int OutsideScope { get; set; }
        /// <summary>Walls outside the plan regions picked before the run.</summary>
        public int OutsideSelectedRegion { get; set; }
        public int Scanned { get; set; }
        /// <summary>Walls judged by a plan region rather than by the view range.</summary>
        public int JudgedByPlanRegion { get; set; }
        /// <summary>Probes dropped because the cap was reached.</summary>
        public int ProbesTruncated { get; set; }
        /// <summary>Per-wall verdicts, in the order the walls were examined.</summary>
        public List<WallProbe> Probes { get; } = new List<WallProbe>();

        public void Record(WallProbe probe)
        {
            if (Probes.Count < MaxProbes) Probes.Add(probe);
            else ProbesTruncated++;
        }
    }

    /// <summary>
    /// Collects the walls the view shows — from the active document and from RVT
    /// links visible in it. Selection is by the view's elevation range, not by the
    /// cut plane, so walls standing on a raised or sunken slab are not lost.
    /// </summary>
    public static class WallCollector
    {
        // A wall must overlap the view range by at least this much to count as
        // visible; anything less is a wall of the neighbouring storey touching
        // the boundary plane.
        private const double MinVisibleOverlap = 100.0 / 304.8;

        // Plan sampling density used to place a wall inside plan regions.
        private const double SampleStep = 1000.0 / 304.8;
        private const int MaxSamples = 200;

        public static List<WallRef> Collect(Document doc, View view,
            IList<ViewBand> bands, CollectOptions options, CollectReport report)
        {
            options = options ?? new CollectOptions();
            report = report ?? new CollectReport();
            var result = new List<WallRef>();

            if (options.IncludeHostWalls)
            {
                // View-based collector already honours view range, crop and visibility.
                var hostWalls = new FilteredElementCollector(doc, view.Id)
                    .OfCategory(BuiltInCategory.OST_Walls)
                    .WhereElementIsNotElementType();

                foreach (Element wall in hostWalls)
                {
                    WallProbe probe = Evaluate(wall, doc, Transform.Identity, doc.Title,
                        bands, view, options, report);
                    if (!probe.Accepted) continue;
                    result.Add(Describe(wall, doc, Transform.Identity, doc.Title, false));
                }
            }

            if (options.AnyLinks)
            {
                var links = new FilteredElementCollector(doc, view.Id)
                    .OfClass(typeof(RevitLinkInstance))
                    .Cast<RevitLinkInstance>();

                foreach (var link in links)
                {
                    // Which links to trace is the user's choice in the window; an
                    // architectural link carries the walls, a structural or MEP one
                    // only adds noise.
                    if (!options.AcceptsLink(RevitCompat.IdValue(link.Id))) continue;

                    Document linkDoc = link.GetLinkDocument();
                    if (linkDoc == null) continue; // unloaded link

                    Transform tf = link.GetTotalTransform();

                    var linkedWalls = new FilteredElementCollector(linkDoc)
                        .OfCategory(BuiltInCategory.OST_Walls)
                        .WhereElementIsNotElementType();

                    foreach (Element wall in linkedWalls)
                    {
                        WallProbe probe = Evaluate(wall, linkDoc, tf, link.Name,
                            bands, view, options, report);
                        if (!probe.Accepted) continue;
                        result.Add(Describe(wall, linkDoc, tf, link.Name, true));
                    }
                }
            }

            return result;
        }

        private static WallRef Describe(Element wall, Document ownerDoc, Transform tf,
            string sourceName, bool isLinked)
        {
            var level = ownerDoc.GetElement(wall.LevelId) as Level;
            double hostElevation = level != null
                ? tf.OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z
                : double.NaN;

            return new WallRef
            {
                Element = wall,
                Transform = tf,
                SourceName = sourceName,
                IsLinked = isLinked,
                LevelName = level != null ? level.Name : "(нет уровня)",
                LevelElevationHost = hostElevation
            };
        }

        /// <summary>
        /// Runs every filter over one candidate wall and records the verdict, so a
        /// wall that is visible on screen but missing from the contour can be traced
        /// back to the exact test that dropped it.
        /// </summary>
        private static WallProbe Evaluate(Element wall, Document ownerDoc, Transform tf,
            string sourceName, IList<ViewBand> bands, View view,
            CollectOptions options, CollectReport report)
        {
            report.Scanned++;

            var probe = new WallProbe
            {
                Id = RevitCompat.IdValue(wall.Id),
                Source = sourceName,
                IsWall = wall is Wall,
                TypeName = DescribeType(ownerDoc, wall),
                LevelName = DescribeLevel(ownerDoc, wall),
                RoomBounding = IsRoomBounding(wall),
                Length = LocationLength(wall)
            };
            report.Record(probe);

            if (options.OnlyRoomBounding && !probe.RoomBounding)
            {
                report.NotRoomBounding++;
                probe.Reason = "не Room Bounding";
                return probe;
            }

            double minX, minY, minZ, maxX, maxY, maxZ;
            if (!WorldExtents(wall, tf, out minX, out minY, out minZ,
                    out maxX, out maxY, out maxZ))
            {
                report.NoBoundingBox++;
                probe.Reason = "нет габаритного контейнера";
                return probe;
            }

            probe.MinX = minX; probe.MinY = minY; probe.MaxX = maxX; probe.MaxY = maxY;
            probe.MinZ = minZ; probe.MaxZ = maxZ;

            if (maxZ - minZ < options.MinWallHeight)
            {
                report.TooShort++;
                probe.Reason = "ниже порога высоты";
                return probe;
            }

            // Which ranges rule where this wall stands: a plan region overrides the
            // view range inside its boundary, so the wall is judged exactly as the
            // user sees it on screen.
            List<XYZ> samples = PlanSamples(wall, tf, minX, minY, maxX, maxY);
            List<ViewBand> governing = ViewBands.Governing(bands, samples);

            ViewBand decided = null;
            foreach (ViewBand band in governing)
            {
                if (!band.AcceptsWall(minZ, maxZ, MinVisibleOverlap)) continue;
                decided = band;
                break;
            }

            if (decided == null)
            {
                ViewBand nearest = governing.Count > 0 ? governing[0] : null;
                if (nearest == null)
                {
                    // Selection mode: no band rules here, so the wall is simply
                    // outside the area the user picked.
                    report.OutsideSelectedRegion++;
                    probe.Band = "—";
                    probe.Reason = "вне границ выбранной области";
                    return probe;
                }

                report.OutsideBand++;
                probe.Band = nearest.Label;
                probe.BandMin = nearest.Min;
                probe.BandMax = nearest.Max;
                probe.Reason = (minZ >= nearest.Max - MinVisibleOverlap
                    ? "выше диапазона"
                    : "ниже диапазона") + " (" + nearest.Label + ")";
                return probe;
            }

            probe.Band = decided.Label;
            probe.BandMin = decided.Min;
            probe.BandMax = decided.Max;
            if (!decided.IsMain) report.JudgedByPlanRegion++;

            if (!WithinCrop(view, minX, minY, maxX, maxY))
            {
                report.OutsideCrop++;
                probe.Reason = "вне подрезки вида";
                return probe;
            }

            if (!ScopeRegion.AnyOverlaps(options.ScopeBoxes, minX, minY, maxX, maxY))
            {
                report.OutsideScope++;
                probe.Reason = "вне выбранного scope box";
                return probe;
            }

            probe.Accepted = true;
            return probe;
        }

        /// <summary>
        /// Points along the wall in plan, used to find out which plan regions it
        /// stands in. Sampled about every metre so a wall crossing a small region
        /// is not stepped over, and capped so a very long wall stays cheap.
        /// </summary>
        private static List<XYZ> PlanSamples(Element wall, Transform tf,
            double minX, double minY, double maxX, double maxY)
        {
            var samples = new List<XYZ>();

            try
            {
                var location = wall.Location as LocationCurve;
                if (location != null && location.Curve != null)
                {
                    Curve curve = location.Curve;
                    if (tf != null && !tf.IsIdentity) curve = curve.CreateTransformed(tf);

                    int count = (int)Math.Ceiling(curve.Length / SampleStep);
                    if (count < 4) count = 4;
                    if (count > MaxSamples) count = MaxSamples;

                    for (int i = 0; i <= count; i++)
                    {
                        XYZ p = curve.Evaluate(i / (double)count, true);
                        samples.Add(new XYZ(p.X, p.Y, 0));
                    }
                }
            }
            catch (Exception)
            {
                // fall back to the bounding box below
            }

            if (samples.Count == 0)
            {
                samples.Add(new XYZ((minX + maxX) / 2.0, (minY + maxY) / 2.0, 0));
                samples.Add(new XYZ(minX, minY, 0));
                samples.Add(new XYZ(maxX, minY, 0));
                samples.Add(new XYZ(maxX, maxY, 0));
                samples.Add(new XYZ(minX, maxY, 0));
            }

            return samples;
        }

        private static string DescribeType(Document ownerDoc, Element wall)
        {
            try
            {
                var type = ownerDoc.GetElement(wall.GetTypeId()) as ElementType;
                if (type == null) return wall.Name ?? "?";
                string family = type.FamilyName;
                return string.IsNullOrEmpty(family) ? type.Name : family + " : " + type.Name;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string DescribeLevel(Document ownerDoc, Element wall)
        {
            try
            {
                var level = ownerDoc.GetElement(wall.LevelId) as Level;
                return level != null ? level.Name : "(нет уровня)";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static double LocationLength(Element wall)
        {
            try
            {
                var location = wall.Location as LocationCurve;
                return location != null && location.Curve != null
                    ? location.Curve.Length : double.NaN;
            }
            catch (Exception)
            {
                return double.NaN;
            }
        }

        private static bool IsRoomBounding(Element wall)
        {
            var p = wall.get_Parameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING);
            // Missing parameter (families categorised as Walls) -> keep the element
            // rather than silently dropping it.
            return p == null || p.AsInteger() != 0;
        }

        /// <summary>
        /// Rejects elements outside the active crop region. Host walls are already
        /// filtered by the view-based collector; linked walls are not.
        /// </summary>
        private static bool WithinCrop(View view, double minX, double minY, double maxX, double maxY)
        {
            if (view == null || !view.CropBoxActive) return true;

            BoundingBoxXYZ crop = view.CropBox;
            if (crop == null) return true;

            double cropMinX = double.MaxValue, cropMinY = double.MaxValue;
            double cropMaxX = double.MinValue, cropMaxY = double.MinValue;
            Transform t = crop.Transform;

            for (int i = 0; i < 8; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? crop.Min.X : crop.Max.X,
                    (i & 2) == 0 ? crop.Min.Y : crop.Max.Y,
                    (i & 4) == 0 ? crop.Min.Z : crop.Max.Z);
                XYZ w = t.OfPoint(local);
                if (w.X < cropMinX) cropMinX = w.X;
                if (w.Y < cropMinY) cropMinY = w.Y;
                if (w.X > cropMaxX) cropMaxX = w.X;
                if (w.Y > cropMaxY) cropMaxY = w.Y;
            }

            return maxX >= cropMinX && minX <= cropMaxX
                   && maxY >= cropMinY && minY <= cropMaxY;
        }

        /// <summary>Bounding box of the element mapped into host coordinates.</summary>
        internal static bool WorldExtents(Element element, Transform tf,
            out double minX, out double minY, out double minZ,
            out double maxX, out double maxY, out double maxZ)
        {
            minX = minY = minZ = double.MaxValue;
            maxX = maxY = maxZ = double.MinValue;

            BoundingBoxXYZ bb = element.get_BoundingBox(null);
            if (bb == null) return false;

            Transform total = tf.Multiply(bb.Transform);

            for (int i = 0; i < 8; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                    (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                    (i & 4) == 0 ? bb.Min.Z : bb.Max.Z);
                XYZ w = total.OfPoint(local);
                if (w.X < minX) minX = w.X;
                if (w.Y < minY) minY = w.Y;
                if (w.Z < minZ) minZ = w.Z;
                if (w.X > maxX) maxX = w.X;
                if (w.Y > maxY) maxY = w.Y;
                if (w.Z > maxZ) maxZ = w.Z;
            }

            return true;
        }

        /// <summary>
        /// Elevation range the view actually shows: from the lower of its bottom clip
        /// and view depth planes up to its top plane.
        ///
        /// A plane the view range pins to a real level plus an offset is taken
        /// literally — that is the range the user drew, and the walls and grilles
        /// inside it are the ones on screen. Only a plane left Unlimited (or set to
        /// "Level Above"/"Level Below", which the API reports as no level) falls back
        /// to a fixed band, and only that fallback is clamped to the neighbouring
        /// level, to keep the next storey out.
        ///
        /// The clamp must not touch an explicit plane: in a model where several
        /// buildings keep their own level series, the nearest level by elevation can
        /// belong to another wing and sit a few hundred millimetres away, which used
        /// to cut the band down to almost nothing.
        ///
        /// ProjectElevation, not Elevation: the latter is measured from the project
        /// base point and differs from the real model Z whenever the base point
        /// carries an elevation of its own.
        /// </summary>
        public static void ResolveVisibleBand(Document doc, ViewPlan view,
            out double bandMin, out double bandMax)
        {
            double baseZ = ModelElevation(view.GenLevel);
            bandMin = baseZ - 3000.0 / 304.8;
            bandMax = baseZ + 4000.0 / 304.8;

            PlanViewRange viewRange = null;
            try { viewRange = view.GetViewRange(); }
            catch (Exception) { }

            string source;
            ResolveBandFromRange(doc, viewRange, baseZ, out bandMin, out bandMax, out source);
        }

        /// <summary>
        /// Turns any plan view range — the view's own or a plan region's — into an
        /// elevation band, and says in <paramref name="source"/> how it got there.
        /// </summary>
        public static void ResolveBandFromRange(Document doc, PlanViewRange range,
            double baseZ, out double bandMin, out double bandMax, out string source)
        {
            bandMin = baseZ - 3000.0 / 304.8;
            bandMax = baseZ + 4000.0 / 304.8;

            bool topExplicit = false;
            bool bottomExplicit = false;

            if (range != null)
            {
                try
                {
                    double? top = PlaneElevation(doc, range, PlanViewPlane.TopClipPlane);
                    double? bottom = PlaneElevation(doc, range, PlanViewPlane.BottomClipPlane);
                    double? depth = PlaneElevation(doc, range, PlanViewPlane.ViewDepthPlane);

                    if (top.HasValue)
                    {
                        bandMax = top.Value;
                        topExplicit = true;
                    }

                    if (bottom.HasValue && depth.HasValue) bandMin = Math.Min(bottom.Value, depth.Value);
                    else if (bottom.HasValue) bandMin = bottom.Value;
                    else if (depth.HasValue) bandMin = depth.Value;
                    bottomExplicit = bottom.HasValue || depth.HasValue;
                }
                catch (Exception)
                {
                    // Keep the fallback band.
                }
            }

            if (!topExplicit)
            {
                double? above = NeighbourLevel(doc, baseZ, true);
                if (above.HasValue) bandMax = Math.Min(bandMax, above.Value);
            }

            if (!bottomExplicit)
            {
                double? below = NeighbourLevel(doc, baseZ, false);
                if (below.HasValue) bandMin = Math.Max(bandMin, below.Value);
            }

            if (bandMax < bandMin)
            {
                double swap = bandMax;
                bandMax = bandMin;
                bandMin = swap;
            }

            source = (topExplicit ? "верх явный" : "верх по соседнему уровню")
                     + ", " + (bottomExplicit ? "низ явный" : "низ по соседнему уровню");
        }

        /// <summary>Nearest level above or below the given elevation, if any.</summary>
        private static double? NeighbourLevel(Document doc, double fromZ, bool above)
        {
            const double gap = 1.0 / 304.8;

            var elevations = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .Select(l => l.ProjectElevation);

            if (above)
            {
                var candidates = elevations.Where(z => z > fromZ + gap).ToList();
                return candidates.Count == 0 ? (double?)null : candidates.Min();
            }

            var lower = elevations.Where(z => z < fromZ - gap).ToList();
            return lower.Count == 0 ? (double?)null : lower.Max();
        }

        private static double? PlaneElevation(Document doc, PlanViewRange range, PlanViewPlane plane)
        {
            try
            {
                ElementId levelId = range.GetLevelId(plane);
                var level = doc.GetElement(levelId) as Level;
                if (level == null) return null;   // unlimited / level above / level below
                return level.ProjectElevation + range.GetOffset(plane);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Level elevation in model (internal origin) coordinates.</summary>
        public static double ModelElevation(Level level)
        {
            return level != null ? level.ProjectElevation : 0.0;
        }
    }
}
