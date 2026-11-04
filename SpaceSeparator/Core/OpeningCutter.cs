using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>A transfer grille reduced to its plan position.</summary>
    public sealed class GrilleRef
    {
        public XYZ Point { get; set; }
        public string SourceName { get; set; }
        public string FamilyName { get; set; }
        public string TypeName { get; set; }
        public long Id { get; set; }
        /// <summary>Elevation range of the instance in host coordinates.</summary>
        public double MinZ { get; set; } = double.NaN;
        public double MaxZ { get; set; } = double.NaN;
        /// <summary>True when the plan position came from the bounding box, not from a LocationPoint.</summary>
        public bool FromBoundingBox { get; set; }
        /// <summary>Host element the family sits on, when it has one.</summary>
        public string HostName { get; set; }
        /// <summary>Band the grille stands in: a plan region, or the view range.</summary>
        public string Band { get; set; }
    }

    /// <summary>What the family-name scan actually saw, for diagnosing misses.</summary>
    public sealed class GrilleScanReport
    {
        /// <summary>Cap on the distinct family names tallied, so the log stays readable.</summary>
        public const int MaxTallied = 400;

        public int InstancesScanned { get; set; }
        public int OutsideBand { get; set; }
        /// <summary>Grilles outside the plan regions picked before the run.</summary>
        public int OutsideScope { get; set; }
        /// <summary>Matched by name but with no usable plan position.</summary>
        public int NoPosition { get; set; }
        public List<string> Sources { get; } = new List<string>();
        public List<string> MatchedFamilies { get; } = new List<string>();
        /// <summary>Family names that look related but did not match the filter.</summary>
        public List<string> NearMisses { get; } = new List<string>();

        /// <summary>
        /// Every family name seen and how often, per source document. This is what
        /// answers "the grilles are on the view, why were none found" — the real
        /// name of the family shows up here even when the filter misses it.
        /// </summary>
        public Dictionary<string, int> FamilyTally { get; } = new Dictionary<string, int>();
        /// <summary>Instances matched by name but rejected by the view band, with their elevations.</summary>
        public List<string> BandRejects { get; } = new List<string>();

        public void Tally(string source, string familyName)
        {
            string key = (source ?? "?") + " | " + (familyName ?? "(без имени)");
            int count;
            if (FamilyTally.TryGetValue(key, out count)) FamilyTally[key] = count + 1;
            else if (FamilyTally.Count < MaxTallied) FamilyTally[key] = 1;
        }
    }

    /// <summary>Where one grille ended up relative to the contour.</summary>
    public sealed class GrilleCutRecord
    {
        public GrilleRef Grille { get; set; }
        /// <summary>Distance to the closest contour line, in internal units.</summary>
        public double NearestDistance { get; set; } = double.MaxValue;
        /// <summary>Contour lines that were actually cut for this grille.</summary>
        public int CurvesCut { get; set; }
        /// <summary>The closest contour lines: distance, midpoint, length.</summary>
        public List<string> Nearest { get; } = new List<string>();
    }

    public sealed class CutReport
    {
        public List<Curve> Curves { get; set; } = new List<Curve>();
        public int GrillesFound { get; set; }
        /// <summary>Grilles that landed on at least one contour line.</summary>
        public int GrillesSnapped { get; set; }
        public int CurvesRemoved { get; set; }
        public int CurvesTrimmed { get; set; }
        /// <summary>Pieces dropped for being shorter than the short-curve tolerance.</summary>
        public int PiecesTooShort { get; set; }
        /// <summary>Per-grille outcome, in the order the grilles were collected.</summary>
        public List<GrilleCutRecord> Records { get; } = new List<GrilleCutRecord>();
    }

    /// <summary>
    /// Finds transfer-grille families and cuts a gap in the wall contour where they
    /// sit, so that a Space flows through the wall.
    ///
    /// The gap is placed by projecting the grille onto the contour lines: any line
    /// running within SnapTolerance of the grille gets a window of CutSize centred
    /// on the projection. Snapping to the contour rather than boxing the grille
    /// means the family size, the insertion point offset and the wall thickness all
    /// stop mattering: both faces of the wall fall inside the tolerance and both
    /// get cut.
    /// </summary>
    public static class OpeningCutter
    {
        /// <summary>Matched against family and type name, ignoring case and separators.</summary>
        public const string DefaultFamilyNamePart = "AT_OverFlow";

        /// <summary>Length of the gap along the wall.</summary>
        public const double DefaultCutSize = 500.0 / 304.8;

        /// <summary>
        /// How far a contour line may run from the grille and still be cut. It has
        /// to cover the full wall thickness, because a face-hosted family sits on
        /// one face while the opposite face line is a whole thickness away.
        /// </summary>
        public const double DefaultSnapTolerance = 500.0 / 304.8;

        private const string NearMissHint = "flow";
        private const int MaxReportedNames = 12;
        /// <summary>Closest contour lines kept per grille for the diagnostic log.</summary>
        private const int NearestKept = 3;

        // ──────────────────────────────────────────────────────────────
        // Collection
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Finds the grille instances on the view. <paramref name="familyNames"/>
        /// are matched one by one as normalised fragments of the family or type
        /// name, so both a fragment typed by hand and a whole family name picked
        /// from the model work; an empty list matches nothing, which is how the
        /// window switches the cut off per family rather than wholesale.
        /// </summary>
        public static List<GrilleRef> CollectGrilles(Document doc, View view,
            IList<ViewBand> bands, IList<string> familyNames, ICollection<long> linkIds,
            GrilleScanReport report)
        {
            report = report ?? new GrilleScanReport();
            var grilles = new List<GrilleRef>();

            List<string> needles = Needles(familyNames);
            if (needles.Count == 0) return grilles;

            // Host document: the view-based collector is the definition of
            // "visible on this view", so the elevation band is not applied on top of
            // it. Revit has already answered the only question that matters — a
            // grille sitting between the cut plane and the top of the view range is
            // on screen and must cut the contour, whatever the walls' own band is.
            AddFrom(new FilteredElementCollector(doc, view.Id), doc.Title,
                Transform.Identity, bands, needles, grilles, report, false);

            var links = new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>();

            foreach (RevitLinkInstance link in links)
            {
                // The same links the walls come from: a grille in a link nobody is
                // tracing has no contour to cut.
                if (linkIds != null && !linkIds.Contains(RevitCompat.IdValue(link.Id))) continue;

                Document linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;

                // Links carry no view filter, so the band is the only visibility test.
                AddFrom(new FilteredElementCollector(linkDoc), link.Name,
                    link.GetTotalTransform(), bands, needles, grilles, report, true);
            }

            return grilles;
        }

        private static void AddFrom(FilteredElementCollector collector, string sourceName,
            Transform tf, IList<ViewBand> bands,
            IList<string> needles, List<GrilleRef> grilles, GrilleScanReport report,
            bool applyBand)
        {
            int found = 0;

            var instances = collector
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>();

            foreach (FamilyInstance instance in instances)
            {
                report.InstancesScanned++;

                FamilySymbol symbol = instance.Symbol;
                if (symbol == null) continue;

                string familyName = symbol.FamilyName ?? string.Empty;
                string typeName = symbol.Name ?? string.Empty;

                report.Tally(sourceName, familyName);

                if (!Matches(familyName, typeName, needles))
                {
                    RecordNearMiss(familyName, report);
                    continue;
                }

                XYZ point;
                double minZ, maxZ;
                bool fromBox;
                if (!PlanPosition(instance, tf, out point, out minZ, out maxZ, out fromBox))
                {
                    report.NoPosition++;
                    continue;
                }

                // The range that rules where the grille stands: a plan region if it
                // sits inside one, otherwise the view range.
                ViewBand band = Governing(bands, point);

                // Selection mode leaves no band outside the picked regions, and the
                // plan restriction applies whatever document the grille lives in.
                if (band == null && ViewBands.IsScoped(bands))
                {
                    report.OutsideScope++;
                    continue;
                }

                if (applyBand && band != null && !band.AcceptsSpan(minZ, maxZ))
                {
                    report.OutsideBand++;
                    if (report.BandRejects.Count < MaxReportedNames)
                        report.BandRejects.Add(string.Format(
                            "id {0}, {1}, отметки {2} … {3} мм, диапазон {4} … {5} мм ({6})",
                            RevitCompat.IdValue(instance.Id), familyName,
                            DiagnosticLog.Mm(minZ), DiagnosticLog.Mm(maxZ),
                            DiagnosticLog.Mm(band.Min), DiagnosticLog.Mm(band.Max),
                            band.Label));
                    continue;
                }

                found++;
                if (!report.MatchedFamilies.Contains(familyName))
                    report.MatchedFamilies.Add(familyName);

                grilles.Add(new GrilleRef
                {
                    Point = point,
                    SourceName = sourceName,
                    FamilyName = familyName,
                    TypeName = typeName,
                    Id = RevitCompat.IdValue(instance.Id),
                    MinZ = minZ,
                    MaxZ = maxZ,
                    FromBoundingBox = fromBox,
                    HostName = DescribeHost(instance),
                    Band = band != null ? band.Label : "—"
                });
            }

            if (found > 0) report.Sources.Add($"{sourceName}: {found} шт.");
        }

        /// <summary>Band whose plan area contains the point; the view range if none does.</summary>
        private static ViewBand Governing(IList<ViewBand> bands, XYZ point)
        {
            if (bands == null) return null;

            ViewBand main = null;
            foreach (ViewBand band in bands)
            {
                if (band.IsMain) { main = band; continue; }
                if (band.ContainsPlan(point)) return band;
            }
            return main;
        }

        private static string DescribeHost(FamilyInstance instance)
        {
            try
            {
                Element host = instance.Host;
                if (host == null) return null;
                return host.GetType().Name + " id " + RevitCompat.IdValue(host.Id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Insertion point where the family has one, since it sits in the wall.
        /// The bounding-box centre is only a fallback: a duct stub or a flange
        /// drags it off the wall.
        /// </summary>
        private static bool PlanPosition(FamilyInstance instance, Transform tf,
            out XYZ point, out double minZ, out double maxZ, out bool fromBoundingBox)
        {
            point = null;
            minZ = double.MaxValue;
            maxZ = double.MinValue;
            fromBoundingBox = false;

            BoundingBoxXYZ box = instance.get_BoundingBox(null);
            if (box != null)
            {
                Transform total = tf.Multiply(box.Transform);
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;

                for (int i = 0; i < 8; i++)
                {
                    var local = new XYZ(
                        (i & 1) == 0 ? box.Min.X : box.Max.X,
                        (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                        (i & 4) == 0 ? box.Min.Z : box.Max.Z);
                    XYZ w = total.OfPoint(local);
                    if (w.X < minX) minX = w.X;
                    if (w.Y < minY) minY = w.Y;
                    if (w.Z < minZ) minZ = w.Z;
                    if (w.X > maxX) maxX = w.X;
                    if (w.Y > maxY) maxY = w.Y;
                    if (w.Z > maxZ) maxZ = w.Z;
                }

                point = new XYZ((minX + maxX) / 2.0, (minY + maxY) / 2.0, 0);
                fromBoundingBox = true;
            }

            var location = instance.Location as LocationPoint;
            if (location != null)
            {
                XYZ p = tf.OfPoint(location.Point);
                point = new XYZ(p.X, p.Y, 0);
                fromBoundingBox = false;
                if (minZ > maxZ) { minZ = p.Z; maxZ = p.Z; }
            }

            return point != null && minZ <= maxZ;
        }

        /// <summary>The search fragments, normalised once; blanks and duplicates dropped.</summary>
        private static List<string> Needles(IList<string> familyNames)
        {
            var needles = new List<string>();
            if (familyNames == null) return needles;

            foreach (string name in familyNames)
            {
                string needle = Normalize(name);
                if (needle.Length == 0 || needles.Contains(needle)) continue;
                needles.Add(needle);
            }
            return needles;
        }

        private static bool Matches(string familyName, string typeName, IList<string> needles)
        {
            string family = Normalize(familyName);
            string type = Normalize(typeName);

            foreach (string needle in needles)
                if (family.Contains(needle) || type.Contains(needle)) return true;

            return false;
        }

        private static void RecordNearMiss(string familyName, GrilleScanReport report)
        {
            if (string.IsNullOrEmpty(familyName)) return;
            if (report.NearMisses.Count >= MaxReportedNames) return;
            if (!Normalize(familyName).Contains(NearMissHint)) return;
            if (report.NearMisses.Contains(familyName)) return;
            report.NearMisses.Add(familyName);
        }

        /// <summary>
        /// Lower case, letters and digits only, so that "AT-Over Flow" still
        /// matches "AT_OverFlow".
        /// </summary>
        private static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        // ──────────────────────────────────────────────────────────────
        // Cutting
        // ──────────────────────────────────────────────────────────────

        public static CutReport Apply(IList<Curve> curves, IList<GrilleRef> grilles,
            double shortCurveTolerance, double cutSize, double snapTolerance)
        {
            var report = new CutReport { GrillesFound = grilles.Count };

            // One record per grille regardless of outcome: a grille that cut nothing
            // is exactly the case that has to be explainable afterwards.
            foreach (GrilleRef grille in grilles)
                report.Records.Add(new GrilleCutRecord { Grille = grille });

            if (grilles.Count == 0)
            {
                report.Curves.AddRange(curves);
                return report;
            }

            var snapped = new bool[grilles.Count];
            // Closest contour lines per grille, kept for the log.
            var nearest = new List<KeyValuePair<double, string>>[grilles.Count];
            for (int i = 0; i < grilles.Count; i++)
                nearest[i] = new List<KeyValuePair<double, string>>();

            foreach (Curve curve in curves)
            {
                var inside = new List<Interval>();

                for (int i = 0; i < grilles.Count; i++)
                {
                    Interval window;
                    double distance;
                    bool hit = TryWindow(curve, grilles[i].Point, cutSize, snapTolerance,
                        out window, out distance);

                    if (!double.IsNaN(distance))
                    {
                        GrilleCutRecord record = report.Records[i];
                        if (distance < record.NearestDistance) record.NearestDistance = distance;
                        Remember(nearest[i], distance, curve);
                    }

                    if (!hit) continue;

                    inside.Add(window);
                    snapped[i] = true;
                    report.Records[i].CurvesCut++;
                }

                if (inside.Count == 0)
                {
                    report.Curves.Add(curve);
                    continue;
                }

                List<Interval> keep = Complement(Merge(inside));
                if (keep.Count == 0)
                {
                    report.CurvesRemoved++;
                    continue;
                }

                report.CurvesTrimmed++;

                double p0 = curve.GetEndParameter(0);
                double p1 = curve.GetEndParameter(1);

                foreach (Interval part in keep)
                {
                    Curve piece = curve.Clone();
                    piece.MakeBound(p0 + (p1 - p0) * part.Start, p0 + (p1 - p0) * part.End);
                    if (piece.Length >= shortCurveTolerance) report.Curves.Add(piece);
                    else report.PiecesTooShort++;
                }
            }

            for (int i = 0; i < grilles.Count; i++)
            {
                nearest[i].Sort((a, b) => a.Key.CompareTo(b.Key));
                foreach (var hit in nearest[i]) report.Records[i].Nearest.Add(hit.Value);
            }

            report.GrillesSnapped = snapped.Count(s => s);
            return report;
        }

        /// <summary>Keeps the NearestKept closest lines seen so far for one grille.</summary>
        private static void Remember(List<KeyValuePair<double, string>> kept, double distance, Curve curve)
        {
            if (kept.Count >= NearestKept)
            {
                double worst = kept.Max(k => k.Key);
                if (distance >= worst) return;
                kept.RemoveAll(k => k.Key == worst);
            }

            XYZ mid;
            try { mid = curve.Evaluate(0.5, true); }
            catch (Exception) { mid = curve.GetEndPoint(0); }

            kept.Add(new KeyValuePair<double, string>(distance, string.Format(
                "{0} мм до линии, середина {1}, длина {2} мм",
                DiagnosticLog.Mm(distance), DiagnosticLog.Xy(mid),
                DiagnosticLog.Mm(curve.Length))));
        }

        /// <summary>
        /// Window to remove from the curve: CutSize of arc length centred on the
        /// projection of the grille, provided the curve runs close enough to it.
        /// <paramref name="distance"/> reports the plan distance from the grille to
        /// the curve whenever it could be measured at all, so a grille that missed
        /// can be told from one that was never projected.
        /// </summary>
        private static bool TryWindow(Curve curve, XYZ grille,
            double cutSize, double snapTolerance, out Interval interval, out double distance)
        {
            interval = new Interval(0, 0);
            distance = double.NaN;

            double length = curve.Length;
            if (length < 1e-9) return false;

            var probe = new XYZ(grille.X, grille.Y, curve.GetEndPoint(0).Z);

            IntersectionResult projection;
            try { projection = curve.Project(probe); }
            catch (Exception) { return false; }
            if (projection == null) return false;

            XYZ hit = projection.XYZPoint;
            double dx = hit.X - probe.X;
            double dy = hit.Y - probe.Y;
            distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance > snapTolerance) return false;

            double centre;
            try { centre = curve.ComputeNormalizedParameter(projection.Parameter); }
            catch (Exception) { return false; }

            double half = (cutSize / 2.0) / length;
            double start = Math.Max(0.0, centre - half);
            double end = Math.Min(1.0, centre + half);
            if (end <= start) return false;

            interval = new Interval(start, end);
            return true;
        }

        private struct Interval
        {
            public double Start;
            public double End;
            public Interval(double start, double end) { Start = start; End = end; }
        }

        private static List<Interval> Merge(List<Interval> intervals)
        {
            var sorted = intervals.OrderBy(i => i.Start).ToList();
            var merged = new List<Interval>();

            foreach (Interval interval in sorted)
            {
                if (merged.Count > 0 && interval.Start <= merged[merged.Count - 1].End)
                {
                    Interval last = merged[merged.Count - 1];
                    if (interval.End > last.End)
                        merged[merged.Count - 1] = new Interval(last.Start, interval.End);
                }
                else
                {
                    merged.Add(interval);
                }
            }

            return merged;
        }

        private static List<Interval> Complement(List<Interval> merged)
        {
            var keep = new List<Interval>();
            double cursor = 0.0;

            foreach (Interval interval in merged)
            {
                if (interval.Start > cursor) keep.Add(new Interval(cursor, interval.Start));
                cursor = Math.Max(cursor, interval.End);
            }

            if (cursor < 1.0) keep.Add(new Interval(cursor, 1.0));

            return keep.Where(i => i.End - i.Start > 1e-9).ToList();
        }
    }
}
