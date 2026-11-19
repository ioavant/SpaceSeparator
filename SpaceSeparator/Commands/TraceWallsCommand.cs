using System;
using System.Diagnostics;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SpaceSeparator.Core;
using SpaceSeparator.UI;

namespace SpaceSeparator.Commands
{
    /// <summary>
    /// Opens the Space Separator window over the active plan view.
    ///
    /// The window traces the outline of every wall visible on the view — in the
    /// active model and in the chosen RVT links — with MEP space separation lines,
    /// so that Spaces can be placed into the resulting closed regions. Lines follow
    /// the wall faces, not their centre lines, so space areas come out measured to
    /// the finish faces.
    ///
    /// The window is modal: every handler inside it still runs in the Revit API
    /// context and may open transactions. The pipeline itself lives in TraceSession,
    /// the per-element verdicts behind the counters go to the diagnostic log.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class TraceWallsCommand : IExternalCommand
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
                    "Open a floor plan or an engineering plan and run the command there.\n" +
                    "Space separation lines can only be drawn on a plan view.");
                return Result.Cancelled;
            }

            if (view.GenLevel == null)
            {
                TaskDialog.Show("Space Separator",
                    "The active view has no associated level.");
                return Result.Cancelled;
            }

            DiagnosticLog log = DiagnosticLog.Create(doc.Title, view.Name);

            try
            {
                var session = new TraceSession(commandData.Application, uiDoc, view, log);

                // Walls selected: they say which storey, and the engineer draws how
                // far across the plan to go. Asked here, before the window opens —
                // nothing can be picked in Revit while a modal dialog is up.
                if (session.WantsArea)
                {
                    AreaPick pick = AreaPicker.Ask(uiDoc, session.SelectedWalls,
                        session.SelectionBandMin, session.SelectionBandMax);

                    if (pick.Choice == AreaChoice.Cancelled)
                    {
                        log.Flush();
                        return Result.Cancelled;
                    }

                    if (pick.Choice == AreaChoice.Drawn)
                        session.UseArea(pick.Corners, pick.Method);
                }

                var window = new SpaceSeparatorWindow(session, uiDoc);

                // Revit owns the dialog, so it stays in front of the main window and
                // is minimised and restored together with it.
                try
                {
                    new WindowInteropHelper(window).Owner =
                        Process.GetCurrentProcess().MainWindowHandle;
                }
                catch (Exception)
                {
                    // An unowned dialog is still usable.
                }

                window.ShowDialog();

                log.Flush();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                log.Error("Execute", ex);
                log.Flush();
                TaskDialog.Show("Space Separator — error",
                    $"{ex.GetType().Name}: {ex.Message}\n\n{ex.StackTrace}\n\nLog: {log.Path}");
                return Result.Failed;
            }
        }
    }
}
