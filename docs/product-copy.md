# Space Separator — product copy

Shared source for the website and the Autodesk App Store listing. Plain facts
and plain text: the website styles it to its own design system, the store form
pastes it into its own fields. Keep this file in step with the product.

- **Product:** Space Separator
- **Publisher:** Vixeldorf
- **Version:** 1.0.0
- **Revit:** 2022, 2023, 2024, 2025, 2026, 2027
- **Learn more:** https://www.vixeldorf.com
- **Support:** yoav@vixeldorf.com, within 5 business days

---

## Short description

*(one sentence, under 200 characters)*

Traces the walls of a Revit plan with MEP space separation lines that follow the
wall faces, so Spaces can be placed and measured to the finish faces.

---

## Description

Placing MEP Spaces in a model you did not author is mostly a boundary problem.
The architectural link is there, the walls are there, but the Spaces land where
Revit's room-bounding rules say they should — not where the air actually is. The
usual workaround is to draw space separation lines by hand, a floor at a time.

Space Separator draws them for you.

It reads every wall visible on the active plan — in your own model and in the
linked models you pick — and outlines each one with space separation lines. The
lines follow the **faces** of the wall, not its centre line, so the Spaces you
place afterwards come out measured to the finish faces, which is the number that
belongs in a load calculation.

### How it works

Each wall is cut by a true horizontal section taken just above its own base, the
sections are unioned, and the outline is taken from the top face of the result.
That matters for walls a simple footprint gets wrong: tapered walls, in-place
families categorised as walls, walls built from stacked layers, walls whose
sweeps and reveals would otherwise widen the outline.

Openings are handled deliberately rather than incidentally:

- **Doors and windows stay closed.** A second section above the tallest insert
  fills the hole, so a doorway does not leak one Space into the next.
- **Transfer grilles open a gap.** Name the families you use, and wherever one
  sits the outline is cut by a fixed width, on both faces of the wall — so a
  Space flows through the wall exactly where the air does.

### What it leaves alone

The second run is the one that usually ruins a hand-corrected floor. Space
Separator keeps a journal of what it drew, in Extensible Storage on the lines
themselves, and compares it with what it finds the next time:

- lines **you edited** keep your version;
- lines **you deleted** stay deleted;
- lines **you pinned** are never touched, in any mode;
- lines you drew by hand are recognised as yours and left in place.

A single **Rebuild all** switch resets that journal when you really do want to
start the floor over — and even then, pinned lines survive.

### Features

- Traces walls from the active model and from the linked models you choose;
  nested links are folded into their parent, not listed separately.
- Lines follow the wall faces, from a real horizontal section of the wall solid.
- Door and window openings are sealed; transfer-grille families cut a gap.
- Remembers your edits, deletions and pins between runs.
- Colours the separation lines of the view by origin — built by the plugin,
  edited, drawn by hand, pinned — as view overrides that leave the model
  untouched and come off again cleanly.
- Judges visibility the way the view does: view range, plan regions, the crop
  region, and a scope box picked before the run.
- Skips walls shorter than a height you set, so stubs and offcuts from the
  storey above do not leak into the outline.
- Remembers your grille families and settings between sessions.
- Writes a diagnostic log with one row per wall and per grille, giving the exact
  filter that accepted or rejected each one.

### Who it is for

MEP engineers who place Spaces against an architectural link and need the
boundaries to be defensible: HVAC load calculations, energy models, airflow
schedules — anything where a Space area measured to a wall centre line is the
wrong area.

---

## Version description — 1.0.0

First public release.

- Traces wall outlines on a plan view with MEP space separation lines, from the
  active model and from the linked models you choose.
- Door and window openings are sealed; transfer-grille families cut a gap in the
  outline so Spaces flow through the wall.
- Edits, deletions and pinned lines survive the next run; a Rebuild all switch
  resets that journal when you want the floor redrawn from scratch.
- Colour overlay showing where each line on the view came from.
- Two assemblies in one installer: .NET Framework for Revit 2022–2024, .NET 8
  for Revit 2025–2027.

---

## General usage instructions

1. Open the floor plan or engineering plan you want to work on. Space separation
   lines can only be drawn on a plan view, and they are created on that view's
   own level.
2. *(Optional)* Select a scope box first to restrict the run to one part of the
   plan.
