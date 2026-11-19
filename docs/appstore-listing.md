# Space Separator — Autodesk App Store listing (Vixeldorf build, v1.1.0)

Derived from `product-facts.md`; change facts there first. Character limits are
Autodesk's hard cutoffs — counts are noted per field.

---

## App Name

*(50 char limit — 15 used)*

Space Separator

## App Short Description

*(200 char limit — 187 used)*

Traces the walls of a Revit plan with MEP space separation lines that follow the wall faces, so the Spaces you place afterwards are measured to the finish faces, not to wall centre lines.

## App Description

*(4000 char limit — 3217 used)*

Placing MEP Spaces in a model you did not author is mostly a boundary problem. The architectural link is there and the walls are there, but Spaces land where Revit's room-bounding rules put them, not where the air actually is - and the usual answer is to draw space separation lines by hand, a floor at a time.

Space Separator draws them for you.

Open a plan, pick which models the walls come from, and run. Every wall the view shows is outlined with space separation lines that follow the faces of the wall rather than its centre line, so the Space areas that follow are measured to the finish faces - the number that belongs in a load calculation.

The outline is a true horizontal section of each wall solid, taken just above that wall's own base, not a footprint and not an extrusion analysis. That is what gets tapered walls, stacked walls, walls with sweeps and reveals, and in-place families categorised as walls traced in full rather than in part.

Openings are decided, not left to chance. A second section above the tallest insert seals door and window openings, so a doorway does not leak one Space into the next. Transfer-grille families do the opposite: wherever one sits, the outline is cut by a fixed width on both faces of the wall, so a Space flows through the wall exactly where the air does.

Run it again after the architect issues a revision and your corrections are still there. Every line the plugin draws carries a provenance stamp, and each run compares that journal with what it finds: a line you edited keeps your version, a line you deleted stays deleted, a pinned line is never touched, and a line you drew yourself is recognised as yours. One Rebuild all switch resets that journal when you really do mean to redraw the floor - and even then, pinned lines survive.

Features:
- Walls from the current model and from the linked models you tick; nested links are folded into their parent instead of being listed separately
- Lines follow the wall faces, from a real boolean section of the wall solid - tapered, stacked and in-place walls included
- Door and window openings sealed from a second section above the tallest insert
- Transfer-grille families cut a gap through both faces, with the width and snap distance you choose; pick the families from what is actually placed in the model
- Edits, deletions and pins survive the next run; Rebuild all resets that journal, pinned lines excepted
- Colour overlay by origin - built by the plugin, edited, drawn by hand, pinned - applied as view overrides, so switching it off leaves the drawing as it was
- Visibility judged the way the view judges it: view range, plan regions, the crop region, and a scope box picked before the run
- Or point at a wall instead: it sets the storey to search in - its own top and bottom, not the view range - and you draw the part of the plan to trace
- Minimum wall height, so stubs and offcuts of the storey above stay out of the outline
- Your families and settings remembered between sessions
- Diagnostic log with one row per wall and per grille, naming the filter that accepted or rejected each one

For MEP engineers placing Spaces against an architectural link, who need boundaries that hold up: HVAC load calculations, energy models, airflow schedules - anything where a Space measured to a wall centre line is the wrong area.

Revit 2022 - 2027.

## App Version

**Version Number:** 1.1.0

**Version Description:** Point at a wall before running - in the architect's link or in your own model - and the run follows it: the wall's own top and bottom become the range the trace searches in, instead of the view range, and you mark out how far across the plan to go by dragging a rectangle or clicking an outline. Nothing is drawn into the model to do it. Also carries the product icon on the ribbon and the colour overlay moved into the window. Traces the walls visible on a plan view with MEP space separation lines that follow the wall faces, from the active model and from the linked models you choose. Door and window openings are sealed, while transfer-grille families cut a gap so Spaces flow through the wall. Lines you edited, deleted or pinned survive the next run, with a Rebuild all switch to reset that journal. Includes a colour overlay showing where each line on the view came from, and a diagnostic log naming the filter that accepted or rejected every wall and grille. Ships as two assemblies in one installer: .NET Framework for Revit 2022-2024 and .NET 8 for Revit 2025-2027.

## General Usage Instructions

