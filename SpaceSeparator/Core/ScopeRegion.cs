using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// A Scope Box selected before the run. It defines the whole working area:
    /// its plan outline says where to trace, its elevations say which storey.
    ///
    /// Unlike a plan region, whose view range the Revit API does not expose at all,
    /// a scope box carries real 3D extents that can be read — which is why it, and
    /// not the plan region, is what drives a run.
    ///
    /// The outline comes from the box own geometry rather than from
    /// get_BoundingBox(null): that call answers with an axis-aligned box in model
    /// coordinates, so a rotated scope box came out squared off to its envelope and
    /// the rotation was silently lost. The geometry gives the real corners.
    /// </summary>
    public sealed class ScopeRegion
    {
        /// <summary>Coordinates closer than this are the same corner.</summary>
        private const double CornerTolerance = 1.0 / 304.8;

        /// <summary>Direction is treated as axis-aligned within this much.</summary>
        private const double AxisTolerance = 1e-6;

        public string Name { get; private set; }

        /// <summary>Plan outline in model coordinates, rotation included.</summary>
        public List<XYZ[]> Segments { get; private set; }

        public double MinZ { get; private set; } = double.NaN;
        public double MaxZ { get; private set; } = double.NaN;
        public double MinX { get; private set; } = double.NaN;
        public double MinY { get; private set; } = double.NaN;
        public double MaxX { get; private set; } = double.NaN;
        public double MaxY { get; private set; } = double.NaN;

        /// <summary>How the extents were obtained, for the log.</summary>
        public string Source { get; private set; }

        /// <summary>True when the outline is not aligned to the model axes.</summary>
        public bool Rotated { get; private set; }

        /// <summary>
        /// True when the area was worked out from selected walls rather than read
        /// off a scope box. Such a region restricts the plan area only — its
        /// elevations are the view's, not an extent of its own.
        /// </summary>
        public bool DerivedFromSelection { get; private set; }

        /// <summary>Walls the area was built from; 0 for a real scope box.</summary>
        public int SourceElements { get; private set; }

        /// <summary>Corners of the plan outline, for the log.</summary>
        public List<XYZ> Corners { get; private set; } = new List<XYZ>();

        public double Height
        {
            get
            {
                return double.IsNaN(MinZ) || double.IsNaN(MaxZ) ? double.NaN : MaxZ - MinZ;
            }
        }

        /// <summary>
        /// A rectangular area from plain extents.
        /// </summary>
        public static ScopeRegion FromExtents(string name,
            double minX, double minY, double maxX, double maxY,
            double minZ, double maxZ, string source, int sourceElements)
        {
            var ring = new List<XYZ>
            {
                new XYZ(minX, minY, 0), new XYZ(maxX, minY, 0),
                new XYZ(maxX, maxY, 0), new XYZ(minX, maxY, 0)
            };

            return FromPolygon(name, ring, minZ, maxZ, source, sourceElements);
        }

        /// <summary>
        /// An area the user drew, with the elevations supplied by the caller.
        ///
        /// The corners are kept in the order they arrived, unlike the ring read off
        /// a scope box: those come out of the geometry unsorted and have to be put
        /// in order around their centroid, which would turn a concave outline the
        /// user drew deliberately into something else.
        /// </summary>
        public static ScopeRegion FromPolygon(string name, IList<XYZ> corners,
            double minZ, double maxZ, string source, int sourceElements)
        {
            if (corners == null || corners.Count < 3) return null;

            var ring = corners.Select(p => new XYZ(p.X, p.Y, 0)).ToList();

            var region = new ScopeRegion
            {
                Name = name,
                MinZ = minZ,
                MaxZ = maxZ,
                Source = source,
                DerivedFromSelection = true,
                SourceElements = sourceElements,
                Corners = ring,
                Segments = Ring(ring)
            };

            region.SetPlanExtents(ring);
            region.Rotated = !IsAxisAligned(region.Segments);
            return region;
        }

        public static ScopeRegion FromElement(Element element)
        {
            if (element == null) return null;

            var region = new ScopeRegion
            {
                Name = string.IsNullOrEmpty(SafeName(element)) ? "Scope Box" : SafeName(element)
            };

            if (region.FromGeometry(element)) return region;
            if (region.FromBoundingBox(element)) return region;
            return null;
        }

        /// <summary>Scope boxes among the currently selected elements.</summary>
        public static List<ScopeRegion> FromSelection(Document doc, ICollection<ElementId> selection)
        {
            var regions = new List<ScopeRegion>();
            if (selection == null) return regions;

            foreach (ElementId id in selection)
            {
                Element element = doc.GetElement(id);
                if (element == null || element.Category == null) continue;
                if (RevitCompat.IdValue(element.Category.Id)
                    != (long)BuiltInCategory.OST_VolumeOfInterest) continue;

                ScopeRegion region = FromElement(element);
                if (region != null) regions.Add(region);
            }

            return regions;
        }

        // ──────────────────────────────────────────────────────────────
        // Reading the box
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Real corners of the box, taken from its geometry. A scope box comes back
        /// as the lines of its edges, so the plan outline is the ring through the
        /// distinct XY corners and the storey is the Z span of the same points.
        /// </summary>
        private bool FromGeometry(Element element)
        {
            var points = new List<XYZ>();

            try
            {
                var options = new Options
                {
                    ComputeReferences = false,
                    IncludeNonVisibleObjects = true,
                    DetailLevel = ViewDetailLevel.Fine
                };

                GeometryElement geometry = element.get_Geometry(options);
                if (geometry == null) return false;
                CollectPoints(geometry, points);
            }
            catch (Exception)
            {
                return false;
            }

            if (points.Count < 4) return false;

            MinZ = points.Min(p => p.Z);
            MaxZ = points.Max(p => p.Z);

            List<XYZ> ring = PlanRing(points);
            if (ring.Count < 3) return false;

            Corners = ring;
            Segments = Ring(ring);
            SetPlanExtents(ring);
            Rotated = !IsAxisAligned(Segments);
            Source = "геометрия, углов " + ring.Count + (Rotated ? ", повёрнут" : ", по осям");
            return true;
        }

        /// <summary>
        /// Fallback for a box whose geometry could not be read. The transform is
        /// honoured if Revit supplies a rotated one, but this route is the reason a
        /// rotation can go missing, so it says so in the log.
        /// </summary>
        private bool FromBoundingBox(Element element)
        {
            BoundingBoxXYZ box;
            try { box = element.get_BoundingBox(null); }
            catch (Exception) { return false; }
            if (box == null) return false;

            Transform t = box.Transform ?? Transform.Identity;

            var corners = new List<XYZ>();
            for (int i = 0; i < 4; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    box.Min.Z);
                corners.Add(t.OfPoint(local));
            }

            var zs = new List<double>();
            for (int i = 0; i < 8; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z);
                zs.Add(t.OfPoint(local).Z);
            }

            MinZ = zs.Min();
            MaxZ = zs.Max();

            List<XYZ> ring = PlanRing(corners);
            if (ring.Count < 3) return false;

            Corners = ring;
            Segments = Ring(ring);
            SetPlanExtents(ring);
            Rotated = !IsAxisAligned(Segments);
            Source = "габарит" + (t.IsIdentity
                ? " с единичным преобразованием — поворот, если он есть, потерян"
                : " с преобразованием") + (Rotated ? ", повёрнут" : ", по осям");
            return true;
        }

        private static void CollectPoints(GeometryElement geometry, List<XYZ> points)
        {
            foreach (GeometryObject go in geometry)
            {
                var curve = go as Curve;
                if (curve != null)
                {
                    try
                    {
                        foreach (XYZ p in curve.Tessellate()) points.Add(p);
                    }
                    catch (Exception)
                    {
                        // skip this curve
                    }
                    continue;
                }

                var solid = go as Solid;
                if (solid != null)
                {
                    foreach (Edge edge in solid.Edges)
                    {
                        try
                        {
                            foreach (XYZ p in edge.Tessellate()) points.Add(p);
                        }
                        catch (Exception)
                        {
                            // skip this edge
                        }
                    }
                    continue;
                }

                var mesh = go as Mesh;
                if (mesh != null)
                {
                    for (int i = 0; i < mesh.Vertices.Count; i++) points.Add(mesh.Vertices[i]);
                    continue;
                }

                var instance = go as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement nested = instance.GetInstanceGeometry();
                    if (nested != null) CollectPoints(nested, points);
                }
            }
        }

        /// <summary>
        /// Distinct plan corners ordered around their centroid. For a box, which is
        /// what a scope box is, that ring is the exact outline whatever its rotation.
        /// </summary>
        private static List<XYZ> PlanRing(IList<XYZ> points)
        {
            var distinct = new List<XYZ>();

            foreach (XYZ p in points)
            {
                bool seen = false;
                foreach (XYZ kept in distinct)
                {
                    if (Math.Abs(kept.X - p.X) < CornerTolerance &&
                        Math.Abs(kept.Y - p.Y) < CornerTolerance)
                    {
                        seen = true;
                        break;
                    }
                }
                if (!seen) distinct.Add(new XYZ(p.X, p.Y, 0));
            }

            if (distinct.Count < 3) return distinct;

            double cx = distinct.Average(p => p.X);
            double cy = distinct.Average(p => p.Y);

            return distinct
                .OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx))
                .ToList();
        }

        private static List<XYZ[]> Ring(List<XYZ> corners)
        {
            var segments = new List<XYZ[]>();
            for (int i = 0; i < corners.Count; i++)
            {
                XYZ a = corners[i];
                XYZ b = corners[(i + 1) % corners.Count];
                segments.Add(new[] { a, b });
            }
            return segments;
        }

        private void SetPlanExtents(List<XYZ> ring)
        {
            MinX = ring.Min(p => p.X);
            MinY = ring.Min(p => p.Y);
            MaxX = ring.Max(p => p.X);
            MaxY = ring.Max(p => p.Y);
        }

        private static bool IsAxisAligned(List<XYZ[]> segments)
        {
            foreach (XYZ[] segment in segments)
            {
                double dx = Math.Abs(segment[1].X - segment[0].X);
                double dy = Math.Abs(segment[1].Y - segment[0].Y);
                if (dx > AxisTolerance && dy > AxisTolerance) return false;
            }
            return true;
        }

        private static string SafeName(Element element)
        {
            try { return element.Name ?? string.Empty; }
            catch (Exception) { return string.Empty; }
        }

        // ──────────────────────────────────────────────────────────────
        // Tests
        // ──────────────────────────────────────────────────────────────

        /// <summary>True when the point lies inside the plan outline.</summary>
        public bool ContainsPlan(XYZ p)
        {
            if (Segments == null || p == null) return false;
            if (p.X < MinX || p.X > MaxX || p.Y < MinY || p.Y > MaxY) return false;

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

        /// <summary>
        /// True when the given world-space plan extents overlap the outline.
        /// Separating-axis test, so a rotated box is compared as the rotated
        /// rectangle it is rather than as its envelope.
        /// </summary>
        public bool OverlapsPlan(double minX, double minY, double maxX, double maxY)
        {
            if (Corners == null || Corners.Count < 3) return true;

            var boxCorners = new List<XYZ>
            {
                new XYZ(minX, minY, 0), new XYZ(maxX, minY, 0),
                new XYZ(maxX, maxY, 0), new XYZ(minX, maxY, 0)
            };

            // Model axes, then the outline own edge directions.
            var axes = new List<XYZ> { XYZ.BasisX, XYZ.BasisY };
            for (int i = 0; i < Corners.Count; i++)
            {
                XYZ a = Corners[i];
                XYZ b = Corners[(i + 1) % Corners.Count];
                var edge = new XYZ(b.X - a.X, b.Y - a.Y, 0);
                double length = Math.Sqrt(edge.X * edge.X + edge.Y * edge.Y);
                if (length < AxisTolerance) continue;
                axes.Add(new XYZ(-edge.Y / length, edge.X / length, 0));
            }

            foreach (XYZ axis in axes)
            {
                double minA, maxA, minB, maxB;
                Project(Corners, axis, out minA, out maxA);
                Project(boxCorners, axis, out minB, out maxB);
                if (maxA < minB || maxB < minA) return false;   // a gap: no overlap
            }

            return true;
        }

        private static void Project(IList<XYZ> points, XYZ axis, out double min, out double max)
        {
            min = double.MaxValue;
            max = double.MinValue;
            foreach (XYZ p in points)
            {
                double d = p.X * axis.X + p.Y * axis.Y;
                if (d < min) min = d;
                if (d > max) max = d;
            }
        }

        public static bool AnyOverlaps(IList<ScopeRegion> regions,
            double minX, double minY, double maxX, double maxY)
        {
            if (regions == null || regions.Count == 0) return true; // no scope = no filter
            return regions.Any(r => r.OverlapsPlan(minX, minY, maxX, maxY));
        }

        /// <summary>One-line description for the dialog and the log.</summary>
        public string Describe()
        {
            return Name + ": отметки " + DiagnosticLog.Mm(MinZ) + " … " + DiagnosticLog.Mm(MaxZ) +
                   " мм (высота " + DiagnosticLog.Mm(Height) + "), " +
                   (Rotated ? "повёрнут" : "по осям") +
                   ", углов " + (Corners != null ? Corners.Count : 0) +
                   " [" + Source + "]";
        }

        /// <summary>Corner coordinates in millimetres, for the log.</summary>
        public string DescribeCorners()
        {
            if (Corners == null || Corners.Count == 0) return "—";
            return string.Join("  ", Corners.Select(p => "(" +
                DiagnosticLog.Mm(p.X) + ", " + DiagnosticLog.Mm(p.Y) + ")")
                .ToArray());
        }
    }
}
