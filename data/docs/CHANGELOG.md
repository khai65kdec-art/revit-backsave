# Changelog

## Package – 2026-12-24
The add-in is still 1.0.0. The download now holds one file to click, `Install-BackVer.bat` (was `Install.cmd`), and a `data` folder. The installer no longer uses PowerShell. Shorter README.

## 1.0.0 – 2026-12-20
First public release. Tested Revit 2027 → 2026.

- Export in the newer Revit to a `.rbk` package; rebuild in the older Revit (2022–2027).
- Native rebuild of levels, grids, walls, floors, ceilings, rooms and family instances; everything else kept as shapes with the same geometry, category and parameters.
- Views kept: plans, sections, elevations, callouts, drafting, 3D and camera views with crop regions, view range, templates, render and sun settings; site location and true north.
- 2D content: text, detail lines, filled regions, tags, room tags, detail components; sheets and schedules.
- Report: short vector PDF (summary, overview plan per level, one card per family type for real losses, table for the rest) and a full Excel list of every element ID.
- One-click `Install.cmd` for every installed Revit 2022–2027.
