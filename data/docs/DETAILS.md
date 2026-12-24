# BackVer: details

**English** · [Tiếng Việt](#tiếng-việt)

### What is kept
- **Native elements:** levels, grids, basic walls (type, layers, heights, constraints, location line), floors, ceilings, rooms, and family instances (doors, windows, furniture, columns, beams...) when the family exists in the template or the family library.
- **Shapes (DirectShape):** roofs, stairs, railings, curtain panels and mullions, in-place families, MEP and any other modelled element, plus families missing from the older version. Same geometry, materials and category, with all parameters (built-in ones prefixed `BS_`). Doors and windows kept as shapes still cut their wall.
- **Parameters:** project and shared parameters are recreated and filled, shared parameter GUIDs are kept. Project information.
- **Views:** floor/ceiling/structural plans, sections, elevations, section callouts, drafting views, 3D and **camera (perspective) views** with eye position, direction, section box and crop region, view range, scale, detail level, visual style, hidden categories, view template (by name), view properties and render settings.
- **Sun and location:** sun settings of each view, latitude/longitude, time zone and true north (project position), so sun paths and shadows match.
- **Drawings:** text notes, detail lines (with line styles), filled regions, tags, room tags and detail components; sheets (number, name, title block, viewport positions); schedules (fields).
- **Worksets:** by name, if the new project is workshared before rebuilding.

### Known limits
- **Not rebuilt:** dimensions, spot elevations, keynotes, revision clouds, legends, area plans, walkthroughs, links, groups (members are kept, ungrouped), sun path graphics, raster images. Each is listed in the report.
- **Kept as shapes, not families:** stairs, railings, roofs, curtain panels and mullions, in-place families, and families missing from the older version's library. They look the same and keep their parameters, but cannot be edited as families.
- **Size and time:** shapes are heavier than families, so the rebuilt file is larger (6.4 MB → 39 MB in testing). The test model took under 1 minute to export and under 1 minute to rebuild. Large projects take longer; pictures for the report stop after 10 minutes.
- About 5 % of parameter values and special schedules (key schedules, note blocks) are not reproduced.
- Structural models with Steel Connections can freeze Revit 2027 on open if SQL Server Express LocalDB is broken (a Revit installation issue).
- **Walls (1.0.0):** walls with an edited profile, cut by other elements or attached to a roof or floor can come back as plain rectangles. The report does not list them, so check your walls.

### How it works
```
newer Revit                 .rbk package (zip)                 older Revit
1. Export  ───────────────►  model.json  (elements, types,  ──► 2. Rebuild
   reads everything           views, sheets, parameters)        native element when possible,
   with the Revit API         geom/*.bin  (meshes)                otherwise a shape with the same
   + takes pictures           images/*.png (report pictures)     geometry, category and parameters
                                                                 ──► *_report.pdf  *_report.xlsx  *_report.json
```
The .rvt format is closed, so no web page or converter can write an older .rvt without Revit. Only Revit writes valid .rvt files, so BackVer runs inside Revit through the public Revit API. The source model is never changed: pictures are taken in a temporary view and everything is rolled back. `web/index.html` (`data/web/index.html` in the download) is an optional offline page (nothing is uploaded) to check which Revit version saved a file, inspect a package and filter a report.

### What is in the download
```
Install-BackVer.bat    the only file to click
data/
  addin/               the add-in, one folder per Revit version (2022–2027)
  web/index.html       optional offline page
  docs/                this page, changelog, license
```
The installer is a plain-text `.bat` file and does not use PowerShell. It copies the add-in to `%APPDATA%\Autodesk\Revit\Addins\<year>` for each Revit it finds. To uninstall, close Revit and delete `RevitBackVer.addin` and the `RevitBackVer` folder there. If the installer says Windows has marked the files, or Revit cannot load the DLL, right-click the downloaded zip > *Properties* > tick *Unblock*, extract again and install again.

### Try it
Use a sample model that ships with Revit, for example `C:\ProgramData\Autodesk\RVT 2027\Dynamo\Samples\Data\DynamoSampleModel.rvt` (6.4 MB). Result on 2026-12-20, Revit 2027 to 2026: 81 native, 227 shapes, 8 skipped, 7 failed, all 19 views rebuilt, source file unchanged.

### Unattended mode
Create `%LOCALAPPDATA%\RevitBackVer\auto_<version>.json`, then start that Revit:
- Export: `{"Mode":"export","Input":"D:\\a.rvt","Output":"D:\\a.rbk","Images":300}`
- Rebuild: `{"Mode":"import","Input":"D:\\a.rbk","Output":"D:\\a_2026.rvt","FamilyLibrary":"C:\\ProgramData\\Autodesk\\RVT 2026\\Libraries\\English"}`

Progress goes to `auto_status.txt` in the same folder.

### Build
Needs .NET SDK 8 and 10. `tools/build.sh` (or `tools/build.sh 2023 2025`) builds `src/` into `releases/`. `tools/package.sh` then makes the download package in `dist/package`, which is the content of the `download` branch.

### Origin
BackVer is written from scratch on the public Revit API. It contains no code, engine or files from revitdowngrade.com, rvtconvert.com or any other converter.

---

## Tiếng Việt

**Giữ được:** level, grid, tường, sàn, trần, phòng, family (nếu có ở bản cũ) dạng gốc; các đối tượng còn lại giữ hình dạng, vật liệu và toàn bộ thông số; shared parameter (giữ GUID); mặt bằng, mặt cắt, mặt đứng, callout, drafting view, view 3D và camera render (vị trí mắt, phối cảnh, section box, crop), view range, tỷ lệ, kiểu hiển thị, ẩn/hiện category, view template, cài đặt render; sun settings, tọa độ địa lý, hướng bắc thực; text, detail line, filled region, tag, room tag, detail component; sheet, schedule; workset.

**Chưa giữ được:** kích thước (dim), cao độ điểm, keynote, revision cloud, legend, link, nhóm, ký hiệu sun path, ảnh raster; khoảng 5 % giá trị thông số. Cầu thang, lan can, mái, panel kính và family thiếu ở bản cũ được giữ dạng hình khối (giống hình, đủ thông số, nhưng không sửa như family được). File dựng lại nặng hơn (6.4 MB → 39 MB khi test).

**Tường (bản 1.0.0):** tường đã sửa profile, bị đối tượng khác cắt hoặc attach vào mái, sàn có thể trở lại thành hình chữ nhật thường. Báo cáo không liệt kê các tường này, nên hãy tự kiểm tra.

**Gói tải về gồm:** `Install-BackVer.bat` là file duy nhất cần bấm. Thư mục `data` chứa add-in cho từng bản Revit, trang web offline tùy chọn (`data/web/index.html`) và tài liệu.

**Gỡ cài đặt:** tắt Revit, vào `%APPDATA%\Autodesk\Revit\Addins\<năm>`, xóa file `RevitBackVer.addin` và thư mục `RevitBackVer`. Nếu bộ cài báo Windows đánh dấu file tải về, hoặc Revit không nạp được DLL: chuột phải file zip đã tải > *Properties* > tích *Unblock*, giải nén và cài lại.

**Thử nhanh:** dùng model mẫu có sẵn khi cài Revit, ví dụ `C:\ProgramData\Autodesk\RVT 2027\Dynamo\Samples\Data\DynamoSampleModel.rvt` (6.4 MB).

**Nguồn gốc:** BackVer được viết mới hoàn toàn trên Revit API công khai, không dùng mã nguồn, lõi chuyển đổi hay file nào của công cụ khác, và không liên quan tới Autodesk.
