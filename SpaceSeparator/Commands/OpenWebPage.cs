using System.Diagnostics;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SpaceSeparator.Commands
{
    /// <summary>
    /// The shared About / Help button. The address is brand-dependent and comes
    /// from the generated Brand class — see ..\..\_branding.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class OpenWebPage : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Process.Start(new ProcessStartInfo(Brand.HelpUrl) { UseShellExecute = true });
            return Result.Succeeded;
        }
    }
}
