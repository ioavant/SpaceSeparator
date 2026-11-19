# Space Separator — product facts

Plain-text source of truth for **all** product copy: the website, the Autodesk
App Store listing, and anything else. No HTML, no store-specific formatting —
each consumer styles this its own way.

- The App Store submission is `appstore-listing.md`, filled in from this file.
  When a fact changes, change it **here first**, then re-derive that one.
- Technical facts here are read from the code: `version.json`, `branding.props`,
  `SpaceSeparator/App.cs`, `Core/TraceSession.cs`, `Core/WallCollector.cs`,
  `Core/WallOutlineBuilder.cs`, `Core/OpeningCutter.cs`, `Core/LineTracking.cs`,
  `Core/LineHighlighter.cs`, `Core/ModelSources.cs`, `Core/UserSettings.cs`,
  `Installer/Product.wxs`.

---

## Identity

- **Name:** Space Separator
- **Publisher:** Vixeldorf
- **Category:** Revit add-in — MEP / HVAC, Space boundaries
- **Current version:** 1.1.0
- **Platform:** Autodesk Revit 2022 through 2027 (Windows, 64-bit)
- **Interface language:** English
- **Website:** https://www.vixeldorf.com
- **Support:** yoav@vixeldorf.com, answered within 5 business days
- **Source:** https://github.com/ioavant/SpaceSeparator

## One-liner

Space boundaries drawn from the architect's walls — on the wall faces, where the
air actually stops.

## Short description (one sentence)

Space Separator traces the walls visible on a Revit plan with MEP space
separation lines that follow the wall faces, so the Spaces you place afterwards
come out measured to the finish faces instead of to wall centre lines.

## What it does

Placing MEP Spaces in a model you did not author is mostly a boundary problem.
The architectural link is there and the walls are there, but Spaces land where
Revit's room-bounding rules put them, not where the air actually is — and the
usual answer is to draw space separation lines by hand, a floor at a time.

Open a plan, pick which models the walls come from, and run. Every wall the view
shows is outlined with space separation lines that follow the **faces** of the
wall rather than its centre line, so the Space areas that follow are measured to
the finish faces — the number that belongs in a load calculation.

The outline is a true horizontal section of each wall solid, taken just above
that wall's own base, not a footprint and not an extrusion analysis. That is
what gets tapered walls, stacked walls, walls with sweeps and reveals, and
in-place families categorised as walls traced in full rather than in part.

Openings are decided, not left to chance. A second section above the tallest
insert seals door and window openings, so a doorway does not leak one Space into
the next. Transfer-grille families do the opposite: wherever one sits, the
outline is cut by a fixed width on both faces of the wall, so a Space flows
through the wall exactly where the air does.

The second run is the one that normally ruins a hand-corrected floor. Every line
the plugin draws is stamped in Extensible Storage, and each run compares that
journal with what it finds: a line you edited keeps your version, a line you
deleted stays deleted, a pinned line is never touched in any mode, and a line you
drew yourself is recognised as yours. One **Rebuild all** switch resets the
journal when you really do mean to redraw the floor — and even then, pinned lines
survive.

## Feature bullets

- Walls from the current model and from the linked models you tick; nested links
  are folded into their parent instead of being listed separately
- Lines follow the wall faces, from a real boolean section of the wall solid —
  tapered, stacked and in-place walls included
- Door and window openings sealed from a second section above the tallest insert
- Transfer-grille families cut a gap through both faces, width and snap distance
  of your choosing; pick the families from what is actually placed in the model
- Edits, deletions and pins survive the next run; **Rebuild all** resets that
  journal, pinned lines excepted
- Colour overlay by origin — built by the plugin, edited, drawn by hand, pinned —
  switched from the window and applied as view overrides, so turning it off leaves
  the drawing as it was
- Visibility judged the way the view judges it: view range, plan regions, the crop
  region, and a scope box picked before the run
- Or point at a wall instead: it sets the storey to search in, and you draw the
  part of the plan to trace — a rectangle, or an outline of any shape
- Minimum wall height, so stubs and offcuts of the storey above stay out of the
  outline
- Your families and settings remembered between sessions
- Diagnostic log with one row per wall and per grille, naming the filter that
  accepted or rejected each one

## How a run decides

- Walls come from the active model (if ticked) and from each linked model you
  ticked. Unloaded links are offered but start unticked — there is nothing in them
  to read.
- A wall counts as visible when it overlaps the elevation range that rules where
  it stands: a plan region's range inside that region's boundary, the view's own
  view range everywhere else.
- A wall below the minimum height is skipped, as are walls outside the crop region
  and outside the working area, when one was given.
- With a wall selected before the run, the elevation range is that wall's own top
  and bottom rather than the view range — which is what makes a split level or a
  mezzanine come out right — and the plan area is the outline you drew.
