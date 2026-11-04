using System;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using SpaceSeparator.Core;

namespace SpaceSeparator
{
    /// <summary>
    /// Ribbon registration, the same layout as every other add-in of this brand:
    /// shared tab, the product's own panel, and one shared About panel at the end
    /// of the tab.
    ///
    /// Every brand-dependent string comes from the generated Brand class
    /// (Properties\BrandInfo.cs) — see ..\..\_branding.
    /// </summary>
    public class App : IExternalApplication
    {
        private UIControlledApplication _uiApp;

        public Result OnStartup(UIControlledApplication application)
        {
            // Fire-and-forget, and a no-op in the TES build. Never blocks startup.
            UpdateChecker.CheckInBackground();

            string tab = Brand.RibbonTab;

            try { application.CreateRibbonTab(tab); }
            catch (Exception) { /* the tab already exists — fine */ }

            RibbonPanel panel = GetOrCreatePanel(application, tab, Brand.RibbonPanel);

            // Must be the running assembly's own path: it names the DLL Revit
            // actually loaded, which differs between the net48 and net8 builds.
            string assemblyPath = Assembly.GetExecutingAssembly().Location;

            var help = new ContextualHelp(ContextualHelpType.Url, Brand.HelpUrl);

            var traceButton = new PushButtonData(
                "SpaceSeparatorTraceBtn", "Space\nSeparator",
                assemblyPath, "SpaceSeparator.Commands.TraceWallsCommand")
            {
                ToolTip = "Trace the walls of the active plan with MEP space " +
                          "separation lines, ready for placing Spaces.",
                LongDescription =
                    "Outlines every wall visible on the plan — in this model and in " +
                    "the linked models you choose — with space separation lines that " +
                    "follow the wall faces, so Space areas come out measured to the " +
                    "finish faces. Transfer grilles can cut a gap in the outline, and " +
                    "lines you have edited, pinned or deleted are left alone on the " +
                    "next run.",
                LargeImage = LoadImage("spaceseparator_32.png") ?? LoadImage("web_icon.png")
            };
            traceButton.SetContextualHelp(help);
            panel.AddItem(traceButton);

            var colorizeButton = new PushButtonData(
                "SpaceSeparatorColorizeBtn", "Colour\nLines",
                assemblyPath, "SpaceSeparator.Commands.ColorizeCommand")
            {
                ToolTip = "Colour the space separation lines of the active plan by " +
                          "origin: built by the plugin, edited, drawn by hand, pinned.",
                LargeImage = LoadImage("spaceseparator_colour_32.png") ?? LoadImage("web_icon.png")
            };
            colorizeButton.SetContextualHelp(help);
            panel.AddItem(colorizeButton);

            AddAboutButton(application, tab, assemblyPath, help);

            // The About panel should stay last on the tab even as other add-ins of
            // the same brand add panels afterwards. There is no supported API to
            // reorder panels, and ApplicationInitialized can fire before the ribbon
            // exists (and never fires when the add-in loads after Revit started),
            // so this happens on the first Idling tick instead.
            if (Brand.PinAboutPanelToEnd)
            {
                _uiApp = application;
                application.Idling += OnFirstIdling;
            }

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            return Result.Succeeded;
        }

        /// <summary>
        /// Every add-in of this brand shares one About panel holding a single help
        /// button, so only the first one loaded gets to add it. Two independent
        /// checks, because neither alone covers every case:
        ///   • an AppDomain data slot — all add-ins in a Revit process share one
        ///     AppDomain, and this catches siblings built the same way;
        ///   • a scan of the live ribbon through AdWindows — RibbonPanel.GetItems()
        ///     only sees items the CURRENT add-in added, so this is the only way to
        ///     notice a button placed by an older add-in of the same brand.
        /// </summary>
        private static void AddAboutButton(UIControlledApplication application,
            string tab, string assemblyPath, ContextualHelp help)
        {
            RibbonPanel aboutPanel = GetOrCreatePanel(application, tab, Brand.AboutPanel);

            bool alreadyAdded = AppDomain.CurrentDomain.GetData(Brand.AboutFlagKey) != null
                                || AboutButtonExistsOnRibbon(tab, Brand.AboutPanel);
            if (alreadyAdded) return;

            AppDomain.CurrentDomain.SetData(Brand.AboutFlagKey, true);

            var webButtonData = new PushButtonData(
                Brand.AboutButtonId, Brand.AboutButtonText,
                assemblyPath, "SpaceSeparator.Commands.OpenWebPage")
            {
                ToolTip = Brand.AboutButtonTooltip,
                LargeImage = LoadImage("web_icon.png")
            };
            webButtonData.SetContextualHelp(help);
            aboutPanel.AddItem(webButtonData);
        }

