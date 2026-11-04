# Space Separator

A Revit add-in that traces the walls visible on a plan view with MEP **space
separation lines**, so that Spaces can be placed into the resulting closed
regions. The lines follow the wall **faces**, not their centre lines, so Space
areas come out measured to the finish faces.

Product copy for the website and the Autodesk App Store listing lives in
[`docs/product-facts.md`](docs/product-facts.md), and the App Store
submission derived from it in [`docs/appstore-listing.md`](docs/appstore-listing.md).

| | |
|---|---|
| Revit | 2022 – 2027 |
| Assemblies | `net48` for 2022–2024, `net8.0-windows` for 2025+ |
| Install | `C:\ProgramData\Vixeldorf\SpaceSeparator\` |
| Brands | Vixeldorf (default), TES |

## Building

Brand is a **build-time property**, never a state of the working tree:

```bash
dotnet build SpaceSeparator/SpaceSeparator.csproj -c Release -p:Brand=Vixeldorf
```

```bash
dotnet build SpaceSeparator/SpaceSeparator.csproj -c Release -p:Brand=Tes
```

Both target frameworks are built in one go. The net48 half is compiled against
the locally installed **Revit 2022** API; the net8 half against the 2025
reference assemblies from NuGet, because a locally installed Revit 2025.5+ ships
a `RevitAPI.dll` that is itself built against .NET 10 and cannot be referenced
from a net8 project.

The installer needs full MSBuild (WiX v3 is not SDK-style), and the add-in has to
be built first so both DLLs exist:

```bash
"C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/MSBuild.exe" Installer/Installer.wixproj -p:Configuration=Release -p:Platform=x64 -p:Brand=Vixeldorf
```

The MSI lands in `Installer/bin/Release/<Brand>/`.

## Layout

```
SpaceSeparator/
├── branding.props            product identity + one GUID set per brand
├── Directory.Build.props     pulls in ..\_branding (the shared brand engine)
├── Directory.Build.targets
├── version.json              single source of truth for the version
├── docs/product-facts.md     source of truth for all product copy
├── docs/appstore-listing.md  App Store fields, derived from it
├── Installer/                WiX v3 MSI, one .addin manifest per Revit version
└── SpaceSeparator/
    ├── App.cs                IExternalApplication — ribbon
    ├── Commands/             TraceWallsCommand, ColorizeCommand, OpenWebPage
    ├── Core/                 the pipeline
    └── UI/                   SpaceSeparatorWindow (WPF)
```

`Properties/BrandInfo.cs`, `Properties/VersionInfo.cs` and
`Installer/brand.generated.wxi` are **generated on every build** and git-ignored.
Never edit them by hand.

The brand layer — ribbon tab, About button, help URL, installer artwork, update
policy — lives outside this repository, in `..\_branding\`, and is shared with
every other Vixeldorf / TES add-in.

## How a trace works

```
walls on the view ─► horizontal section of each wall solid, at its own base
                     + door/window openings sealed from a second section
       ─► union ─► top-face edge loops ─► collinear merge
       ─► transfer-grille gaps cut by projection onto the outline
       ─► compared against the journal of what the user edited, pinned, deleted
       ─► written in one transaction
```

`Core/TraceSession.cs` is the pipeline: `Analyze` computes and writes nothing,
`Apply` does all the writing in one transaction. `Core/TraceLog.cs` records one
row per wall and per grille, with the exact filter that accepted or rejected it —
that log is the first thing to read when a wall is missing from the outline.

## Things the Revit API got in the way of

Written down because each one cost a day:

- `Level.Elevation` is measured from the **project base point**, not the model
  origin. Geometry must use `Level.ProjectElevation`, or everything the add-in
  builds is offset by the base point's own elevation.
- `ExtrusionAnalyzer.GetExtrusionBase()` returns the best *prismatic* fit, which
  silently drops part of a non-prismatic wall. The outline is a real boolean
  section instead.
- A plan region's view range cannot be read through the API
  (`PLAN_REGION_VIEW_RANGE` has `StorageType=None`); only its sketch boundary
  can. A scope box is the one element with real 3D extents to work from — and
  its rotation is only in `get_Geometry()`, never in `get_BoundingBox(null)`.
- In a model where several buildings keep their own level series, the nearest
  level above can belong to another wing and sit 600 mm away. An explicit view
  range plane must never be clamped to it.
- Revit creates a `RevitLinkInstance` in the host document for every **nested**
  link as well, so a flat collector returns the whole tree. `RevitLinkType`
  answers the structure: `IsNestedLink`, and `GetRootId()` for the top of the
  chain.
