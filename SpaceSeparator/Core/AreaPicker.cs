using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace SpaceSeparator.Core
{
    public enum AreaChoice
    {
        /// <summary>The user drew an area; only it is traced.</summary>
        Drawn,
        /// <summary>The user chose to trace the whole view after all.</summary>
        WholeView,
        /// <summary>The user backed out; the command stops without opening the window.</summary>
        Cancelled
    }

    public sealed class AreaPick
    {
        public AreaChoice Choice { get; set; }
        /// <summary>Plan corners in the order they were picked.</summary>
        public List<XYZ> Corners { get; set; }
        /// <summary>How it was drawn, for the area's name and the log.</summary>
        public string Method { get; set; }
    }

    /// <summary>
    /// Asks the engineer to draw the part of the plan to trace.
    ///
    /// Picked in the view, before the window opens: the window is modal, and
    /// nothing can be picked in Revit while a modal dialog is up.
    ///
    /// Revit's own Model Line tool — the way ShaftMaster collects a sketch — is
    /// deliberately not used here. That route needs a modeless panel to hand
    /// control back to Revit, a DocumentChanged watcher to notice what was drawn,
    /// and a transaction to delete the lines afterwards; it also puts real
    /// elements into the engineer's model on the way, which a tracing tool should
    /// not do to a model it may fail in. Picking points costs the model nothing
    /// and leaves nothing behind.
    /// </summary>
    public static class AreaPicker
    {
        /// <summary>A polygon smaller than this in either direction is a misclick.</summary>
        private const double MinimumSpan = 100.0 / 304.8;

        public static AreaPick Ask(UIDocument uiDoc, IList<SelectedWall> walls,
            double bandMin, double bandMax)
        {
            var dialog = new TaskDialog("Space Separator")
            {
                MainInstruction = "Draw the area to trace",
                MainContent = Describe(walls, bandMin, bandMax),
                AllowCancellation = true,
                TitleAutoPrefix = false
            };

            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                "Drag a rectangle",
                "Press and drag in the view to box off the area.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                "Pick the corners",
                "Click corner after corner for any shape, with Revit's snapping. " +
                "Press Esc when the outline is complete.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3,
                "Trace the whole view",
                "Ignore the selection and work on everything the view shows.");

            dialog.CommonButtons = TaskDialogCommonButtons.Cancel;
            dialog.DefaultButton = TaskDialogResult.CommandLink1;

            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink1: return Rectangle(uiDoc);
                case TaskDialogResult.CommandLink2: return Polygon(uiDoc);
                case TaskDialogResult.CommandLink3:
                    return new AreaPick { Choice = AreaChoice.WholeView };
                default:
                    return new AreaPick { Choice = AreaChoice.Cancelled };
            }
        }

        private static string Describe(IList<SelectedWall> walls, double bandMin, double bandMax)
        {
            int count = walls != null ? walls.Count : 0;
            string what = count == 1 ? "A wall is selected" : count + " walls are selected";

            return what + ", so the search runs between " +
                   DiagnosticLog.Mm(bandMin) + " and " + DiagnosticLog.Mm(bandMax) +
                   " mm — the height of " + (count == 1 ? "that wall" : "those walls") + "." +
                   Environment.NewLine + Environment.NewLine +
                   "Now mark out how far across the plan to trace.";
        }

        /// <summary>One drag, with a rubber band to see it by.</summary>
        private static AreaPick Rectangle(UIDocument uiDoc)
        {
            PickedBox box;
            try
            {
                box = uiDoc.Selection.PickBox(PickBoxStyle.Enclosing,
                    "Drag a box around the part of the plan to trace");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return new AreaPick { Choice = AreaChoice.Cancelled };
            }

            if (box == null || box.Min == null || box.Max == null)
                return new AreaPick { Choice = AreaChoice.Cancelled };

            double minX = Math.Min(box.Min.X, box.Max.X);
            double maxX = Math.Max(box.Min.X, box.Max.X);
            double minY = Math.Min(box.Min.Y, box.Max.Y);
            double maxY = Math.Max(box.Min.Y, box.Max.Y);

            if (maxX - minX < MinimumSpan || maxY - minY < MinimumSpan)
                return new AreaPick { Choice = AreaChoice.Cancelled };

            return new AreaPick
            {
                Choice = AreaChoice.Drawn,
                Method = "прямоугольник",
                Corners = new List<XYZ>
                {
                    new XYZ(minX, minY, 0), new XYZ(maxX, minY, 0),
                    new XYZ(maxX, maxY, 0), new XYZ(minX, maxY, 0)
                }
            };
        }

        /// <summary>
        /// Corner after corner, closed by Esc. Esc is how Revit ends a point pick —
        /// it arrives as OperationCanceledException, which here means "done", not
        /// "abandon", so long as enough corners are in.
        /// </summary>
        private static AreaPick Polygon(UIDocument uiDoc)
        {
            var corners = new List<XYZ>();

            while (true)
            {
                XYZ point;
                try
                {
                    point = uiDoc.Selection.PickPoint(
                        corners.Count < 3
                            ? "Corner " + (corners.Count + 1) + " of the area"
                            : "Corner " + (corners.Count + 1) + " — Esc closes the outline");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    break;
                }

                if (point != null) corners.Add(new XYZ(point.X, point.Y, 0));

                // A runaway outline is a misunderstanding, not a sketch.
                if (corners.Count >= 64) break;
            }

            if (corners.Count < 3) return new AreaPick { Choice = AreaChoice.Cancelled };

            return new AreaPick
            {
                Choice = AreaChoice.Drawn,
                Method = "контур из " + corners.Count + " точек",
                Corners = corners
            };
        }
    }
}
