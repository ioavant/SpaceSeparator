using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SpaceSeparator.Core
{
    /// <summary>Everything the settings form can change about a run.</summary>
    public sealed class TraceOptions
    {
        public bool IncludeHostWalls { get; set; } = true;
        public bool OnlyRoomBounding { get; set; } = true;
        public double MinWallHeight { get; set; } = 1500.0 / 304.8;

        /// <summary>
        /// RVT link instances to trace, by element id. null means every link
        /// visible on the view; an empty set means none. The same set rules the
        /// grille scan, so a grille is only looked for where its wall is.
        /// </summary>
        public HashSet<long> LinkIds { get; set; }

        /// <summary>Names behind <see cref="LinkIds"/>, for the log.</summary>
        public List<string> LinkNames { get; set; } = new List<string>();

        public bool CutGrilleOpenings { get; set; } = true;

        /// <summary>
        /// Transfer-grille families, each matched as a fragment of the family or
        /// type name. Empty cuts nothing.
        /// </summary>
        public List<string> GrilleFamilies { get; set; } =
            new List<string> { OpeningCutter.DefaultFamilyNamePart };

        public double GrilleCutSize { get; set; } = OpeningCutter.DefaultCutSize;
        public double GrilleSnapTolerance { get; set; } = OpeningCutter.DefaultSnapTolerance;

        /// <summary>
        /// Wipe the edit journal and rebuild from scratch. Pinned lines survive
        /// even this: a pin is the user saying "leave this alone".
        /// </summary>
        public bool RebuildAll { get; set; }
    }

    /// <summary>
    /// Result of a dry run: everything needed to describe what would happen and,
    /// if the user accepts, to write it without recomputing.
    /// </summary>
    public sealed class TraceAnalysis
    {
        public List<ViewBand> Bands { get; set; }
        public ViewBandReport BandReport { get; set; }
        public List<ScopeRegion> ScopeBoxes { get; set; }

        public List<WallRef> Walls { get; set; }
        public CollectReport Collect { get; set; }
        public CollectOptions CollectOptions { get; set; }

        public OutlineResult Outline { get; set; }
        public GrilleScanReport GrilleScan { get; set; }
        public CutReport Cut { get; set; }

        public List<TrackedLine> Tracked { get; set; }
        public TrackingState State { get; set; }
        public HashSet<string> Removals { get; set; }
        public HashSet<string> Suppressed { get; set; }

        public List<Curve> CurvesToWrite { get; set; }
        public List<ElementId> ToDelete { get; set; }
        public int SkippedByUser { get; set; }
        public bool RebuildAll { get; set; }

        /// <summary>Set when the run cannot go ahead; the form shows it and stops.</summary>
        public string Blocker { get; set; }
        public bool CanApply { get { return Blocker == null; } }
    }

    /// <summary>
    /// Runs the trace pipeline for one plan view. Separated from the command so the
    /// settings form can re-run the analysis whenever an option changes and apply
    /// exactly the result the user is looking at.
    ///
    /// Analyze writes nothing; Apply does all the writing in one transaction.
    /// </summary>
    public sealed class TraceSession
    {
        private readonly UIDocument _uiDoc;
        private readonly ViewPlan _view;
        private readonly DiagnosticLog _log;
        private readonly ICollection<ElementId> _selection;

        public TraceSession(UIApplication uiApp, UIDocument uiDoc, ViewPlan view, DiagnosticLog log)
        {
            _uiDoc = uiDoc;
            _view = view;
            _log = log;

            // The selection is how the user narrows a run: a scope box or a plan
            // region picked beforehand. Captured once, before the form takes over.
            _selection = uiDoc.Selection.GetElementIds();

            OutputZ = WallCollector.ModelElevation(view.GenLevel);

            double bandMin, bandMax;
            WallCollector.ResolveVisibleBand(uiDoc.Document, view, out bandMin, out bandMax);
            ViewBandMin = bandMin;
            ViewBandMax = bandMax;

            // A scope box picked before the run defines the working area and the
            // storey; a plan region can only give the area. Resolved here so the
            // window can state it before anything is traced.
            ScopeBoxes = ScopeRegion.FromSelection(uiDoc.Document, _selection);

            // No scope box, but walls picked instead: they settle the storey, and
            // the command asks for the plan area before the window opens.
            if (ScopeBoxes.Count == 0)
            {
                SelectionReport = new SelectionScopeReport();
                SelectedWalls = SelectionScope.SelectedWalls(uiDoc, SelectionReport);

                double wallMin, wallMax;
                if (SelectionScope.Band(SelectedWalls, out wallMin, out wallMax))
                {
                    SelectionBandMin = wallMin;
                    SelectionBandMax = wallMax;
                    WantsArea = true;
                }
            }

            TraceLog.LogHeader(log, uiApp, uiDoc.Document, view, bandMin, bandMax, OutputZ);
            TraceLog.LogSelection(log, SelectedWalls, SelectionReport,
                WantsArea, SelectionBandMin, SelectionBandMax);
        }

        public Document Document { get { return _uiDoc.Document; } }

        /// <summary>
        /// Working areas the user had picked when the command started: the scope
        /// boxes in the selection, or the one area derived from selected walls.
        /// </summary>
        public List<ScopeRegion> ScopeBoxes { get; private set; }

        /// <summary>The area the engineer drew, null until they do.</summary>
        public ScopeRegion SelectionArea { get; private set; }

        /// <summary>
        /// True when walls were selected and the command should ask for an area
        /// before opening the window.
        /// </summary>
        public bool WantsArea { get; private set; }

        /// <summary>Elevation range of the selected walls — the storey to search in.</summary>
        public double SelectionBandMin { get; private set; }
        public double SelectionBandMax { get; private set; }

        /// <summary>
        /// Takes the area the engineer drew. The outline is theirs; the elevations
        /// come from the walls they selected, which is what makes this different
        /// from working off the view range.
        /// </summary>
        public void UseArea(IList<XYZ> corners, string method)
        {
            if (!WantsArea || corners == null || corners.Count < 3) return;

            string name = "Нарисованная область";
            string source = method + ", отметки по выбранным стенам " +
                            SelectionScope.Origin(SelectedWalls) +
                            " (" + DiagnosticLog.Mm(SelectionBandMin) + " … " +
                            DiagnosticLog.Mm(SelectionBandMax) + " мм)";

            SelectionArea = ScopeRegion.FromPolygon(name, corners,
                SelectionBandMin, SelectionBandMax, source, SelectedWalls.Count);

            if (SelectionArea == null) return;

            ScopeBoxes.Add(SelectionArea);
            TraceLog.LogArea(_log, SelectionArea);
            _log.Flush();
        }

        /// <summary>Walls the area was built from.</summary>
        public List<SelectedWall> SelectedWalls { get; private set; } = new List<SelectedWall>();

        /// <summary>What the selection held, for the window and the log.</summary>
        public SelectionScopeReport SelectionReport { get; private set; } = new SelectionScopeReport();

        public ViewPlan View { get { return _view; } }
        public DiagnosticLog Log { get { return _log; } }

        /// <summary>Elevation the separation lines are written at.</summary>
        public double OutputZ { get; private set; }
        public double ViewBandMin { get; private set; }
        public double ViewBandMax { get; private set; }

        public TraceAnalysis Analyze(TraceOptions options)
        {
            Document doc = Document;
            var analysis = new TraceAnalysis { RebuildAll = options.RebuildAll };

            analysis.ScopeBoxes = ScopeBoxes;

            // Plan regions override the view range inside their boundary, so the
            // view resolves into a set of bands rather than one. Walls and grilles
            // are then judged exactly where they stand, as the user sees them.
            analysis.BandReport = new ViewBandReport();
            analysis.Bands = ViewBands.Resolve(
                doc, _view, _selection, analysis.ScopeBoxes, analysis.BandReport);
            TraceLog.LogBands(_log, analysis.Bands, analysis.BandReport);

            analysis.CollectOptions = new CollectOptions
            {
                IncludeHostWalls = options.IncludeHostWalls,
                LinkIds = options.LinkIds,
                LinkNames = options.LinkNames,
                OnlyRoomBounding = options.OnlyRoomBounding,
                MinWallHeight = options.MinWallHeight,
                ScopeBoxes = analysis.ScopeBoxes
            };
            analysis.Collect = new CollectReport();

            analysis.Walls = WallCollector.Collect(
                doc, _view, analysis.Bands, analysis.CollectOptions, analysis.Collect);

            TraceLog.LogWalls(_log, analysis.Collect, analysis.CollectOptions,
                analysis.Walls, analysis.Bands);
            _log.Flush();

            if (analysis.Walls.Count == 0)
            {
                analysis.Blocker = analysis.BandReport.ScopedToSelection
                    ? "No walls inside the selected area. Check its elevation range and its position in plan."
                    : "No walls within the elevation range of this view. Check the view range, the crop region and the visibility of the architectural link.";
                return analysis;
            }

            analysis.Outline = WallOutlineBuilder.Build(
                analysis.Walls, OutputZ, doc.Application.ShortCurveTolerance);

            TraceLog.LogOutline(_log, analysis.Outline, doc.Application.ShortCurveTolerance);
            _log.Flush();

            if (analysis.Outline.Curves.Count == 0)
            {
                analysis.Blocker =
                    $"{analysis.Walls.Count} walls were found, but no contour could be built " +
                    $"({analysis.Outline.WallsSkipped} walls skipped).";
                return analysis;
            }

            // Transfer grilles cut gaps in the contour so a Space flows through the
            // wall instead of stopping at it. Same visibility bands as the walls:
            // if the grille shows on this view, it counts.
            analysis.GrilleScan = new GrilleScanReport();
            List<GrilleRef> grilles = options.CutGrilleOpenings
                ? OpeningCutter.CollectGrilles(doc, _view, analysis.Bands,
                    options.GrilleFamilies, options.LinkIds, analysis.GrilleScan)
                : new List<GrilleRef>();

            analysis.Cut = OpeningCutter.Apply(
                analysis.Outline.Curves, grilles, doc.Application.ShortCurveTolerance,
                options.GrilleCutSize, options.GrilleSnapTolerance);

            TraceLog.LogGrilles(_log, options, analysis.GrilleScan, analysis.Cut,
                analysis.Outline.Curves.Count);
            _log.Flush();

            PlanWrite(analysis, options);
            return analysis;
        }

        /// <summary>
        /// Decides which existing lines go and which new ones come, from the
        /// tracking journal. Nothing is written here.
        /// </summary>
        private void PlanWrite(TraceAnalysis analysis, TraceOptions options)
        {
            Document doc = Document;
            ElementId levelId = _view.GenLevel.Id;

            analysis.Tracked = LineTracking.Classify(doc, _view, levelId);
            analysis.State = LineTracking.LoadState(doc);
            analysis.Removals = LineTracking.CollectUserRemovals(analysis.State, analysis.Tracked);

            // Suppressed = everything the user deleted or reshaped, accumulated
            // across runs. Rebuild all is the explicit reset of that memory.
            var suppressed = new HashSet<string>(analysis.State.Suppressed);
            foreach (string fingerprint in analysis.Removals) suppressed.Add(fingerprint);
            if (options.RebuildAll) suppressed.Clear();
            analysis.Suppressed = suppressed;

            // Pinned lines are never deleted, not even by rebuild all.
            List<TrackedLine> toKeep = analysis.Tracked
                .Where(l => l.Pinned || (!options.RebuildAll && l.IsProtected))
                .ToList();
            analysis.ToDelete = analysis.Tracked
                .Where(l => !toKeep.Contains(l))
                .Select(l => l.Element.Id)
                .ToList();

            // Never stack a fresh line on top of one that survives.
            var occupied = new HashSet<string>(toKeep
                .Select(l => l.CurrentFingerprint)
                .Where(f => f != null));

            var curvesToWrite = new List<Curve>();
            var droppedRows = new List<string>();

            foreach (Curve curve in analysis.Cut.Curves)
            {
                string fingerprint = LineTracking.Fingerprint(curve, levelId);
                string reason = null;

                if (occupied.Contains(fingerprint)) reason = "дубль живой линии";
                else if (!options.RebuildAll && suppressed.Contains(fingerprint))
                    reason = "в журнале правок (удалена/изменена пользователем)";

                if (reason == null)
                {
                    curvesToWrite.Add(curve);
                    continue;
                }

                droppedRows.Add(TraceLog.DescribeCurve(curve) + " — " + reason);
            }

            analysis.CurvesToWrite = curvesToWrite;
            analysis.SkippedByUser = analysis.Cut.Curves.Count - curvesToWrite.Count;

            TraceLog.LogTracking(_log, analysis.Tracked, analysis.State, analysis.Removals,
                suppressed, occupied, analysis.ToDelete.Count, analysis.Cut.Curves.Count,
                curvesToWrite, droppedRows, options.RebuildAll);
            _log.Flush();
        }

        public WriteResult Apply(TraceAnalysis analysis)
        {
            Document doc = Document;
            var result = new WriteResult();
            string runId = DateTime.Now.ToString("yyyyMMdd_HHmmss");

            using (var t = new Transaction(doc, "Space Separator: trace walls"))
            {
                t.Start();

                result.Deleted = SeparatorWriter.Delete(doc, analysis.ToDelete);

                WriteResult written = SeparatorWriter.Write(
                    doc, _view, analysis.CurvesToWrite, _view.GenLevel, runId);
                result.Created = written.Created;
                result.Failed = written.Failed;
                result.LastError = written.LastError;
                result.LevelName = written.LevelName;
                result.SketchPlaneSource = written.SketchPlaneSource;

                analysis.State.Created = new HashSet<string>(written.Fingerprints);
                analysis.State.Suppressed = analysis.Suppressed;
                LineTracking.SaveState(doc, analysis.State);

                t.Commit();
            }

            TraceLog.LogWrite(_log, result, analysis.CurvesToWrite.Count, runId);
            _log.Flush();

            return result;
        }
    }
}
