using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpaceSeparator.Core;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace SpaceSeparator.UI
{
    /// <summary>
    /// The plugin window: run settings and the colour highlight, over one plan view.
    ///
    /// Shown modally from the command, so every handler still runs inside the
    /// Revit API context and may open transactions directly.
    ///
    /// The window carries no report. Trace Walls writes a one-line outcome into
    /// the status strip and the whole story — every wall, every grille, every
    /// verdict — into the diagnostic log, which Open Log puts in front of the user.
    /// </summary>
    internal partial class SpaceSeparatorWindow : Window
    {
        private const double MmPerFoot = 304.8;

        private readonly TraceSession _session;
        private readonly Autodesk.Revit.UI.UIDocument _uiDoc;
        private readonly UserSettings _settings;
        private readonly TraceOptions _options = new TraceOptions();

        private readonly ObservableCollection<CheckItem> _links =
            new ObservableCollection<CheckItem>();
        private readonly ObservableCollection<CheckItem> _families =
            new ObservableCollection<CheckItem>();

        /// <summary>Allowed range of each numeric field, in millimetres.</summary>
        private readonly Dictionary<TextBox, double[]> _ranges =
            new Dictionary<TextBox, double[]>();

        private List<TrackedLine> _tracked = new List<TrackedLine>();
        private bool _loading = true;
        private bool _familiesScanned;

        private const string IdleStatus =
            "Trace Walls outlines the walls of this view with space separation lines. " +
            "The full report goes to the log.";

        public SpaceSeparatorWindow(TraceSession session, Autodesk.Revit.UI.UIDocument uiDoc)
        {
            _session = session;
            _uiDoc = uiDoc;
            _settings = UserSettings.Load();

            InitializeComponent();

            // A WPF window with no icon of its own shows the Revit "R", which the
            // Autodesk trademark guidelines do not allow in third-party UI.
            Branding.BrandIcon.Apply(this);
            LogoImage.Source = BrandImage("logo.png");
            if (LogoImage.Source == null) HeaderBorder.Visibility = Visibility.Collapsed;

            // The running version belongs in the title whether or not an update
            // exists: it is where people look to answer "which build is this".
            Title = "Space Separator " + UpdateChecker.CurrentVersion();
            ShowUpdateBanner();

            _ranges[MinHeightBox] = new[] { 0.0, 20000.0 };
            _ranges[GrilleWidthBox] = new[] { 50.0, 5000.0 };
            _ranges[GrilleToleranceBox] = new[] { 50.0, 5000.0 };

            PaintSwatches();
            FillContext();
            FillLinks();
            FillFamiliesFromSettings();
            ApplySettings();

            _loading = false;
            Loaded += OnWindowLoaded;
        }

        // ──────────────────────────────────────────────────────────────
        // Start-up
        // ──────────────────────────────────────────────────────────────

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            // Classifying the lines already on the view is a single collector pass,
            // cheap enough to do on opening; tracing is not, which is why nothing
            // else runs until the button is pressed.
            _tracked = ClassifyLines();
            UpdateLegend();
            SetStatus(IdleStatus);
        }

        private void FillContext()
        {
            ContextModel.Text = "Model: " + _session.Document.Title;
            ContextView.Text = "View: " + _session.View.Name;
            ContextLevel.Text = "Level: " + _session.View.GenLevel.Name +
                                " at " + Mm(_session.OutputZ) + " mm";
            ContextRange.Text = "View range: " + Mm(_session.ViewBandMin) +
                                " … " + Mm(_session.ViewBandMax) + " mm";

            ContextScope.Text = DescribeArea();
        }

        /// <summary>
        /// Where the run is restricted to, said plainly: this is the setting the
        /// user cannot change from the window, because it was made by what they had
        /// selected when the command started.
        /// </summary>
        private string DescribeArea()
        {
            ScopeRegion area = _session.SelectionArea;
            if (area != null)
            {
                int walls = _session.SelectedWalls.Count;
                return "Area: the outline you drew (" + area.Corners.Count + " corners), " +
                       "searched between " + Mm(_session.SelectionBandMin) + " and " +
                       Mm(_session.SelectionBandMax) + " mm — the height of the " +
                       (walls == 1 ? "selected wall" : walls + " selected walls") +
                       ", not the view range.";
            }

            if (_session.WantsArea)
                return "Area: the whole view — you chose not to draw one, so the " +
                       "selected walls set nothing and the view range applies.";

            if (_session.ScopeBoxes.Count > 0)
                return "Scope box: " + string.Join(", ", _session.ScopeBoxes.Select(s => s.Name));

            SelectionScopeReport report = _session.SelectionReport;

            if (report.LinkSelectedWholesale)
                return "Area: a link is selected as a whole. Select the walls inside it " +
                       "(Tab) to trace only their part of the plan; the whole view is traced now.";

            if (report.LinkedSelectionUnavailable)
                return "Area: the whole view. This Revit cannot report which elements " +
                       "inside a link are selected — use a scope box to narrow the run.";

            return "Area: the whole view — select walls or a scope box first to narrow it.";
        }

        private void FillLinks()
        {
            foreach (LinkSource link in ModelSources.Links(_session.Document, _session.View))
            {
                // Only top-level links are listed. What is nested inside one is
                // part of it and is traced with it, so it gets a line in the
                // tooltip instead of a row of its own.
                string label = link.NestedIds.Count == 0
                    ? link.Name
                    : link.Name + "  (+" + link.NestedIds.Count + " nested)";

                var item = new CheckItem(label, DescribeLink(link), link, link.Loaded);
                item.Toggled += OnLinkToggled;
                _links.Add(item);
            }

            LinksCombo.ItemsSource = _links;

            if (_links.Count == 0)
            {
                LinksCombo.IsEnabled = false;
                LinksCombo.Text = "No linked models on this view";
                return;
            }

            UpdateLinksSummary();
        }

        private static string DescribeLink(LinkSource link)
        {
            if (!link.Loaded) return "Not loaded - nothing can be read from it.";

            string text = link.DocumentTitle;

            if (link.WallCount >= 0)
                text += " - " + link.WallCount.ToString("N0", CultureInfo.CurrentCulture) +
                        " walls" + (link.NestedIds.Count > 0 ? " including the nested links" : string.Empty);

            if (link.NestedNames.Count > 0)
                text += Environment.NewLine + "Nested: " + string.Join(", ", link.NestedNames);

            return text;
        }

        /// <summary>
        /// The families remembered from last time, before the model has been
        /// scanned. A name with nothing to match in this project is kept all the
        /// same: it belongs to the user's setting, not to this model.
        /// </summary>
        private void FillFamiliesFromSettings()
        {
            foreach (string name in _settings.GrilleFamilies.Where(n => !string.IsNullOrWhiteSpace(n)))
                AddFamily(name, "From your saved settings.", true);

            FamiliesCombo.ItemsSource = _families;
            UpdateFamiliesSummary();
        }

        private void AddFamily(string name, string detail, bool isChecked)
        {
            var item = new CheckItem(name.Trim(), detail, name.Trim(), isChecked);
            item.Toggled += OnFamilyToggled;
            _families.Add(item);
        }

        private void ApplySettings()
        {
            HostWallsCheck.IsChecked = _settings.IncludeHostWalls;
            RoomBoundingCheck.IsChecked = _settings.OnlyRoomBounding;
            MinHeightBox.Text = Number(_settings.MinWallHeightMm);

            CutGrillesCheck.IsChecked = _settings.CutGrilleOpenings;
            GrilleWidthBox.Text = Number(_settings.GrilleCutSizeMm);
            GrilleToleranceBox.Text = Number(_settings.GrilleSnapToleranceMm);

            // Rebuild all resets the edit journal, so it is a decision taken for one
            // run and never carried over from the last one.
            ModeUpdate.IsChecked = true;
            ToggleGrilleFields();
        }

        private void SaveSettings()
        {
            _settings.IncludeHostWalls = HostWallsCheck.IsChecked == true;
            _settings.OnlyRoomBounding = RoomBoundingCheck.IsChecked == true;
            _settings.MinWallHeightMm = ReadMm(MinHeightBox, _settings.MinWallHeightMm);

            _settings.CutGrilleOpenings = CutGrillesCheck.IsChecked == true;
            _settings.GrilleCutSizeMm = ReadMm(GrilleWidthBox, _settings.GrilleCutSizeMm);
            _settings.GrilleSnapToleranceMm = ReadMm(GrilleToleranceBox, _settings.GrilleSnapToleranceMm);
            _settings.GrilleFamilies = CheckedFamilies();

            _settings.Save();
        }

        // ──────────────────────────────────────────────────────────────
        // Drop-downs
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Opens the list when the click lands on the text part rather than on the
        /// arrow. An editable ComboBox only drops down from its arrow, and the text
        /// is the wider target of the two.
        /// </summary>
        private void OnCheckComboMouseDown(object sender, MouseButtonEventArgs e)
        {
            var combo = sender as ComboBox;
            if (combo == null || !combo.IsEnabled) return;

            // Clicks on the arrow are left to the ComboBox: it already opens and
            // closes correctly, and taking them over would fight its own handling.
            if (Ancestor<System.Windows.Controls.Primitives.ToggleButton>(
                    e.OriginalSource as DependencyObject) != null) return;

            if (combo == FamiliesCombo) EnsureFamiliesScanned();

            combo.IsDropDownOpen = !combo.IsDropDownOpen;
            e.Handled = true;
        }

        private void OnFamiliesDropDownOpened(object sender, EventArgs e)
        {
            EnsureFamiliesScanned();
        }

        /// <summary>
        /// Nothing in these lists is ever selected, and an editable ComboBox rewrites
        /// its text from the selection as it closes — which would wipe the summary.
        /// </summary>
        private void OnCheckComboClosed(object sender, EventArgs e)
        {
            if (sender == LinksCombo) UpdateLinksSummary();
            else UpdateFamiliesSummary();
        }

        /// <summary>
        /// Walks every family instance of the view and of the chosen links, which
        /// is the most expensive thing this window does — so it happens once, when
        /// the list is first opened, and not on every run.
        /// </summary>
        private void EnsureFamiliesScanned()
        {
            if (_familiesScanned) return;
            _familiesScanned = true;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                HashSet<long> linkIds = CheckedLinkIds();

                List<FamilySource> found = ModelSources.Families(
                    _session.Document, _session.View, linkIds);

                var known = new HashSet<string>(
                    _families.Select(i => i.Label), StringComparer.CurrentCultureIgnoreCase);

                foreach (FamilySource family in found)
                {
                    if (known.Contains(family.Name)) continue;
                    AddFamily(family.Name, Describe(family), false);
                }

                // Saved names keep their place at the top, but say so once the model
                // has been read: a family that is not here will cut nothing.
                var present = new HashSet<string>(
                    found.Select(f => f.Name), StringComparer.CurrentCultureIgnoreCase);

                foreach (CheckItem item in _families)
                {
                    if (present.Contains(item.Label))
                    {
                        FamilySource match = found.First(f =>
                            string.Equals(f.Name, item.Label, StringComparison.CurrentCultureIgnoreCase));
                        item.Detail = Describe(match);
                    }
                    else
                    {
                        item.Detail = "Not placed in this model — kept from your settings.";
                    }
                }

                UpdateFamiliesSummary();
            }
            catch (Exception ex)
            {
                _session.Log.Error("ScanFamilies", ex);
                _session.Log.Flush();
                SetStatus("The family list could not be read: " + ex.Message +
                          " You can still type nothing and leave the saved names as they are.");
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private static string Describe(FamilySource family)
        {
            return family.Instances.ToString("N0", CultureInfo.CurrentCulture) +
                   " placed in " + string.Join(", ", family.Sources);
        }

        private void OnLinkToggled(object sender, EventArgs e)
        {
            UpdateLinksSummary();

            // The family list was read from the links that were ticked at the time,
            // so a change to them makes it worth reading again.
            _familiesScanned = false;
            if (!_loading) SetStatus(IdleStatus);
        }

        private void OnFamilyToggled(object sender, EventArgs e)
        {
            UpdateFamiliesSummary();
            if (!_loading) SetStatus(IdleStatus);
        }

        private void UpdateLinksSummary()
        {
            int ticked = _links.Count(i => i.IsChecked);

            LinksCombo.Text =
                ticked == 0 ? "None — this model only"
                : ticked == _links.Count ? "All " + _links.Count + " links"
                : ticked == 1 ? ((LinkSource)_links.First(i => i.IsChecked).Tag).Name
                : ticked + " of " + _links.Count + " links";
        }

        private void UpdateFamiliesSummary()
        {
            List<string> ticked = CheckedFamilies();

            FamiliesCombo.Text =
                ticked.Count == 0 ? "None — no openings will be cut"
                : ticked.Count == 1 ? ticked[0]
                : ticked[0] + " + " + (ticked.Count - 1) + " more";
        }

        /// <summary>
        /// The ticked links and everything nested inside them: a nested link has an
        /// instance of its own in the host document, and the trace walks instances.
        /// </summary>
        private HashSet<long> CheckedLinkIds()
        {
            var ids = new HashSet<long>();

            foreach (CheckItem item in _links.Where(i => i.IsChecked))
                foreach (long id in ((LinkSource)item.Tag).AllIds)
                    ids.Add(id);

            return ids;
        }

        private List<string> CheckedFamilies()
        {
            return _families.Where(i => i.IsChecked).Select(i => i.Label).ToList();
        }

        // ──────────────────────────────────────────────────────────────
        // Running
        // ──────────────────────────────────────────────────────────────

        private void OnTraceWalls(object sender, RoutedEventArgs e)
        {
            ReadOptions();

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                TraceAnalysis analysis = _session.Analyze(_options);

                if (!analysis.CanApply)
                {
                    SetStatus(analysis.Blocker + "  Nothing was written — see the log.");
                    return;
                }

                WriteResult result = _session.Apply(analysis);

                // Re-reading the lines is one collector pass; recomputing the
                // contour is not, so only the lines are refreshed here.
                _tracked = ClassifyLines();
                UpdateLegend();
                if (HighlightCheck.IsChecked == true) ApplyHighlight(true);

                SaveSettings();
                _uiDoc.RefreshActiveView();

                SetStatus(Outcome(result, analysis));
            }
            catch (Exception ex)
            {
                _session.Log.Error("Apply", ex);
                _session.Log.Flush();
                SetStatus("Failed: " + ex.GetType().Name + " — " + ex.Message + "  See the log.");
                Autodesk.Revit.UI.TaskDialog.Show("Space Separator",
                    ex.GetType().Name + ": " + ex.Message + Environment.NewLine +
                    Environment.NewLine + "Log: " + _session.Log.Path);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private static string Outcome(WriteResult result, TraceAnalysis analysis)
        {
            var parts = new List<string> { result.Created + " lines written" };

            if (result.Deleted > 0) parts.Add(result.Deleted + " of the plugin's own replaced");
            if (analysis.SkippedByUser > 0) parts.Add(analysis.SkippedByUser + " held back as your edits");
            if (result.Failed > 0) parts.Add(result.Failed + " refused by Revit");

            string text = "Done: " + string.Join(", ", parts) + ".";

            if (analysis.Cut != null && analysis.Cut.GrillesFound > 0)
                text += "  Transfer grilles: " + analysis.Cut.GrillesSnapped +
                        " of " + analysis.Cut.GrillesFound + " cut an opening.";

            return text + "  Full report in the log.";
        }

        private void ReadOptions()
        {
            _options.IncludeHostWalls = HostWallsCheck.IsChecked == true;
            _options.OnlyRoomBounding = RoomBoundingCheck.IsChecked == true;
            _options.MinWallHeight = ReadMm(MinHeightBox, _settings.MinWallHeightMm) / MmPerFoot;

            _options.LinkIds = CheckedLinkIds();
            _options.LinkNames = _links.Where(i => i.IsChecked)
                .Select(i => ((LinkSource)i.Tag).Name).ToList();

            _options.CutGrilleOpenings = CutGrillesCheck.IsChecked == true;
            _options.GrilleFamilies = CheckedFamilies();
            _options.GrilleCutSize = ReadMm(GrilleWidthBox, _settings.GrilleCutSizeMm) / MmPerFoot;
            _options.GrilleSnapTolerance =
                ReadMm(GrilleToleranceBox, _settings.GrilleSnapToleranceMm) / MmPerFoot;

            _options.RebuildAll = ModeRebuild.IsChecked == true;
        }

        // ──────────────────────────────────────────────────────────────
        // Highlight
        // ──────────────────────────────────────────────────────────────

        private void OnHighlightChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                if (_tracked.Count == 0) _tracked = ClassifyLines();

                bool on = HighlightCheck.IsChecked == true;
                ApplyHighlight(on);
                UpdateLegend();
                _uiDoc.RefreshActiveView();

                SetStatus(on
                    ? "Highlight on for " + _tracked.Count + " lines on this view."
                    : "Highlight removed.");
            }
            catch (Exception ex)
            {
                SetStatus("Highlight failed: " + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ApplyHighlight(bool on)
        {
            if (on) LineHighlighter.Apply(_session.Document, _session.View, _tracked);
            else LineHighlighter.Clear(_session.Document, _session.View, _tracked);
        }

        private List<TrackedLine> ClassifyLines()
        {
            return LineTracking.Classify(
                _session.Document, _session.View, _session.View.GenLevel.Id);
        }

        private void PaintSwatches()
        {
            SwatchPlugin.Fill = Swatch(LineHighlighter.PluginColor);
            SwatchModified.Fill = Swatch(LineHighlighter.ModifiedColor);
            SwatchUser.Fill = Swatch(LineHighlighter.UserColor);
            SwatchPinned.Fill = Swatch(LineHighlighter.PinnedColor);
        }

        private static Brush Swatch(Autodesk.Revit.DB.Color color)
        {
            var brush = new SolidColorBrush(
                Color.FromRgb(color.Red, color.Green, color.Blue));
            brush.Freeze();
            return brush;
        }

        private void UpdateLegend()
        {
            int plugin, modified, user, pinned;
            LineHighlighter.Tally(_tracked, out plugin, out modified, out user, out pinned);

            LegendPlugin.Text = "Built by the plugin, untouched — " + plugin;
            LegendModified.Text = "Built by the plugin, edited — " + modified;
            LegendUser.Text = "Drawn by the user — " + user;
            LegendPinned.Text = "Pinned, never touched — " + pinned;
        }

        // ──────────────────────────────────────────────────────────────
        // Small handlers
        // ──────────────────────────────────────────────────────────────

        private void OnSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SetStatus(IdleStatus);
        }

        private void OnGrilleToggle(object sender, RoutedEventArgs e)
        {
            ToggleGrilleFields();
            OnSettingChanged(sender, e);
        }

        private void ToggleGrilleFields()
        {
            bool on = CutGrillesCheck.IsChecked == true;
            FamiliesLabel.IsEnabled = on;
            FamiliesCombo.IsEnabled = on;
            GrilleWidthLabel.IsEnabled = on;
            GrilleWidthBox.IsEnabled = on;
            GrilleToleranceLabel.IsEnabled = on;
            GrilleToleranceBox.IsEnabled = on;
        }

        private void OnNumericInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(char.IsDigit);
        }

        private void OnNumericLostFocus(object sender, RoutedEventArgs e)
        {
            var box = sender as TextBox;
            if (box == null) return;
            box.Text = Number(ReadMm(box, 0));
        }

        private void OnOpenLog(object sender, RoutedEventArgs e)
        {
            try
            {
                _session.Log.Flush();

                if (string.IsNullOrEmpty(_session.Log.Path) || !File.Exists(_session.Log.Path))
                {
                    SetStatus("The log is written when Trace Walls runs — there is nothing in it yet.");
                    return;
                }

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    _session.Log.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Space Separator",
                    "Could not open the log." + Environment.NewLine +
                    _session.Log.Path + Environment.NewLine + Environment.NewLine + ex.Message);
            }
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>
        /// The background check started at Revit startup may have found a newer
        /// published version. It is only ever a notice: clicking opens the download
        /// page, and the user runs the installer themselves.
        /// </summary>
        private void ShowUpdateBanner()
        {
            string text = UpdateChecker.BannerText();
            if (string.IsNullOrEmpty(text)) return;

            UpdateBannerText.Text = text;
            UpdateBanner.Visibility = Visibility.Visible;
        }

        private void OnUpdateBannerClick(object sender, MouseButtonEventArgs e)
        {
            UpdateChecker.OpenDownloadPage();
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            SaveSettings();
        }

        private void SetStatus(string text)
        {
            StatusText.Text = text;
        }

        // ──────────────────────────────────────────────────────────────
        // Helpers
        // ──────────────────────────────────────────────────────────────

        /// <summary>Value of a numeric field in millimetres, clamped to its range.</summary>
        private double ReadMm(TextBox box, double fallback)
        {
            double value;
            if (!double.TryParse(box.Text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out value) &&
                !double.TryParse(box.Text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value))
            {
                value = fallback;
            }

            double[] range;
            if (_ranges.TryGetValue(box, out range))
            {
                if (value < range[0]) value = range[0];
                if (value > range[1]) value = range[1];
            }

            return value;
        }

        private static string Number(double value)
        {
            return value.ToString("0", CultureInfo.CurrentCulture);
        }

        private static string Mm(double internalUnits)
        {
            return (internalUnits * MmPerFoot).ToString("0", CultureInfo.CurrentCulture);
        }

        private static T Ancestor<T>(DependencyObject start) where T : DependencyObject
        {
            while (start != null)
            {
                var found = start as T;
                if (found != null) return found;
                start = VisualTreeHelper.GetParent(start);
            }
            return null;
        }

        /// <summary>
        /// A brand image embedded under a brand-neutral resource name, the way the
        /// other add-ins load theirs.
        /// </summary>
        private static ImageSource BrandImage(string fileName)
        {
            try
            {
                Assembly assembly = Assembly.GetExecutingAssembly();
                Stream stream = null;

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
