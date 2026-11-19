using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// Writes the per-run diagnostic log. The UI carries counters; this carries the
    /// per-element verdicts behind them, so a wall that is visible on screen but
    /// missing from the contour can be traced back to the test that dropped it.
    ///
    /// Log text stays in Russian: it is a working artefact for the engineer, not
    /// part of the interface.
    /// </summary>
    internal static class TraceLog
    {
        /// <summary>Contour lines listed individually in the log.</summary>
        private const int MaxLoggedCurves = 2000;

        /// <summary>
        /// How far outside the view band a rejected wall still earns a row in the
        /// log. Anything further away belongs to another storey and is only counted.
        /// </summary>
        private const double NearBandMargin = 3000.0 / 304.8;

        /// <summary>
        /// What the selection held and what area it produced. Written right after
        /// the header, because "only part of the floor was traced" is answered here
        /// and nowhere else.
        /// </summary>
        public static void LogSelection(DiagnosticLog log, IList<SelectedWall> walls,
            SelectionScopeReport report, bool wantsArea, double bandMin, double bandMax)
        {
            if (report == null) return;

            log.Section("ВЫБРАННЫЕ СТЕНЫ");

            if (report.LinkedSelectionUnavailable)
            {
                log.Line("  В выборе связь, но Revit этой версии (до 2023) не сообщает,");
                log.Line("  какой элемент внутри связи выбран — область по стенам недоступна.");
                log.Line("  Обходной путь: scope box, либо стены активной модели.");
                return;
            }

            if (report.LinkSelectedWholesale)
            {
                log.Line("  В выборе связь целиком, а не стены внутри неё.");
                log.Line("  Чтобы задать область, выбери сами стены (Tab по элементу связи).");
                return;
            }

            log.Pair("Выбрано стен", (walls != null ? walls.Count : 0));
            log.Pair("  в активной модели", report.HostWalls);
            log.Pair("  в связях", report.LinkedWalls);
            log.Pair("Прочих элементов в выборе", report.OtherElements +
                (report.IgnoredCategories.Count > 0
                    ? " (" + string.Join(", ", report.IgnoredCategories) + " — не в счёт)"
                    : string.Empty));
            log.Pair("Стен без габарита", report.NoExtents);

            if (!wantsArea)
            {
                log.Line("  Стен в выборе нет — диапазон поиска берём у вида, обводим весь вид.");
                return;
            }

            log.Pair("Диапазон поиска по выбранным стенам",
                DiagnosticLog.Mm(bandMin) + " … " + DiagnosticLog.Mm(bandMax) + " мм" +
                " (вместо диапазона вида)");

            if (report.Rows.Count > 0)
            {
                log.Blank();
                log.Line("  Выбранные стены:");
                foreach (string row in report.Rows) log.Line("    " + row);
                if (walls != null && walls.Count > report.Rows.Count)
                    log.Line("    … и ещё " + (walls.Count - report.Rows.Count));
            }
        }

        /// <summary>The area the engineer drew, once they have.</summary>
        public static void LogArea(DiagnosticLog log, ScopeRegion area)
        {
            log.Section("НАРИСОВАННАЯ ОБЛАСТЬ");

            if (area == null)
            {
                log.Line("  Область не задана — обводим весь вид.");
                return;
            }

            log.Pair("Область", area.Describe());
            log.Pair("  углы", area.DescribeCorners());
        }

        public static void LogHeader(DiagnosticLog log, UIApplication uiApp,
            Document doc, ViewPlan view, double bandMin, double bandMax, double outputZ)
        {
            log.Line("Space Separator — журнал прогона Trace Walls");
            log.Line(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            log.Section("КОНТЕКСТ");
            log.Pair("Revit", uiApp.Application.VersionNumber + " " + uiApp.Application.VersionBuild);
            log.Pair("Модель", doc.Title);
            log.Pair("Путь", string.IsNullOrEmpty(doc.PathName) ? "(не сохранена)" : doc.PathName);
            log.Pair("Вид", view.Name + "  (id " + DiagnosticLog.Id(view.Id) + ")");
            log.Pair("Тип вида", view.ViewType.ToString());
            log.Pair("Детализация", view.DetailLevel.ToString());
            log.Pair("Дисциплина", view.Discipline.ToString());
            log.Pair("Уровень вида", view.GenLevel.Name);
            log.Pair("  Elevation (свойства уровня)", DiagnosticLog.Mm(view.GenLevel.Elevation) + " мм");
            log.Pair("  ProjectElevation (модель)", DiagnosticLog.Mm(view.GenLevel.ProjectElevation) + " мм");
            log.Pair("Линии строятся на отметке", DiagnosticLog.Mm(outputZ) + " мм");
            log.Pair("Диапазон поиска стен", DiagnosticLog.Mm(bandMin) + " … " +
                                             DiagnosticLog.Mm(bandMax) + " мм");
            log.Pair("Подрезка вида включена", view.CropBoxActive);
            log.Pair("ShortCurveTolerance",
                DiagnosticLog.Mm(doc.Application.ShortCurveTolerance) + " мм");

            try
            {
                PlanViewRange range = view.GetViewRange();
                log.Blank();
                log.Line("  Диапазон вида (View Range), как задан:");
                foreach (PlanViewPlane plane in new[]
                {
                    PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane,
                    PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane
                })
                {
                    ElementId id = range.GetLevelId(plane);
                    var level = doc.GetElement(id) as Level;
                    string source = level != null
                        ? level.Name + " " + DiagnosticLog.Mm(level.ProjectElevation) + " мм"
                        : "(Unlimited / Level Above / Level Below)";
                    log.Line("    " + plane.ToString().PadRight(18) + ": " + source +
                             ", смещение " + DiagnosticLog.Mm(range.GetOffset(plane)) + " мм");
                }
            }
            catch (Exception ex)
            {
                log.Line("    диапазон вида не читается: " + ex.Message);
            }
        }

        public static void LogBands(DiagnosticLog log, IList<ViewBand> bands,
            ViewBandReport report)
        {
            log.Section("ЭТАП 0 — ДИАПАЗОНЫ ВИДА И PLAN REGIONS");
            log.Pair("Режим", !report.ScopedToSelection
                ? "весь вид (Plan Region перекрывают вид внутри своих контуров)"
                : report.ScopeBoxBands > 0
                    ? "по выбранным scope box: их контур и их отметки"
                    : "по выбранным Plan Region (вне их границ ничего не строим)");
            log.Pair("Диапазонов из scope box", report.ScopeBoxBands);
            log.Pair("Plan Region найдено", report.PlanRegionsFound);
            log.Pair("Plan Region в работе", report.PlanRegionsUsed);
            log.Pair("Диапазон взят у вида, не у региона", report.RangesBorrowed);
            log.Pair("Диапазонов всего", bands.Count);

            log.Blank();
            log.Line("  Действующие диапазоны (Plan Region перекрывают вид внутри своего контура):");
            foreach (ViewBand band in bands)
            {
                log.Line("    " + band.Label +
                    ": " + DiagnosticLog.Mm(band.Min) + " … " + DiagnosticLog.Mm(band.Max) + " мм" +
                    "  [" + band.RangeSource + "; контур: " + band.BoundarySource + "]");
            }

            if (report.Rows.Count > 0)
            {
                log.Blank();
                log.Line("  Области подробно:");
                foreach (string row in report.Rows) log.Line("    " + row);
            }

            if (report.Notes.Count > 0)
            {
                log.Blank();
                log.Line("  Обратить внимание:");
                foreach (string row in report.Notes) log.Line("    " + row);
            }

            if (report.Unreadable.Count > 0)
            {
                log.Blank();
                log.Line("  ВНИМАНИЕ: Plan Region не удалось учесть — внутри них действует View Range вида:");
                foreach (string row in report.Unreadable) log.Line("    " + row);
            }

            if (report.Details.Count > 0)
            {
                log.Blank();
                log.Line("  Разбор элементов Plan Region (для доработки, если что-то не прочиталось):");
                foreach (string row in report.Details) log.Line("    " + row);
            }

            if (report.Parameters.Count > 0)
            {
                log.Blank();
                log.Line("  Все параметры элементов Plan Region — здесь искать диапазон,");
                log.Line("  если объектная модель его не отдаёт:");
                foreach (string row in report.Parameters) log.Line("  " + row);
            }
        }

        public static void LogWalls(DiagnosticLog log, CollectReport report,
            CollectOptions options, List<WallRef> accepted, IList<ViewBand> bands)
        {
            double bandMin = bands.Min(b => b.Min);
            double bandMax = bands.Max(b => b.Max);

            log.Section("ЭТАП 1 — СБОР СТЕН");
            log.Pair("Просмотрено элементов кат. Walls", report.Scanned);
            log.Pair("Принято", accepted.Count);
            log.Pair("  из них из связей", accepted.Count(w => w.IsLinked));
            log.Pair("  из них не Wall (семейства)", accepted.Count(w => w.AsWall == null));
            log.Pair("Отброшено: не Room Bounding", report.NotRoomBounding);
            log.Pair("Отброшено: нет габарита", report.NoBoundingBox);
            log.Pair("Отброшено: ниже порога высоты", report.TooShort +
                " (порог " + DiagnosticLog.Mm(options.MinWallHeight) + " мм)");
            log.Pair("Отброшено: вне диапазона", report.OutsideBand);
            log.Pair("Судил Plan Region, а не вид", report.JudgedByPlanRegion);
            log.Pair("Отброшено: вне подрезки вида", report.OutsideCrop);
            log.Pair("Отброшено: вне выбранного scope box", report.OutsideScope);
            log.Pair("Связи в обработке", options.LinkIds == null
                ? "все видимые на виде"
                : (options.LinkNames != null && options.LinkNames.Count > 0
                    ? options.LinkIds.Count + " шт.: " + string.Join(", ", options.LinkNames)
                    : options.LinkIds.Count + " шт."));
            log.Pair("Отброшено: вне выбранной области", report.OutsideSelectedRegion);
            log.Pair("Рабочая область", options.ScopeBoxes.Count == 0
                ? "нет"
                : string.Join(", ", options.ScopeBoxes.Select(s => s.Name)));
            if (report.ProbesTruncated > 0)
                log.Pair("Строк не попало в журнал", report.ProbesTruncated);

            log.Blank();
            log.Line("  Стены по источникам и уровням (принятые):");
            foreach (var group in accepted
                .GroupBy(w => new { w.SourceName, w.LevelName })
                .OrderBy(g => g.Key.SourceName).ThenBy(g => g.Key.LevelName))
            {
                log.Line("    " + group.Key.SourceName + " / " + group.Key.LevelName +
                         " — " + group.Count() + " шт.");
            }

            // A model of this size scans tens of thousands of walls, nearly all of
            // them on other storeys. Only the ones that could plausibly belong to
            // this view are worth a row; the rest are counted.
            double nearMin = bandMin - NearBandMargin;
            double nearMax = bandMax + NearBandMargin;
            int hidden = 0;

            log.Blank();
            log.Line("  Таблица (принятые и отброшенные в пределах " +
                     DiagnosticLog.Mm(NearBandMargin) + " мм от диапазона вида):");
            log.Line("  id | источник | вердикт | Z низ … Z верх, мм | диапазон | длина, мм | уровень | тип");
            foreach (WallProbe probe in report.Probes)
            {
                bool near = double.IsNaN(probe.MinZ)
                            || (probe.MinZ < nearMax && probe.MaxZ > nearMin);
                if (!probe.Accepted && !near)
                {
                    hidden++;
                    continue;
                }

                log.Line("    " + string.Join(" | ", new[]
                {
                    probe.Id.ToString(CultureInfo.InvariantCulture),
                    probe.Source,
                    probe.Accepted ? "ПРИНЯТА" : "отброшена: " + probe.Reason,
                    DiagnosticLog.Mm(probe.MinZ) + " … " + DiagnosticLog.Mm(probe.MaxZ),
                    (probe.Band ?? "—") + " [" + DiagnosticLog.Mm(probe.BandMin) +
                        " … " + DiagnosticLog.Mm(probe.BandMax) + "]",
                    DiagnosticLog.Mm(probe.Length),
                    probe.LevelName,
                    (probe.IsWall ? "" : "[семейство] ") + probe.TypeName
                }));
            }

            if (hidden > 0)
                log.Line("    … ещё " + hidden + " отброшенных стен далеко по высоте — не показаны");
        }

        public static void LogOutline(DiagnosticLog log, OutlineResult outline,
            double shortCurveTolerance)
        {
            log.Section("ЭТАП 2 — СЕЧЕНИЯ И КОНТУР");
            log.Pair("Стен обработано", outline.WallsProcessed);
            log.Pair("Стен пропущено", outline.WallsSkipped);
            log.Pair("Сечений построено", outline.SlicesBuilt);
            log.Pair("По силуэту (сечение не сошлось)", outline.SilhouetteFallbacks);
            log.Pair("По осевой (нет геометрии)", outline.FootprintFallbacks);
            log.Pair("Стен с зашитыми проёмами", outline.OpeningsFilled);
            log.Pair("  заплаток по проёмам", outline.OpeningPlugs);
            log.Pair("Стен с НЕзашитыми проёмами", outline.OpeningsUnsealed +
                (outline.OpeningsUnsealed > 0 ? "  ← здесь контур разорван" : ""));
            log.Pair("Сбоев булевых операций", outline.BooleanFailures);
            log.Pair("Кусков после объединения", outline.MergedPieces);
            log.Pair("Верхних граней найдено", outline.TopFaces);
            log.Pair("Замкнутых контуров", outline.Loops);
            log.Pair("Линий контура", outline.Curves.Count);
            log.Pair("Отброшено коротких рёбер", outline.CurvesDroppedShort +
                " (порог " + DiagnosticLog.Mm(shortCurveTolerance) + " мм)");
            if (outline.HasBaseRange)
                log.Pair("Сечения брались на отметках",
                    DiagnosticLog.Mm(outline.BaseMin) + " … " + DiagnosticLog.Mm(outline.BaseMax) + " мм");

            log.Blank();
            log.Line("  Куски после булева объединения:");
            for (int i = 0; i < outline.PieceRows.Count; i++)
                log.Line("    #" + (i + 1) + ": " + outline.PieceRows[i]);

            var problems = outline.Slices
                .Where(s => s.Reason != null || s.UsedSilhouette || s.UsedFootprint
                            || (s.Inserts > 0 && s.Plugs == 0))
                .ToList();

            log.Blank();
            log.Line("  Стены, у которых сечение прошло не штатно (" + problems.Count + "):");
            log.Line("    id | источник | тел | сечений | путь | Z тела низ … верх | сечение на | проёмы | уровень");
            foreach (SliceProbe probe in problems)
            {
                string path = probe.Reason != null ? "НЕТ: " + probe.Reason
                    : probe.UsedFootprint ? "по осевой"
                    : probe.UsedSilhouette ? "по силуэту"
                    : "сечение";

                string openings = probe.Inserts == 0
                    ? "нет"
                    : probe.Plugs > 0
                        ? "зашито " + probe.Plugs + " из " + probe.Inserts
                        : probe.UsedPatchSection
                            ? "зашито заплаткой-сечением (" + probe.Inserts + ")"
                            : "НЕ ЗАШИТО " + probe.Inserts;
                log.Line("    " + string.Join(" | ", new[]
                {
                    probe.Id.ToString(CultureInfo.InvariantCulture),
                    probe.Source,
                    probe.Solids.ToString(CultureInfo.InvariantCulture),
                    probe.Sections.ToString(CultureInfo.InvariantCulture),
                    path,
                    DiagnosticLog.Mm(probe.SolidMinZ) + " … " + DiagnosticLog.Mm(probe.SolidMaxZ),
                    DiagnosticLog.Mm(probe.BaseZ),
                    openings,
                    probe.LevelName
                }));
            }

            log.Blank();
            log.Line("  Все стены, дошедшие до сечения: id | тел | сечений | сечение на, мм");
            foreach (SliceProbe probe in outline.Slices)
                log.Line("    " + probe.Id.ToString(CultureInfo.InvariantCulture) +
                         " | " + probe.Solids + " | " + probe.Sections +
                         " | " + DiagnosticLog.Mm(probe.BaseZ));
        }

        public static void LogGrilles(DiagnosticLog log, TraceOptions options, GrilleScanReport scan,
            CutReport cut, int curvesBefore)
        {
            log.Section("ЭТАП 3 — ПЕРЕТОЧНЫЕ РЕШЁТКИ");
            log.Pair("Искомые имена семейств/типов", options.GrilleFamilies.Count > 0
                ? string.Join(", ", options.GrilleFamilies)
                : "(ничего не выбрано — вырезов не будет)");
            log.Pair("Размер выреза", DiagnosticLog.Mm(options.GrilleCutSize) + " мм");
            log.Pair("Допуск примыкания к линии", DiagnosticLog.Mm(options.GrilleSnapTolerance) + " мм");
            log.Pair("Просмотрено экземпляров семейств", scan.InstancesScanned);
            log.Pair("Совпало по имени и попало в диапазон", cut.GrillesFound);
            log.Pair("  отброшено по диапазону высот", scan.OutsideBand +
                " (диапазон применяется только к связям; в активной модели решает видимость на виде)");
            log.Pair("  без позиции в плане", scan.NoPosition);
            log.Pair("  вне границ выбранной области", scan.OutsideScope);
            log.Pair("Легло хотя бы на одну линию", cut.GrillesSnapped);
            log.Pair("Линий до реза", curvesBefore);
            log.Pair("Линий обрезано", cut.CurvesTrimmed);
            log.Pair("Линий удалено целиком", cut.CurvesRemoved);
            log.Pair("Огрызков короче допуска", cut.PiecesTooShort);
            log.Pair("Линий после реза", cut.Curves.Count);

            if (scan.Sources.Count > 0)
            {
                log.Blank();
                log.Line("  Источники решёток:");
                foreach (string source in scan.Sources) log.Line("    " + source);
            }
            if (scan.MatchedFamilies.Count > 0)
                log.Line("  Совпавшие семейства: " + string.Join(", ", scan.MatchedFamilies));
            if (scan.NearMisses.Count > 0)
                log.Line("  Похожие, но не совпавшие имена: " + string.Join(", ", scan.NearMisses));
            if (scan.BandRejects.Count > 0)
            {
                log.Blank();
                log.Line("  Отброшены по диапазону высот:");
                foreach (string row in scan.BandRejects) log.Line("    " + row);
            }

            log.Blank();
            log.Line("  Каждая решётка: попала ли на контур и куда проецируется");
            foreach (GrilleCutRecord record in cut.Records)
            {
                GrilleRef g = record.Grille;
                log.Blank();
                log.Line("    id " + g.Id.ToString(CultureInfo.InvariantCulture) +
                         "  [" + g.SourceName + "]  " + g.FamilyName + " : " + g.TypeName);
                log.Line("      точка в плане: " + DiagnosticLog.Xy(g.Point) +
                         ", отметки " + DiagnosticLog.Mm(g.MinZ) + " … " + DiagnosticLog.Mm(g.MaxZ) + " мм");
                log.Line("      позиция взята из: " + (g.FromBoundingBox ? "габарита" : "точки вставки") +
                         ", хост: " + (g.HostName ?? "нет"));
                log.Line("      диапазон на этом месте: " + (g.Band ?? "—"));
                log.Line("      обрезано линий: " + record.CurvesCut +
                         (record.CurvesCut == 0 ? "  ← РЕЗА НЕ БЫЛО" : ""));
                log.Line("      ближайшая линия: " +
                         (record.NearestDistance == double.MaxValue
                             ? "не измерена (проекция не удалась)"
                             : DiagnosticLog.Mm(record.NearestDistance) + " мм" +
                               (record.NearestDistance > options.GrilleSnapTolerance
                                   ? "  ← ДАЛЬШЕ ДОПУСКА" : "")));
                foreach (string near in record.Nearest) log.Line("        " + near);
            }

            log.Blank();
            log.Line("  Все семейства на виде и в связях (источник | семейство × шт.):");
            foreach (string row in DiagnosticLog.Tally(scan.FamilyTally, GrilleScanReport.MaxTallied))
                log.Line("  " + row);
        }

        public static void LogTracking(DiagnosticLog log, List<TrackedLine> tracked,
            TrackingState state, HashSet<string> removals, HashSet<string> suppressed,
            HashSet<string> occupied, int toDelete, int finalCurves,
            List<Curve> curvesToWrite, List<string> droppedRows, bool rebuildAll)
        {
            log.Section("ЭТАП 4 — ЖУРНАЛ ПРАВОК И ОТБОР К ПОСТРОЕНИЮ");
            log.Pair("Режим", rebuildAll ? "перестроить всё" : "обновить");
            log.Pair("Линий разделения на виде", tracked.Count);
            log.Pair("  свои, не тронуты", tracked.Count(l => l.Origin == LineOrigin.Plugin));
            log.Pair("  изменены пользователем", tracked.Count(l => l.Origin == LineOrigin.PluginModified));
            log.Pair("  нарисованы пользователем", tracked.Count(l => l.Origin == LineOrigin.User));
            log.Pair("  закреплены (pin)", tracked.Count(l => l.Pinned));
            log.Pair("Помечено к удалению", toDelete);
            log.Pair("В журнале с прошлых прогонов", state.Suppressed.Count);
            log.Pair("Новых удалений пользователя", removals.Count);
            log.Pair("Итого подавлено", suppressed.Count);
            log.Pair("Занято живыми линиями", occupied.Count);
            log.Blank();
            log.Pair("Линий после реза", finalCurves);
            log.Pair("Отброшено на этом этапе", droppedRows.Count);
            log.Pair("К построению", curvesToWrite.Count);

            if (droppedRows.Count > 0)
            {
                log.Blank();
                log.Line("  Отброшенные линии:");
                foreach (string row in droppedRows) log.Line("    " + row);
            }

            log.Blank();
            log.Line("  Линии к построению (" + curvesToWrite.Count + "):");
            for (int i = 0; i < curvesToWrite.Count && i < MaxLoggedCurves; i++)
                log.Line("    " + DescribeCurve(curvesToWrite[i]));
            if (curvesToWrite.Count > MaxLoggedCurves)
                log.Line("    … и ещё " + (curvesToWrite.Count - MaxLoggedCurves));
        }

        public static void LogWrite(DiagnosticLog log, WriteResult result,
            int requested, string runId)
        {
            log.Section("ЭТАП 5 — ЗАПИСЬ В МОДЕЛЬ");
            log.Pair("RunId", runId);
            log.Pair("Запрошено линий", requested);
            log.Pair("Создано", result.Created);
            log.Pair("Не создано", result.Failed);
            log.Pair("Удалено старых", result.Deleted);
            log.Pair("Уровень созданных линий", result.LevelName ?? "—");
            log.Pair("Плоскость эскиза", result.SketchPlaneSource ?? "—");
            log.Pair("Последняя ошибка", result.LastError ?? "—");

            if (requested != result.Created)
                log.Line("  ВНИМАНИЕ: создано меньше, чем запрошено — " +
                         "часть кривых Revit отклонил, смотри последнюю ошибку.");
        }

        public static string DescribeCurve(Curve curve)
        {
            XYZ a = curve.GetEndPoint(0);
            XYZ b = curve.GetEndPoint(1);
            return (curve is Line ? "линия" : curve is Arc ? "дуга " : "кривая") +
                   " " + DiagnosticLog.Xy(a) + " → " + DiagnosticLog.Xy(b) +
                   ", длина " + DiagnosticLog.Mm(curve.Length) + " мм";
        }

        public static string Mm(double internalUnits)
        {
            return UnitUtils.ConvertFromInternalUnits(internalUnits, UnitTypeId.Millimeters)
                .ToString("0");
        }
    }
}