- Room-bounding is honoured by default; an element of the Walls category with no
  such parameter (an in-place family) is kept rather than silently dropped.
- A grille cuts a line when it projects onto it within the snap distance — which
  is why both faces of the wall get cut from one family instance.
- A line is written unless the journal says the user removed or reshaped it, or a
  surviving line already occupies that exact position.

## Data stored in the project

- **MEP space separation lines** — ordinary Revit elements, on the level of the
  view they were drawn on.
- **A provenance stamp** on each line the plugin draws, in Extensible Storage, plus
  one journal entry on Project Information listing what the user has removed or
  reshaped. That is what lets a second run keep your corrections.
- Nothing else: no shared parameters are created, no schedules, no external
  database. The colour overlay is a view override, not a change to any element.
- Settings — chosen grille families, widths, wall filters — live in your own user
  profile (`%APPDATA%\Vixeldorf\SpaceSeparator`), never in the model, so a shared
  model never carries one engineer's preferences to another.
- Linked models are only ever read.

## Who it is for

MEP engineers placing Spaces against an architectural link, who need boundaries
that hold up: HVAC load calculations, energy models, airflow schedules — anything
where a Space measured to a wall centre line is the wrong area.

## Supported versions and install

- Autodesk Revit 2022, 2023, 2024, 2025, 2026, 2027.
- A standard Windows Installer package (`SpaceSeparatorSetup.msi`), not Autodesk
  App Manager packaging. Close Revit, run the MSI, accept the elevation prompt and
  tick the Revit versions to register — every installed version is ticked already.
- The add-in installs to `C:\ProgramData\Vixeldorf\SpaceSeparator\`. Revit
  2022–2024 load the .NET Framework assembly from that folder; Revit 2025 and
  later load the .NET 8 assembly from the `net8` folder beside it.
- Manifests register per version in `C:\ProgramData\Autodesk\Revit\Addins\<year>`
  for 2022–2026, and in `C:\Program Files\Autodesk\Revit\Addins\2027` for Revit
  2027, which no longer reads machine-wide manifests from ProgramData.
- Uninstall through Settings → Apps → Installed apps (*Vixeldorf Space
  Separator*). Both assemblies and every manifest go; lines already drawn in your
  models stay where they are.

## Known limitations (true as of 1.1.0)

- All the lines of one run share a single sketch plane, at the level elevation of
  the view. On a floor where walls start at different elevations they are still
  correct in plan — which is what bounds a Space — but they do not follow the wall
  bases in section.
- The memory of a deleted line is keyed to its coordinates. Moving or
  re-positioning the architectural link invalidates it, and lines you had deleted
  come back on the next run.
- Turning the colour highlight off clears **all** graphic overrides on those lines
  in that view, including any you had set by hand.
- The grille gap is a fixed width: a wall thicker than that width is not cut
  through on both faces. Raise the opening width for those walls.
- A rectangular wall opening — an opening element rather than a door or window
  family — is deliberately left open in the outline.
- Where one link is placed more than once, the links nested inside it are
  attributed to every placement, so ticking one placement also traces the other's
  nested links.
- Selecting a wall **inside a link** needs Revit 2023 or newer: earlier releases do
  not tell an add-in which element inside a link is selected, only that the link is.
  Walls of the active model, and scope boxes, work in every supported version.
- The area is drawn corner by corner or as a dragged rectangle, with Revit's
  snapping but without a rubber band between corners — the outline only becomes
  visible once the window reports it.

## Version history

### 1.1.0

- **Point at a wall, draw the area.** Select a wall before running — in the
  architect's link or in your own model — and the run follows it: the wall's own
  top and bottom become the range the trace searches in, instead of the view
  range, and you are asked to mark out how far across the plan to go. Drag a
  rectangle, or click corner after corner for any shape. Nothing is drawn into
  the model to do it.

### 1.0.1

- The ribbon carries the product's own icon: a wall junction in plan with the
  separation line traced around it.
- The separate **Colour Lines** ribbon button is gone. Colouring the lines by
  origin is a checkbox in the window, next to the legend and the counts, which is
  where it belonged.
- A TES-branded build of the same add-in, installing alongside the Vixeldorf one.

### 1.0.0

First public release.

- Traces wall outlines on a plan view with MEP space separation lines, from the
  active model and from the linked models you choose.
- Door and window openings sealed; transfer-grille families cut a gap so Spaces
  flow through the wall.
- Edits, deletions and pinned lines survive the next run; a Rebuild all switch
  resets that journal.
- Colour overlay showing where each line on the view came from.
- Two assemblies in one installer: .NET Framework for Revit 2022–2024, .NET 8 for
  Revit 2025–2027.
