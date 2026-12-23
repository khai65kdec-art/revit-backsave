# Changelog

## 1.1.0 – unreleased
- **One-click downgrade:** open the model, click **Downgrade**, choose the older version. BackVer exports, starts the older Revit, finds the families, rebuilds, saves the `.rvt` and the report next to the original, and leaves the result open. No other questions.
- Export and Rebuild are still there, under **Manual steps**.
- Families are searched in the library folders set in the older Revit and in Autodesk's library folder.
- Walls with an edited profile, an attached or cut top, a rectangular opening or an embedded curtain wall are rebuilt with their real outline. 1.0.0 rebuilt them as plain rectangles and reported them as native without a note.
- The volume of every native wall, floor, ceiling and family instance is compared with the source after the rebuild; a difference above 1 % is noted in the report.
- **Verify a copy:** compares the original with a downgraded copy made by any tool, and lists what is missing, changed or now a shape in a PDF with pictures and an Excel file.

## 1.0.0 – 2026-12-20
First public release. Tested Revit 2027 → 2026.

- Export in the newer Revit to a `.rbk` package; rebuild in the older Revit (2022–2027).
- Native rebuild of levels, grids, walls, floors, ceilings, rooms and family instances; everything else kept as shapes with the same geometry, category and parameters.
- Views kept: plans, sections, elevations, callouts, drafting, 3D and camera views with crop regions, view range, templates, render and sun settings; site location and true north.
- 2D content: text, detail lines, filled regions, tags, room tags, detail components; sheets and schedules.
- Report: short vector PDF (summary, overview plan per level, one card per family type for real losses, table for the rest) and a full Excel list of every element ID.
- One-click `Install.cmd` for every installed Revit 2022–2027.