        private void OnFirstIdling(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            _uiApp.Idling -= OnFirstIdling;   // one-shot: only the first idle
            MoveAboutPanelToEnd();
        }

        /// <summary>
        /// True when a button whose caption contains Brand.AboutMatchText already
        /// exists on that ribbon tab and panel. Uses AdWindows (Autodesk.Windows),
        /// which sees the items of every add-in, not just this one.
        /// </summary>
        private static bool AboutButtonExistsOnRibbon(string tabTitle, string panelTitle)
        {
            try
            {
                var ribbon = Autodesk.Windows.ComponentManager.Ribbon;
                if (ribbon == null) return false;

                foreach (Autodesk.Windows.RibbonTab ribbonTab in ribbon.Tabs)
                {
                    if (!string.Equals(ribbonTab.Title, tabTitle,
                            StringComparison.OrdinalIgnoreCase)) continue;

                    foreach (Autodesk.Windows.RibbonPanel ribbonPanel in ribbonTab.Panels)
                    {
                        if (ribbonPanel.Source == null) continue;
                        if (!string.Equals(ribbonPanel.Source.Title, panelTitle,
                                StringComparison.OrdinalIgnoreCase)) continue;

                        foreach (Autodesk.Windows.RibbonItem item in ribbonPanel.Source.Items)
                            if (ItemTextMatchesAboutButton(item)) return true;
                    }
                }
            }
            catch (Exception)
            {
                /* AdWindows unavailable — fall through and add the button */
            }
            return false;
        }

        private static bool ItemTextMatchesAboutButton(Autodesk.Windows.RibbonItem item)
        {
            if (item == null) return false;

            string text = item.Text ?? string.Empty;
            if (text.IndexOf(Brand.AboutMatchText, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // A SplitButton or a stacked row holds its own children.
            var rowPanel = item as Autodesk.Windows.RibbonRowPanel;
            if (rowPanel != null)
                foreach (Autodesk.Windows.RibbonItem child in rowPanel.Items)
                    if (ItemTextMatchesAboutButton(child)) return true;

            return false;
        }

        /// <summary>
        /// Moves the shared About panel to the end of the brand's tab. Uses the
        /// unofficial but long-stable Autodesk.Windows ribbon model, and is wrapped
        /// so that a cosmetic tweak can never break add-in loading.
        /// </summary>
        private static void MoveAboutPanelToEnd()
        {
            try
            {
                var ribbon = Autodesk.Windows.ComponentManager.Ribbon;
                if (ribbon == null) return;

                foreach (Autodesk.Windows.RibbonTab tab in ribbon.Tabs)
                {
                    if (tab.Title != Brand.RibbonTab && tab.Id != Brand.RibbonTab) continue;

                    Autodesk.Windows.RibbonPanel about = null;
                    foreach (Autodesk.Windows.RibbonPanel p in tab.Panels)
                    {
                        if (p.Source == null || p.Source.Title == null) continue;
                        if (!p.Source.Title.Trim().Equals(Brand.AboutPanel,
                                StringComparison.OrdinalIgnoreCase)) continue;
                        about = p;
                        break;
                    }

                    if (about != null && tab.Panels[tab.Panels.Count - 1] != about)
                    {
                        tab.Panels.Remove(about);
                        tab.Panels.Add(about);
                    }
                    break;
                }
            }
            catch (Exception)
            {
                /* never let ribbon cosmetics interfere with loading */
            }
        }

        private static RibbonPanel GetOrCreatePanel(UIControlledApplication app,
            string tabName, string panelName)
        {
            foreach (RibbonPanel panel in app.GetRibbonPanels(tabName))
                if (panel.Name == panelName) return panel;
            return app.CreateRibbonPanel(tabName, panelName);
        }

        private static BitmapImage LoadImage(string fileName)
        {
            try
            {
                Assembly assembly = Assembly.GetExecutingAssembly();
                System.IO.Stream stream = null;

                foreach (string name in assembly.GetManifestResourceNames())
                {
                    if (!name.EndsWith(fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    stream = assembly.GetManifestResourceStream(name);
                    break;
                }
                if (stream == null) return null;

                using (stream)
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
