using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    public sealed class WriteResult
    {
        public int Created { get; set; }
        public int Failed { get; set; }
        public int Deleted { get; set; }
        public string LastError { get; set; }
        /// <summary>Level actually reported by the created lines, read back for verification.</summary>
        public string LevelName { get; set; }
        /// <summary>How the sketch plane was obtained: bound to the level, or a bare plane.</summary>
        public string SketchPlaneSource { get; set; }
        /// <summary>Fingerprints stamped on the created lines, for the tracking log.</summary>
        public List<string> Fingerprints { get; } = new List<string>();
    }

    /// <summary>
    /// Writes curves into the document as MEP space separation lines.
    /// Must be called inside an open transaction.
    /// </summary>
    public static class SeparatorWriter
    {
        public static int DeleteExisting(Document doc, View view)
        {
            var ids = new FilteredElementCollector(doc, view.Id)
                .OfCategory(BuiltInCategory.OST_MEPSpaceSeparationLines)
                .WhereElementIsNotElementType()
                .ToElementIds();

            return Delete(doc, ids);
        }

        public static int Delete(Document doc, ICollection<ElementId> ids)
        {
            if (ids == null || ids.Count == 0) return 0;
            doc.Delete(ids);
            return ids.Count;
        }

        public static WriteResult Write(Document doc, ViewPlan view, IList<Curve> curves,
            Level level, string runId)
        {
            var result = new WriteResult();
            if (curves == null || curves.Count == 0) return result;

            SketchPlane sketchPlane = CreateSketchPlane(doc, level, result);
            ElementId levelId = level != null ? level.Id : ElementId.InvalidElementId;

            // Fast path: one call for everything. A single bad curve fails the whole
            // batch, so wrap it in a sub-transaction and roll back cleanly before
            // retrying curve by curve — otherwise a partial batch would duplicate.
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    var all = new CurveArray();
                    foreach (Curve c in curves) all.Append(c);
                    ModelCurveArray created = doc.Create.NewSpaceBoundaryLines(sketchPlane, all, view);
                    if (created != null && created.Size == curves.Count)
                    {
                        result.LevelName = ReadLevelName(doc, created);
                        StampAll(created, levelId, runId, result);
                        sub.Commit();
                        result.Created = created.Size;
                        return result;
                    }
                    sub.RollBack();
                }
                catch (Exception ex)
                {
                    result.LastError = ex.Message;
                    sub.RollBack();
                }
            }

            foreach (Curve curve in curves)
            {
                try
                {
                    var one = new CurveArray();
                    one.Append(curve);
                    ModelCurveArray created = doc.Create.NewSpaceBoundaryLines(sketchPlane, one, view);
                    if (created != null && created.Size > 0)
                    {
                        result.Created++;
                        if (result.LevelName == null) result.LevelName = ReadLevelName(doc, created);
                        StampAll(created, levelId, runId, result);
                    }
                    else result.Failed++;
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.LastError = ex.Message;
                }
            }

            return result;
        }

        /// <summary>
        /// A sketch plane built from the level itself keeps the lines bound to that
        /// level. A bare Plane at the same elevation leaves Revit to guess the level,
        /// which goes wrong when copy-monitored levels share an elevation.
        /// </summary>
        private static SketchPlane CreateSketchPlane(Document doc, Level level, WriteResult result)
        {
            if (level != null)
            {
                try
                {
                    SketchPlane fromLevel = SketchPlane.Create(doc, level.Id);
                    if (fromLevel != null)
                    {
                        result.SketchPlaneSource = $"уровень '{level.Name}'";
                        return fromLevel;
                    }
                    result.SketchPlaneSource = "уровень вернул null → плоскость по Z";
                }
                catch (Exception ex)
                {
                    result.SketchPlaneSource = $"уровень отклонён ({ex.Message}) → плоскость по Z";
                }
            }
            else
            {
                result.SketchPlaneSource = "уровня нет → плоскость по Z";
            }

            double z = WallCollector.ModelElevation(level);
            return SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z)));
        }

        /// <summary>
        /// Stamps the tracking fingerprint on freshly created lines. Read from each
        /// line's own geometry rather than from the input order, which Revit does
        /// not promise to preserve.
        /// </summary>
        private static void StampAll(ModelCurveArray created, ElementId levelId,
            string runId, WriteResult result)
        {
            foreach (ModelCurve curve in created)
            {
                string fingerprint = LineTracking.Fingerprint(curve.GeometryCurve, levelId);
                if (fingerprint == null) continue;
                LineTracking.Stamp(curve, fingerprint, runId);
                result.Fingerprints.Add(fingerprint);
            }
        }

        private static string ReadLevelName(Document doc, ModelCurveArray created)
        {
            foreach (ModelCurve curve in created)
            {
                var level = doc.GetElement(curve.LevelId) as Level;
                if (level != null) return level.Name;
            }
            return null;
        }
    }
}
