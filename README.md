<p align="center"><img src="docs/logo.png" width="72" alt="BackSave"></p>

# BackSave – Downgrade Revit files

**English** · [Tiếng Việt](#tiếng-việt)

BackSave moves a Revit model to an **older Revit version** (2027/2026/2025/2024/2023 → down to 2022) while losing as little as possible, and tells you exactly what could not be kept.

| Part | Runs in | What it does |
|---|---|---|
| Add-in `RevitBackSave` | Revit (newer and older) | **1. Export** in the newer Revit, **2. Rebuild** in the older Revit |
| `web/index.html` | Any browser, offline, never uploads | Check which version saved a .rvt, step-by-step guide, inspect a package, browse the report and export CSV |

### Why an add-in
The .rvt format is closed. Revit cannot "Save As" an older version and no web page can write an older .rvt (revitdowngrade.com and rvtconvert.com both run a closed-source converter on a server). Only Revit itself writes valid .rvt files, so BackSave uses the Revit API: it reads everything in the newer Revit and rebuilds it in the older one.

### How to use
1. Close Revit and double-click **`Install.cmd`**. It installs the add-in for every Revit 2022–2027 on the PC (or unzip `releases/RevitBackSave_<version>.zip` into `%AppData%\Autodesk\Revit\Addins\<version>\` by hand, for **both** the newer and the older Revit).
2. Newer Revit: open the model → **BackSave** tab → **1. Export** → save the `.rbk` package. Say *Yes* to pictures for the report.
3. Older Revit: File → New → Project from your company template (turn on worksharing first if you want to keep worksets) → **2. Rebuild** → choose the `.rbk` and, ideally, the family library folder of the older version.
4. Save As `.rvt`. Next to it you get:
   - `*_report.pdf`: a short report. Summary, one **overview plan per level** (red: cannot be transferred, orange: kept as a shape), one **card per family type and reason** for real losses (count, levels, views, IDs and one picture with all items of the group in red), and a table of everything kept with changes. Text is real PDF text, sharp at any zoom.
   - `*_report.xlsx`: every element with its ID, status, category, family, type, level, view, X/Y/Z (mm) and reason, ready to filter in Excel. `*_report.json` has the same data for `web/index.html` (tab 4).

### What is kept
- **Native elements:** levels, grids, basic walls (type, layers, heights, constraints, location line), floors, ceilings, rooms, and family instances (doors, windows, furniture, columns, beams...) when the family exists in the template or the family library.
- **Shapes (DirectShape):** roofs, stairs, railings, curtain panels and mullions, in-place families, MEP and any other modelled element, plus families missing from the older version. Same geometry, materials and category, with all parameters (built-in ones prefixed `BS_`). Doors and windows kept as shapes still cut their wall.
- **Parameters:** project and shared parameters are recreated and filled, shared parameter GUIDs are kept. Project information.
- **Views:** floor/ceiling/structural plans, sections, elevations, section callouts, drafting views, 3D and **camera (perspective) views** with eye position, direction, section box and crop region, view range, scale, detail level, visual style, hidden categories, view template (by name), view properties and render settings.
- **Sun and location:** sun settings of each view, latitude/longitude, time zone and true north (project position), so sun paths and shadows match.
- **Drawings:** text notes, detail lines (with line styles), filled regions, tags, room tags and detail components; sheets (number, name, title block, viewport positions); schedules (fields).
- **Worksets:** by name, if the new project is workshared before rebuilding.

### Known limits
- Dimensions, spot elevations, keynotes, revision clouds, legends, area plans, walkthroughs, links and groups are not rebuilt (group members are kept, ungrouped). Each is listed in the PDF with a picture.
- Special schedules (key schedules, notes blocks...) and a small share of parameter values (61 of 1,132 in testing) are not reproduced.
- Elements kept as shapes are heavier than families, so the rebuilt file can be larger (6.4 MB → 39 MB in testing).
- The PDF uses real text (selectable, sharp at any zoom) in the Windows font Segoe UI or Arial; pictures are embedded at full resolution.
- Structural models with Steel Connections can freeze Revit 2027 on open if SQL Server Express LocalDB is broken (a Revit installation issue; repair LocalDB).

### Tested
2026-12-20, Revit 2027 → 2026, DynamoSampleModel (6.4 MB): 81 native, 227 shapes, 8 skipped, 7 failed (6 tags of property lines, 1 missing detail family); all 19 views rebuilt with crop regions, incl. 5 camera views, sun settings and site location; source file unchanged (same SHA256); PDF report 85 pages.

### Unattended mode
Create `%LOCALAPPDATA%\RevitBackSave\auto_<version>.json`, then start that Revit:
- Export: `{"Mode":"export","Input":"D:\\a.rvt","Output":"D:\\a.rbk","Images":300}`
- Rebuild: `{"Mode":"import","Input":"D:\\a.rbk","Output":"D:\\a_2026.rvt","FamilyLibrary":"C:\\ProgramData\\Autodesk\\RVT 2026\\Libraries\\English"}`

Progress goes to `auto_status.txt` in the same folder.

### Build
Needs .NET SDK 8 and 10: `tools/build.sh` (or `tools/build.sh 2023 2025`). Source in `src/`, zips go to `releases/`.

### Folder layout
```
Install.cmd      one-click install
releases/        add-in zips, one per Revit version
web/index.html   offline web tool
src/             add-in source (C#)
tools/           build and install scripts
docs/            images
Local/           your own test files and reports (ignored by git)
```

### Licence
MIT, see [LICENSE](LICENSE). BackSave is written from scratch on the public Revit API. It contains no code, engine or files from revitdowngrade.com, rvtconvert.com or any other converter, and it is not affiliated with Autodesk. Revit is a trademark of Autodesk, Inc.

### Support this project
If BackSave saves you time, you can buy me a coffee:

<img src="docs/donate-vietqr.png" width="200" alt="VietQR">

| | |
|---|---|
| Bank | Military Commercial Joint Stock Bank (MB Bank) |
| Account holder | NGUYEN SY KHAI |
| Account number | 999262002 |
| SWIFT code | MSCBVNVX |
| Receiving currency | VND |

If sending via Wise, please select VND as the receiving currency.

---

## Tiếng Việt

BackSave chuyển mô hình Revit về **bản cũ hơn** (2027/2026/2025/2024/2023 → thấp nhất 2022), giảm tối đa phần bị mất và báo rõ những gì không giữ được.

**Cách dùng**
1. Tắt Revit, chạy **`Install.cmd`** (tự cài cho mọi bản Revit 2022–2027 trên máy), hoặc giải nén `releases/RevitBackSave_<version>.zip` vào `%AppData%\Autodesk\Revit\Addins\<version>\` cho **cả bản mới và bản cũ**.
2. Revit bản mới: mở file → tab **BackSave** → **1. Export** → lưu gói `.rbk` (chọn *Yes* để chụp ảnh cho báo cáo).
3. Revit bản cũ: File → New → Project từ template công ty (bật Worksharing trước nếu muốn giữ workset) → **2. Rebuild** → chọn `.rbk` và thư mục thư viện family của bản cũ.
4. Save As `.rvt`. Cạnh file sẽ có `*_report.pdf` (báo cáo ngắn: tổng quan, mỗi tầng một mặt bằng tô màu các chỗ có vấn đề, mỗi nhóm family type một thẻ có ảnh, bảng các mục giữ được nhưng có thay đổi) và `*_report.xlsx` (danh sách đầy đủ từng ID để lọc trong Excel).

**Giữ được:** level, grid, tường, sàn, trần, phòng, family (nếu có ở bản cũ) dạng gốc; các đối tượng còn lại giữ hình dạng, vật liệu và toàn bộ thông số; shared parameter (giữ GUID); mặt bằng, mặt cắt, mặt đứng, callout, drafting view, view 3D và camera render (vị trí mắt, phối cảnh, section box, crop), view range, tỷ lệ, kiểu hiển thị, ẩn/hiện category, view template, cài đặt render; sun settings, tọa độ địa lý, hướng bắc thực; text, detail line, filled region, tag, room tag, detail component; sheet, schedule; workset.

**Chưa giữ được:** kích thước (dim), cao độ điểm, keynote, revision cloud, legend, link, nhóm; một phần nhỏ thông số. Tất cả đều có trong báo cáo PDF kèm ảnh.

**Bản quyền:** MIT. BackSave được viết mới hoàn toàn trên Revit API công khai, không dùng mã nguồn, lõi chuyển đổi hay file nào của revitdowngrade.com, rvtconvert.com hay công cụ khác, và không liên quan tới Autodesk.

**Ủng hộ dự án:** quét mã VietQR ở trên, hoặc chuyển khoản MB Bank, chủ tài khoản NGUYEN SY KHAI, số tài khoản 999262002 (SWIFT MSCBVNVX, nhận VND; gửi qua Wise thì chọn VND).
