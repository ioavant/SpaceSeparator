using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    public sealed class OutlineResult
    {
        /// <summary>Contour curves, flattened to the requested output elevation.</summary>
        public List<Curve> Curves { get; } = new List<Curve>();
        public int WallsProcessed { get; set; }
        public int WallsSkipped { get; set; }
        /// <summary>Walls whose true section failed and fell back to the silhouette.</summary>
        public int SilhouetteFallbacks { get; set; }
        /// <summary>Walls with no usable solid at all, outlined from the location curve.</summary>
        public int FootprintFallbacks { get; set; }
        public int BooleanFailures { get; set; }
        /// <summary>Walls whose door/window openings were sealed back up.</summary>
        public int OpeningsFilled { get; set; }
        /// <summary>Walls where an opening could not be sealed — those leave a gap.</summary>
        public int OpeningsUnsealed { get; set; }
        /// <summary>Openings plugged with the wall silhouette.</summary>
        public int OpeningPlugs { get; set; }
        /// <summary>Lowest section elevation used, i.e. the lowest wall base traced.</summary>
        public double BaseMin { get; set; } = double.MaxValue;
        /// <summary>Highest section elevation used.</summary>
        public double BaseMax { get; set; } = double.MinValue;
        public bool HasBaseRange { get { return BaseMax >= BaseMin; } }

        /// <summary>Number of disjoint solids left after merging (1 = fully merged).</summary>
        public int MergedPieces { get; set; }

        /// <summary>What happened to each wall on the way to a section.</summary>
        public List<SliceProbe> Slices { get; } = new List<SliceProbe>();
        /// <summary>Sections handed to the boolean union.</summary>
        public int SlicesBuilt { get; set; }
        /// <summary>Horizontal top faces found on the merged solids.</summary>
        public int TopFaces { get; set; }
        public int Loops { get; set; }
        /// <summary>Edges dropped for being under the short-curve tolerance.</summary>
        public int CurvesDroppedShort { get; set; }
        /// <summary>One row per merged piece: volume and the curves it yielded.</summary>
        public List<string> PieceRows { get; } = new List<string>();
    }

    /// <summary>How one wall fared between geometry and section.</summary>
    public sealed class SliceProbe
    {
        public long Id { get; set; }
        public string Source { get; set; }
        public string LevelName { get; set; }
        public bool IsWall { get; set; }
        /// <summary>Solids read off the wall geometry.</summary>
        public int Solids { get; set; }
        /// <summary>Sections that came out of the slab intersections.</summary>
        public int Sections { get; set; }
        public bool UsedSilhouette { get; set; }
        public bool UsedFootprint { get; set; }
        public bool OpeningsFilled { get; set; }
        /// <summary>Inserts (doors, windows) found in the wall.</summary>
        public int Inserts { get; set; }
        /// <summary>Openings plugged by the silhouette, the reliable route.</summary>
        public int Plugs { get; set; }
        /// <summary>True when the plug route failed and the old patch section was used.</summary>
        public bool UsedPatchSection { get; set; }
        /// <summary>Elevation of the first section taken, in host coordinates.</summary>
        public double BaseZ { get; set; } = double.NaN;
        public double SolidMinZ { get; set; } = double.NaN;
        public double SolidMaxZ { get; set; } = double.NaN;
        /// <summary>Set when the wall produced nothing.</summary>
        public string Reason { get; set; }
    }

    /// <summary>
    /// Turns a set of walls into the outline of their combined footprint.
    ///
    /// Pipeline: wall solid -> horizontal section just above the wall base ->
    /// boolean union of all sections -> top face edge loops.
    ///
    /// Each wall is sectioned at its own base rather than at one shared cut plane,
    /// so a storey with small level changes keeps every wall in the contour.
    ///
    /// The section is a real boolean intersection with a thin slab rather than an
    /// ExtrusionAnalyzer projection: the analyzer returns the base of the best
    /// prismatic fit, which silently drops parts of non-prismatic walls.
    /// The union is what removes the duplicated segments at wall junctions;
    /// drawing raw per-wall rectangles would leave overlapping separation lines.
    /// </summary>
    public static class WallOutlineBuilder
    {
        private const double SliceHalfHeight = 25.0 / 304.8;  // 25 mm above and below the cut
        private const double SlabPadding = 1.0;               // ft, slab overhang in plan
        private const double MinCurtainThickness = 50.0 / 304.8;
        private const double DirectionTolerance = 1e-6;
        private const double PointTolerance = 1e-7;
        private const double FaceElevationTolerance = 1e-4;   // ~0.03 mm, absorbs boolean drift
        private const double AboveOpeningOffset = 100.0 / 304.8; // section this far above a door head
        // Openings are plugged a touch wider than the insert, so the plug and the
        // section overlap instead of meeting along a hairline the union may miss.
        private const double PlugPadding = 20.0 / 304.8;
        // Section taken this far above the wall base: clear of the floor junction
        // and of any base sweep or skirting belonging to the wall type.
        private const double AboveBaseOffset = 300.0 / 304.8;

        public static OutlineResult Build(IList<WallRef> walls, double outputZ,
            double shortCurveTolerance)
        {
            var result = new OutlineResult();
            var slices = new List<Solid>();

            // Normalised working band. Each wall is sectioned at its own base and the
            // section is then moved here, so a storey containing small level changes
            // still produces one coplanar contour — separation lines have to share a
            // single sketch plane.
            double sliceBottom = 0.0;
            double sliceTop = SliceHalfHeight * 2.0;

            foreach (WallRef wallRef in walls)
            {
                var probe = new SliceProbe
                {
                    Id = RevitCompat.IdValue(wallRef.Element.Id),
                    Source = wallRef.SourceName,
                    LevelName = wallRef.LevelName,
                    IsWall = wallRef.AsWall != null
                };
                result.Slices.Add(probe);

                int added = SliceWall(wallRef, sliceBottom, sliceTop, slices, result, probe, outputZ);

                if (added == 0)
                {
                    // No solid at all (curtain walls at coarse detail, empty geometry).
                    try
                    {
                        IList<CurveLoop> fromLocation = FootprintFromLocationCurve(wallRef, sliceBottom);
                        if (fromLocation != null && fromLocation.Count > 0)
                        {
                            Solid slab = GeometryCreationUtilities.CreateExtrusionGeometry(
                                fromLocation, XYZ.BasisZ, sliceTop - sliceBottom);
                            if (slab != null && slab.Volume > 1e-9)
                            {
                                slices.Add(slab);
                                added++;
                                result.FootprintFallbacks++;
                                probe.UsedFootprint = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // Nothing else to try for this wall.
                        probe.Reason = "осевая не строится: " + ex.Message;
                    }
                }

                if (added > 0) result.WallsProcessed++;
                else
                {
                    result.WallsSkipped++;
                    if (probe.Reason == null)
                        probe.Reason = probe.Solids == 0
                            ? "нет тел в геометрии"
                            : "сечение пустое";
                }
            }

            result.SlicesBuilt = slices.Count;

            List<Solid> merged = MergeSolids(slices, result);
            result.MergedPieces = merged.Count;

            var translate = Transform.CreateTranslation(new XYZ(0, 0, outputZ - sliceTop));

            foreach (Solid solid in merged)
            {
                int before = result.Curves.Count;
                int faces = 0, loops = 0;

                foreach (Face face in solid.Faces)
                {
                    var planar = face as PlanarFace;
                    if (planar == null) continue;
                    // Top faces only, located by elevation rather than normal sign —
                    // boolean results may come back with either orientation.
                    if (Math.Abs(planar.FaceNormal.Z) < 0.999) continue;
                    if (Math.Abs(planar.Origin.Z - sliceTop) > FaceElevationTolerance) continue;

                    faces++;
                    foreach (CurveLoop loop in planar.GetEdgesAsCurveLoops())
                    {
                        loops++;
                        List<Curve> simplified = MergeCollinear(loop.ToList(), shortCurveTolerance);
                        foreach (Curve c in simplified)
                        {
                            if (c.Length < shortCurveTolerance)
                            {
                                result.CurvesDroppedShort++;
                                continue;
                            }
                            result.Curves.Add(c.CreateTransformed(translate));
                        }
                    }
                }

                result.TopFaces += faces;
                result.Loops += loops;

                double volume;
                try { volume = solid.Volume; } catch (Exception) { volume = double.NaN; }
                result.PieceRows.Add(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "объём {0:0.000} ft3, верхних граней {1}, контуров {2}, линий {3}",
                    volume, faces, loops, result.Curves.Count - before));
            }

            return result;
        }

        /// <summary>
        /// Cuts every solid of the wall with a thin horizontal slab and collects
        /// the resulting sections. Returns how many sections were produced.
        ///
        /// <paramref name="levelZ"/> is the elevation of the storey being traced:
        /// a wall that runs through it is sectioned there rather than at its own
        /// base, so a shaft or basement wall rising through several floors is
        /// outlined by its shape on this floor.
        /// </summary>
        private static int SliceWall(WallRef wallRef, double sliceBottom, double sliceTop,
            List<Solid> slices, OutlineResult result, SliceProbe probe, double levelZ)
        {
            var solids = new List<Solid>();

            try
            {
                var options = new Options
                {
                    DetailLevel = ViewDetailLevel.Fine,
                    ComputeReferences = false,
                    IncludeNonVisibleObjects = false
                };

                GeometryElement geometry = wallRef.Element.get_Geometry(options);
                if (geometry == null)
                {
                    probe.Reason = "геометрия пуста (get_Geometry вернул null)";
                    return 0;
                }

                // Transform is applied per solid rather than to the GeometryElement:
                // families categorised as Walls come back as a GeometryInstance whose
                // instance geometry has to be resolved first.
                CollectSolids(geometry, wallRef.Transform, solids);
            }
            catch (Exception ex)
            {
                probe.Reason = "геометрия не читается: " + ex.Message;
                return 0;
            }

            probe.Solids = solids.Count;

            int added = 0;
            double bandCenter = (sliceBottom + sliceTop) / 2.0;
            double bandHeight = sliceTop - sliceBottom;
            double? fillZ = FillElevation(wallRef);
            List<double[]> insertBoxes = InsertPlanBoxes(wallRef);
            probe.Inserts = insertBoxes.Count;
            bool filled = false;
            bool unsealed = false;

            foreach (Solid solid in solids)
            {
                double minX, minY, maxX, maxY;
                if (!PlanExtents(solid, out minX, out minY, out maxX, out maxY)) continue;

                double solidMinZ, solidMaxZ;
                if (!ElevationRange(solid, out solidMinZ, out solidMaxZ)) continue;

                // Section just above where the wall meets the floor. Clamped to the
                // middle of very short walls (parapets, upstands) so the slab still
                // falls inside the solid.
                double height = solidMaxZ - solidMinZ;
                if (height <= 0) continue;
                double ownBase = solidMinZ + Math.Min(AboveBaseOffset, height / 2.0);

                // A wall that passes through this storey is cut here, not down at its
                // own base: a wall running up from a level below carries the plan of
                // that level, and tracing it would put the wrong footprint on this one.
                double atStorey = levelZ + AboveBaseOffset;
                bool passesStorey = atStorey > solidMinZ + PointTolerance
                                    && atStorey < solidMaxZ - PointTolerance;
                double baseZ = passesStorey ? atStorey : ownBase;

                Solid section = SectionAt(solid, baseZ, bandHeight,
                    minX, minY, maxX, maxY, bandCenter);

                // The storey cut can land in a void (an opening, a stepped profile).
                // The wall's own base is the fallback before the silhouette.
                if (section == null && passesStorey && Math.Abs(baseZ - ownBase) > PointTolerance)
                {
                    baseZ = ownBase;
                    section = SectionAt(solid, baseZ, bandHeight,
                        minX, minY, maxX, maxY, bandCenter);
                }

                if (section != null)
                {
                    slices.Add(section);
                    added++;
                    probe.Sections++;
                    if (double.IsNaN(probe.BaseZ)) probe.BaseZ = baseZ;
                    if (double.IsNaN(probe.SolidMinZ) || solidMinZ < probe.SolidMinZ)
                        probe.SolidMinZ = solidMinZ;
                    if (double.IsNaN(probe.SolidMaxZ) || solidMaxZ > probe.SolidMaxZ)
                        probe.SolidMaxZ = solidMaxZ;
                    if (baseZ < result.BaseMin) result.BaseMin = baseZ;
                    if (baseZ > result.BaseMax) result.BaseMax = baseZ;

                    // Doors and windows carve holes out of the section, and the
                    // contour must only ever break at a transfer grille.
                    //
                    // The plug is the wall vertical silhouette clipped to the insert
                    // footprint: the silhouette has no door holes, because there is
                    // always wall above a door head, so it fills the opening and
                    // nothing else. Clipping to the insert keeps real rectangular
                    // openings — deliberate passages — open.
                    if (insertBoxes.Count > 0)
                    {
                        int plugs = PlugOpenings(solid, insertBoxes,
                            sliceBottom, sliceTop, slices);

                        if (plugs > 0)
                        {
                            filled = true;
                            probe.Plugs += plugs;
                            result.OpeningPlugs += plugs;
                        }
                        else if (fillZ.HasValue && fillZ.Value > baseZ && fillZ.Value < solidMaxZ)
                        {
                            // Silhouette route unavailable: fall back to a second
                            // section taken just above the tallest opening.
                            Solid patch = SectionAt(solid, fillZ.Value, bandHeight,
                                minX, minY, maxX, maxY, bandCenter);
                            if (patch != null)
                            {
                                slices.Add(patch);
                                filled = true;
                                probe.UsedPatchSection = true;
                            }
                            else unsealed = true;
                        }
                        else unsealed = true;
                    }

                    continue;
                }

                Solid silhouette = SilhouetteSlab(solid, sliceBottom, sliceTop);
                if (silhouette != null)
                {
                    slices.Add(silhouette);
                    added++;
                    result.SilhouetteFallbacks++;
                    probe.UsedSilhouette = true;
                }
            }

            if (filled)
            {
                result.OpeningsFilled++;
                probe.OpeningsFilled = true;
            }
            if (unsealed && !filled) result.OpeningsUnsealed++;
            return added;
        }

        private static Solid Intersect(Solid a, Solid b)
        {
            try
            {
                return BooleanOperationsUtils.ExecuteBooleanOperation(
                    a, b, BooleanOperationsType.Intersect);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Section of the solid at <paramref name="z"/>, moved down into the band
        /// centred on <paramref name="targetZ"/> so it unions with the main section.
        /// </summary>
        private static Solid SectionAt(Solid solid, double z, double height,
            double minX, double minY, double maxX, double maxY, double targetZ)
        {
            try
            {
                double bottom = z - height / 2.0;
                Solid slab = MakeSlab(
                    minX - SlabPadding, minY - SlabPadding,
                    maxX + SlabPadding, maxY + SlabPadding,
                    bottom, bottom + height);

                Solid section = Intersect(solid, slab);
                if (section == null || section.Volume <= 1e-9) return null;

                return SolidUtils.CreateTransformed(section,
                    Transform.CreateTranslation(new XYZ(0, 0, targetZ - z)));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Seals the door and window openings of one wall solid. Returns how many
        /// plugs were added.
        ///
        /// The silhouette is the vertical projection of the whole wall, so it is
        /// solid across every door and window — a door head always carries wall
        /// above it. Clipped to an insert footprint it becomes exactly the patch
        /// that opening needs, at any section elevation, with no dependence on
        /// where the wall happens to end.
        /// </summary>
        private static int PlugOpenings(Solid solid, List<double[]> insertBoxes,
            double sliceBottom, double sliceTop, List<Solid> slices)
        {
            Solid silhouette = SilhouetteSlab(solid, sliceBottom, sliceTop);
            if (silhouette == null) return 0;

            double solidMinX, solidMinY, solidMaxX, solidMaxY;
            bool haveExtents = PlanExtents(solid,
                out solidMinX, out solidMinY, out solidMaxX, out solidMaxY);

            int plugs = 0;

            foreach (double[] box in insertBoxes)
            {
                // Skip an insert that cannot touch this solid at all — a wall split
                // into several solids carries the inserts of all of them.
                if (haveExtents &&
                    (box[2] < solidMinX || box[0] > solidMaxX ||
                     box[3] < solidMinY || box[1] > solidMaxY)) continue;

                try
                {
                    Solid window = MakeSlab(
                        box[0] - PlugPadding, box[1] - PlugPadding,
                        box[2] + PlugPadding, box[3] + PlugPadding,
                        sliceBottom, sliceTop);
                    if (window == null) continue;

                    Solid plug = Intersect(silhouette, window);
                    if (plug == null || plug.Volume <= 1e-9) continue;

                    slices.Add(plug);
                    plugs++;
                }
                catch (Exception)
                {
                    // this opening stays open; the counters will show it
                }
            }

            return plugs;
        }

        /// <summary>
        /// Plan extents of every door and window in the wall, in host coordinates.
        /// A door bounding box takes in the swinging leaf, which is why the plug is
        /// clipped to the wall silhouette rather than used as it comes.
        /// </summary>
        private static List<double[]> InsertPlanBoxes(WallRef wallRef)
        {
            var boxes = new List<double[]>();

            Wall wall = wallRef.AsWall;
            if (wall == null) return boxes;

            IList<ElementId> inserts;
            try
            {
                inserts = wall.FindInserts(false, true, true, false);
            }
            catch (Exception)
            {
                return boxes;
            }

            if (inserts == null || inserts.Count == 0) return boxes;

            Document ownerDoc = wall.Document;
            Transform tf = wallRef.Transform ?? Transform.Identity;

            foreach (ElementId id in inserts)
            {
                Element insert = ownerDoc.GetElement(id);
                if (insert == null) continue;

                BoundingBoxXYZ bb;
                try { bb = insert.get_BoundingBox(null); }
                catch (Exception) { continue; }
                if (bb == null) continue;

                Transform total = tf.Multiply(bb.Transform);
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;

                for (int i = 0; i < 8; i++)
                {
                    var local = new XYZ(
                        (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                        (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                        (i & 4) == 0 ? bb.Min.Z : bb.Max.Z);
                    XYZ w = total.OfPoint(local);
                    if (w.X < minX) minX = w.X;
                    if (w.Y < minY) minY = w.Y;
                    if (w.X > maxX) maxX = w.X;
                    if (w.Y > maxY) maxY = w.Y;
                }

                boxes.Add(new[] { minX, minY, maxX, maxY });
            }

            return boxes;
        }

        /// <summary>
        /// Elevation just above the highest door/window in the wall, in host
        /// coordinates. Rectangular wall openings are deliberately left out — those
        /// are real passages and should stay open in the contour.
        /// </summary>
        private static double? FillElevation(WallRef wallRef)
        {
            Wall wall = wallRef.AsWall;
            if (wall == null) return null;

            IList<ElementId> inserts;
            try
            {
                inserts = wall.FindInserts(false, true, true, false);
            }
            catch (Exception)
            {
                return null;
            }

            if (inserts == null || inserts.Count == 0) return null;

            Document ownerDoc = wall.Document;
            Transform tf = wallRef.Transform ?? Transform.Identity;
            double top = double.MinValue;

            foreach (ElementId id in inserts)
            {
                Element insert = ownerDoc.GetElement(id);
                if (insert == null) continue;

                BoundingBoxXYZ bb = insert.get_BoundingBox(null);
                if (bb == null) continue;

                Transform total = tf.Multiply(bb.Transform);
                for (int i = 0; i < 8; i++)
                {
                    var local = new XYZ(
                        (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                        (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                        (i & 4) == 0 ? bb.Min.Z : bb.Max.Z);
                    double z = total.OfPoint(local).Z;
                    if (z > top) top = z;
                }
            }

            return top == double.MinValue ? (double?)null : top + AboveOpeningOffset;
        }

        /// <summary>
        /// Vertical projection of the solid, extruded back into the slice band.
        /// Only used when the real section could not be computed.
        /// </summary>
        private static Solid SilhouetteSlab(Solid solid, double sliceBottom, double sliceTop)
        {
            try
            {
                var plane = Plane.CreateByNormalAndOrigin(
                    XYZ.BasisZ, new XYZ(0, 0, sliceBottom));
                ExtrusionAnalyzer analyzer = ExtrusionAnalyzer.Create(solid, plane, XYZ.BasisZ);
                Face baseFace = analyzer.GetExtrusionBase();
                if (baseFace == null) return null;

                IList<CurveLoop> loops = baseFace.GetEdgesAsCurveLoops();
                if (loops == null || loops.Count == 0) return null;

                Solid slab = GeometryCreationUtilities.CreateExtrusionGeometry(
                    loops, XYZ.BasisZ, sliceTop - sliceBottom);
                return slab != null && slab.Volume > 1e-9 ? slab : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Solid MakeSlab(double minX, double minY, double maxX, double maxY,
            double z0, double z1)
        {
            var a = new XYZ(minX, minY, z0);
            var b = new XYZ(maxX, minY, z0);
            var c = new XYZ(maxX, maxY, z0);
            var d = new XYZ(minX, maxY, z0);

            var loop = new CurveLoop();
            loop.Append(Line.CreateBound(a, b));
            loop.Append(Line.CreateBound(b, c));
            loop.Append(Line.CreateBound(c, d));
            loop.Append(Line.CreateBound(d, a));

            return GeometryCreationUtilities.CreateExtrusionGeometry(
                new List<CurveLoop> { loop }, XYZ.BasisZ, z1 - z0);
        }

        private static bool PlanExtents(Solid solid,
            out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = minY = double.MaxValue;
            maxX = maxY = double.MinValue;

            double minZ, maxZ;
            return Extents(solid, ref minX, ref minY, out minZ, ref maxX, ref maxY, out maxZ);
        }

        private static bool ElevationRange(Solid solid, out double minZ, out double maxZ)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;

            return Extents(solid, ref minX, ref minY, out minZ, ref maxX, ref maxY, out maxZ);
        }

        private static bool Extents(Solid solid,
            ref double minX, ref double minY, out double minZ,
            ref double maxX, ref double maxY, out double maxZ)
        {
            minZ = double.MaxValue;
            maxZ = double.MinValue;

            BoundingBoxXYZ box;
            try { box = solid.GetBoundingBox(); }
            catch (Exception) { return false; }
            if (box == null) return false;

            Transform t = box.Transform;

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

            return true;
        }

        private static void CollectSolids(GeometryElement geometry, Transform transform, List<Solid> target)
        {
            foreach (GeometryObject go in geometry)
            {
                var solid = go as Solid;
                if (solid != null)
                {
                    if (solid.Volume <= 1e-9 || solid.Faces.Size == 0) continue;
                    target.Add(transform == null || transform.IsIdentity
                        ? solid
                        : SolidUtils.CreateTransformed(solid, transform));
                    continue;
                }

                var instance = go as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement nested = instance.GetInstanceGeometry();
                    if (nested != null) CollectSolids(nested, transform, target);
                }
            }
        }

        /// <summary>
        /// Fallback for walls with no usable solid (typically curtain walls at
        /// coarse detail): a band around the location curve.
        /// </summary>
        private static IList<CurveLoop> FootprintFromLocationCurve(WallRef wallRef, double z)
        {
            Wall wall = wallRef.AsWall;
            if (wall == null) return null; // point-located family: geometry is the only source

            var location = wall.Location as LocationCurve;
            if (location == null) return null;

            Curve curve = location.Curve;
            if (wallRef.Transform != null && !wallRef.Transform.IsIdentity)
                curve = curve.CreateTransformed(wallRef.Transform);

            curve = FlattenToZ(curve, z);
            if (curve == null) return null;

            double halfWidth = Math.Max(wall.Width, MinCurtainThickness) / 2.0;

            Curve left = curve.CreateOffset(halfWidth, XYZ.BasisZ);
            Curve right = curve.CreateOffset(-halfWidth, XYZ.BasisZ);
            if (left == null || right == null) return null;

            Curve rightReversed = right.CreateReversed();

            var loop = new CurveLoop();
            loop.Append(left);
            loop.Append(Line.CreateBound(left.GetEndPoint(1), rightReversed.GetEndPoint(0)));
            loop.Append(rightReversed);
            loop.Append(Line.CreateBound(rightReversed.GetEndPoint(1), left.GetEndPoint(0)));

            return new List<CurveLoop> { loop };
        }

        private static Curve FlattenToZ(Curve curve, double z)
        {
            var line = curve as Line;
            if (line != null)
            {
                XYZ a = line.GetEndPoint(0), b = line.GetEndPoint(1);
                var flatA = new XYZ(a.X, a.Y, z);
                var flatB = new XYZ(b.X, b.Y, z);
                if (flatA.DistanceTo(flatB) < 1e-7) return null;
                return Line.CreateBound(flatA, flatB);
            }

            var arc = curve as Arc;
            if (arc != null)
            {
                XYZ a = arc.GetEndPoint(0), b = arc.GetEndPoint(1);
                XYZ m = arc.Evaluate(0.5, true);
                return Arc.Create(
                    new XYZ(a.X, a.Y, z), new XYZ(b.X, b.Y, z), new XYZ(m.X, m.Y, z));
            }

            // Other curve types are already planar for a vertical wall; drop the Z offset.
            return curve.CreateTransformed(
                Transform.CreateTranslation(new XYZ(0, 0, z - curve.GetEndPoint(0).Z)));
        }

        /// <summary>
        /// Pairwise tree merge — keeps each boolean operand small, unlike folding
        /// everything into one growing solid. Failed pairs stay separate.
        /// </summary>
        private static List<Solid> MergeSolids(List<Solid> solids, OutlineResult result)
        {
            var current = new List<Solid>(solids);

            while (current.Count > 1)
            {
                var next = new List<Solid>();

                for (int i = 0; i < current.Count; i += 2)
                {
                    if (i + 1 >= current.Count)
                    {
                        next.Add(current[i]);
                        continue;
                    }

                    try
                    {
                        Solid union = BooleanOperationsUtils.ExecuteBooleanOperation(
                            current[i], current[i + 1], BooleanOperationsType.Union);
                        next.Add(union);
                    }
                    catch (Exception)
                    {
                        result.BooleanFailures++;
                        next.Add(current[i]);
                        next.Add(current[i + 1]);
                    }
                }

                if (next.Count >= current.Count) return next; // no progress, stop
                current = next;
            }

            return current;
        }

        /// <summary>
        /// Collapses consecutive collinear line segments produced by the boolean
        /// union, including across the loop seam.
        ///
        /// Boolean results carry micro-edges well under Revit short-curve tolerance.
        /// Two collinear ones can merge into a segment that is still too short to
        /// construct, so every join goes through TryJoin: if the result would be
        /// degenerate the pieces stay separate and the caller drops them by length.
        /// </summary>
        private static List<Curve> MergeCollinear(List<Curve> curves, double minLength)
        {
            if (curves.Count < 2) return curves;

            var merged = new List<Curve>();

            foreach (Curve curve in curves)
            {
                var line = curve as Line;
                if (line == null || merged.Count == 0)
                {
                    merged.Add(curve);
                    continue;
                }

                var previous = merged[merged.Count - 1] as Line;
                if (previous == null || !CanJoin(previous, line))
                {
                    merged.Add(curve);
                    continue;
                }

                Line joined = TryJoin(previous, line, minLength);
                if (joined == null) merged.Add(curve);
                else merged[merged.Count - 1] = joined;
            }

            // Seam: last and first segment of a closed loop may also be collinear.
            if (merged.Count > 2)
            {
                var last = merged[merged.Count - 1] as Line;
                var first = merged[0] as Line;
                if (last != null && first != null && CanJoin(last, first))
                {
                    Line joined = TryJoin(last, first, minLength);
                    if (joined != null)
                    {
                        merged[0] = joined;
                        merged.RemoveAt(merged.Count - 1);
                    }
                }
            }

            return merged;
        }

        /// <summary>
        /// Straight segment spanning both lines, or null when it would be shorter
        /// than Revit will accept.
        /// </summary>
        private static Line TryJoin(Line a, Line b, double minLength)
        {
            XYZ start = a.GetEndPoint(0);
            XYZ end = b.GetEndPoint(1);
            if (start.DistanceTo(end) <= minLength) return null;

            try { return Line.CreateBound(start, end); }
            catch (Exception) { return null; }
        }

        private static bool CanJoin(Line a, Line b)
        {
            if (a.GetEndPoint(1).DistanceTo(b.GetEndPoint(0)) > PointTolerance) return false;
            return a.Direction.CrossProduct(b.Direction).GetLength() < DirectionTolerance
                   && a.Direction.DotProduct(b.Direction) > 0;
        }
    }
}
