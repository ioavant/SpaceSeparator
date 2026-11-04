using System;
using System.Collections.Generic;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SpaceSeparator.Core;

namespace SpaceSeparator.Commands
{
    /// <summary>
    /// Standalone switch for the colour highlight, for anyone who wants it without
    /// opening the main window. Same overrides, same colours: see LineHighlighter.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class ColorizeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uiDoc = commandData.Application.ActiveUIDocument;
            if (uiDoc == null)
            {
                message = "No active document.";
                return Result.Failed;
            }

            Document doc = uiDoc.Document;

            var view = doc.ActiveView as ViewPlan;
            if (view == null || view.IsTemplate)
            {
                TaskDialog.Show("Space Separator",
                    "Open a floor plan — the highlight is set per view.");
                return Result.Cancelled;
            }

            if (view.GenLevel == null)
            {
                TaskDialog.Show("Space Separator", "The active view has no associated level.");
                return Result.Cancelled;
            }

            try
            {
                List<TrackedLine> tracked = LineTracking.Classify(doc, view, view.GenLevel.Id);

                if (tracked.Count == 0)
                {
                    TaskDialog.Show("Space Separator",
                        "There are no space separation lines on this view.");
                    return Result.Cancelled;
                }

                bool clear;
                if (!Confirm(view, tracked, out clear)) return Result.Cancelled;

                int touched = clear
                    ? LineHighlighter.Clear(doc, view, tracked)
                    : LineHighlighter.Apply(doc, view, tracked);

                uiDoc.RefreshActiveView();

                TaskDialog.Show("Space Separator", clear
                    ? $"Highlight removed from {touched} lines."
                    : Legend(tracked));

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("Space Separator — error",
                    $"{ex.GetType().Name}: {ex.Message}\n\n{ex.StackTrace}");
                return Result.Failed;
            }
        }

        private static bool Confirm(ViewPlan view, List<TrackedLine> tracked, out bool clear)
        {
            clear = false;

            var dialog = new TaskDialog("Space Separator")
            {
                MainInstruction = "Highlight separation lines by origin",
                MainContent = Legend(tracked) + $"\n\nView: {view.Name}",
                AllowCancellation = true,
                CommonButtons = TaskDialogCommonButtons.Cancel
            };

            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Highlight",
                "Colour the lines by origin using view graphic overrides.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Remove highlight",
                "Drop the graphic overrides for separation lines on this view.");

            dialog.DefaultButton = TaskDialogResult.CommandLink1;

            TaskDialogResult answer = dialog.Show();
            if (answer == TaskDialogResult.CommandLink1) return true;
            if (answer == TaskDialogResult.CommandLink2)
            {
                clear = true;
                return true;
            }
            return false;
        }

        private static string Legend(List<TrackedLine> tracked)
        {
            int plugin, modified, user, pinned;
            LineHighlighter.Tally(tracked, out plugin, out modified, out user, out pinned);

            return string.Join("\n", new[]
            {
                $"Blue — built by the plugin, untouched: {plugin}",
                $"Orange — built by the plugin, edited by the user: {modified}",
                $"Green — drawn by the user: {user}",
                $"Purple — pinned, never touched: {pinned}"
            });
        }
    }
}