3. On the **Vixeldorf** ribbon tab, in the **Space Separator** panel, click
   **Space Separator**.
4. In the window, check the context at the top — model, view, level and the
   elevation range the view actually shows — then set up the run:
   - **Walls** — whether to use the walls of this model, which linked models to
     read, whether to take only room-bounding walls, and the minimum wall height
     to bother with.
   - **Transfer grilles** — switch the gaps on, tick the families you use, and
     set the opening width and how close to the outline a grille has to sit.
   - **Existing separation lines** — leave it on **Update** to keep your earlier
     corrections, or choose **Rebuild all** to start the floor over.
5. Click **Trace Walls**. The outcome appears in the status line at the bottom:
   lines written, lines replaced, how many were held back as your edits.
6. Tick **Highlight lines by origin** to see what came from where, and untick it
   to put the view back exactly as it was.
7. Place the Spaces as you normally would — *Analyze → Space*, or Place Spaces
   Automatically.
8. Correct anything that needs correcting by hand, then run the command again
   whenever the architect issues a revision. Your corrections stay.
9. **Open Log** gives the full account of a run: every wall and every grille,
   with the filter that accepted or rejected it.

---

## Installation / uninstallation

Space Separator installs from a standard Windows Installer package
(`SpaceSeparatorSetup.msi`); it is not packaged through Autodesk's App Manager.
Close Revit, run the MSI and accept the elevation prompt, then pick the Revit
versions to register — every installed version is ticked by default.

The add-in is installed to `C:\ProgramData\Vixeldorf\SpaceSeparator\`. Revit
2022–2024 load the .NET Framework assembly from that folder; Revit 2025 and
later load the .NET 8 assembly from the `net8` folder beside it. Manifests are
registered per version in
`C:\ProgramData\Autodesk\Revit\Addins\<year>` for Revit 2022–2026, and in
`C:\Program Files\Autodesk\Revit\Addins\2027` for Revit 2027, which no longer
reads machine-wide manifests from ProgramData.

To uninstall, use **Settings → Apps → Installed apps** (or Control Panel →
Programs and Features) and remove *Vixeldorf Space Separator*. That removes both
assemblies and every manifest. Separation lines already drawn in your models are
ordinary Revit elements and stay where they are.

---

## Support information

Email **yoav@vixeldorf.com**. Please include:

- the Revit version and the Space Separator version (shown in the window title);
- what you expected and what happened instead;
- the diagnostic log of the run — the **Open Log** button in the window opens it,
  and it carries one row per wall and per grille with the exact reason each was
  accepted or rejected. It is the fastest way to answer "why was this wall not
  traced";
- a screenshot of the plan, if the problem is about where the lines landed.

Expect a reply within 5 business days.

---

## Additional information

- **Supported Revit versions:** 2022, 2023, 2024, 2025, 2026, 2027.
- **Category:** MEP / HVAC, modelling productivity.
- **What it writes into your model:** MEP space separation lines, and a small
  provenance stamp on the lines it draws, in Extensible Storage. Nothing else is
  added, no parameters are created, no external database is involved. The colour
  overlay is a view override, not a change to any element.
- **Where settings live:** your own user profile
  (`%APPDATA%\Vixeldorf\SpaceSeparator`), never in the model, so a shared model
  never carries one engineer's preferences to another.
- **Links are read, never modified.** The architectural model is only ever read.
- **Publisher:** Vixeldorf — https://www.vixeldorf.com

---

## Known issues

- All separation lines of a run share one sketch plane, at the level elevation of
  the view. On a floor where walls start at different elevations the lines are
  still correct in plan, which is what bounds a Space, but they do not follow the
  wall bases in section.
- The memory of a deleted line is keyed to its coordinates. Moving or
  re-positioning the architectural link invalidates it, and lines you had deleted
  come back on the next run.
- Turning the colour highlight off clears **all** graphic overrides on those
  lines in that view, including any you had set by hand.
- The grille gap is a fixed width. A wall thicker than that width is not cut
  through on both faces; raise the opening width for those walls.
- A rectangular wall opening (an opening element, rather than a door or window
  family) is deliberately left open in the outline.
- Where the same link is placed more than once, the links nested inside it are
  attributed to every placement, so ticking one placement also traces the other's
  nested links.