1. Open the floor plan or engineering plan you want to work on. Space separation lines can only be drawn on a plan view, and they are created on that view's own level.
2. Optionally, select a scope box first to restrict the run to one part of the plan.
3. Vixeldorf tab → Space Separator panel → Space Separator.
4. Check the context at the top of the window - model, view, level and the elevation range the view actually shows - then set up the run: under Walls, whether to use this model's walls, which linked models to read, room-bounding only, and the minimum wall height; under Transfer grilles, whether to cut gaps, which families, the opening width and the snap distance; under Existing separation lines, Update to keep your earlier corrections or Rebuild all to start the floor over.
5. Click Trace Walls. The outcome appears in the status line: lines written, lines replaced, how many were held back as your edits.
6. Tick Highlight lines by origin to see where each line came from, and untick it to put the view back as it was.
7. Place the Spaces as you normally would - Analyze → Space, or Place Spaces Automatically.
8. Correct anything by hand, then run the command again after the next architectural revision. Your corrections stay.
9. Open Log gives the full account of a run: every wall and every grille, with the filter that accepted or rejected it.

## Installation/Uninstallation

*(1000 char limit — 929 used)*

Space Separator installs from a standard Windows Installer package (SpaceSeparatorSetup.msi); it is not packaged through Autodesk App Manager. Close Revit, run the MSI and accept the elevation prompt, then tick the Revit versions to register - every installed version is ticked by default.

The add-in installs to C:\ProgramData\Vixeldorf\SpaceSeparator\. Revit 2022-2024 load the .NET Framework assembly from that folder; Revit 2025 and later load the .NET 8 assembly from the net8 folder beside it. Manifests register in C:\ProgramData\Autodesk\Revit\Addins\<year> for Revit 2022-2026, and in C:\Program Files\Autodesk\Revit\Addins\2027 for Revit 2027, which no longer reads machine-wide manifests from ProgramData.

To uninstall, use Settings → Apps → Installed apps (or Programs and Features) and remove Vixeldorf Space Separator. Both assemblies and every manifest go; lines already drawn in your models stay where they are.

## Support Information

*(1000 char limit — 607 used)*

Email <a href="mailto:yoav@vixeldorf.com">yoav@vixeldorf.com</a>.<br><br>

Please include:<br>
- the Revit version and the Space Separator version (shown in the window title);<br>
- what you expected and what happened instead;<br>
- the diagnostic log of the run. The <b>Open Log</b> button in the window opens it, and it carries one row per wall and per grille with the exact reason each was accepted or rejected - it is the fastest way to answer "why was this wall not traced";<br>
- a screenshot of the plan, if the problem is about where the lines landed.<br><br>

Expect a reply within 5 business days.

## Additional Information

*(2000 char limit — 917 used)*

<b>Supported Revit versions:</b> 2022, 2023, 2024, 2025, 2026, 2027.<br><br>

<b>What it writes into your model:</b> MEP space separation lines, plus a small provenance stamp on the lines it draws and one journal entry on Project Information recording what you have deleted or reshaped. That stamp is what lets a second run keep your corrections instead of overwriting them. Nothing else is added: no shared parameters are created, no schedules, no external database. The colour overlay is a view override, not a change to any element.<br><br>

<b>Where settings live:</b> in your own user profile (%APPDATA%\Vixeldorf\SpaceSeparator), never in the model, so a shared model never carries one engineer's preferences to another.<br><br>

<b>Linked models are only ever read</b> - the architectural model is never modified.<br><br>

<b>Publisher:</b> Vixeldorf - <a href="https://www.vixeldorf.com">www.vixeldorf.com</a>

## Known Issues

*(1000 char limit — 822 used)*

- All the lines of one run share a single sketch plane, at the level elevation of the view. Where walls start at different elevations the lines are still correct in plan - which is what bounds a Space - but they do not follow the wall bases in section.<br>
- The memory of a deleted line is keyed to its coordinates, so moving the architectural link invalidates it and lines you had deleted come back on the next run.<br>
- Turning the colour highlight off clears all graphic overrides on those lines in that view, including any you set by hand.<br>
- The grille gap is a fixed width: a wall thicker than that width is not cut through on both faces. Raise the opening width for those walls.<br>
- A rectangular wall opening (an opening element rather than a door or window family) is deliberately left open in the outline.

## Learn More Url

https://www.vixeldorf.com
